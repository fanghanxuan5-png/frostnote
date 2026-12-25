using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using FrostNote.App.Core;

namespace FrostNote.App.Core;

/// <summary>
/// 本地 HTTP 接口（DSH 交互第 2 层）。
///
/// 为什么不用 HttpListener：http.sys 的 localhost 前缀在非管理员账户下需要 URL ACL，
/// 要么弹 UAC、要么 netsh 加规则，对「开机自启、双击即用」的备忘录来说不可接受。
/// 直接用 TcpListener 绑 127.0.0.1，只在本机环回，不经过 http.sys，也不需要任何权限。
///
/// 协议：最小 HTTP/1.1（一请求一响应，Connection: close），
/// 鉴权：请求头 X-FrostNote-Token 或查询参数 ?token=，必须等于 settings.apiToken。
/// </summary>
public sealed class LocalApi : IDisposable
{
    private static readonly JsonSerializerOptions OutJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Action<string> _windowAction;
    private readonly Action _restyle;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public LocalApi(Action<string> windowAction, Action restyle)
    {
        _windowAction = windowAction;
        _restyle = restyle;
    }

    public int Port { get; private set; }

    public void Start()
    {
        var settings = NoteStore.Instance.Settings;
        if (!settings.ApiEnabled)
        {
            AppLog.Write("本地接口已关闭（settings.apiEnabled=false）");
            return;
        }

        if (string.IsNullOrWhiteSpace(settings.ApiToken))
        {
            settings.ApiToken = Guid.NewGuid().ToString("N");
            NoteStore.Instance.SaveSettingsNow();
            AppLog.Write("已生成本地接口令牌");
        }

        Port = settings.ApiPort is >= 1024 and <= 65535 ? settings.ApiPort : 5117;

        try
        {
            _listener = new TcpListener(IPAddress.Loopback, Port);
            _listener.Start();
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => AcceptLoop(_cts.Token));
            AppLog.Write($"本地接口已监听 http://127.0.0.1:{Port}/");
        }
        catch (Exception ex)
        {
            // 端口被占用不该拖垮应用，只记日志
            AppLog.Write($"本地接口启动失败（端口 {Port}）: {ex.Message}");
            _listener = null;
        }
    }

    private async Task AcceptLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch
            {
                return;
            }

            _ = Task.Run(() => Serve(client));
        }
    }

    private void Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                using var stream = client.GetStream();

                var request = ReadRequest(stream);
                if (request is null)
                {
                    WriteResponse(stream, 400, Error("bad request"));
                    return;
                }

                if (!TokenOk(request))
                {
                    WriteResponse(stream, 401, Error("bad token"));
                    return;
                }

                var (status, body) = Dispatch(request);
                WriteResponse(stream, status, body);
            }
            catch (Exception ex)
            {
                AppLog.Write("本地接口处理失败: " + ex.Message);
            }
        }
    }

    private sealed record Request(string Method, string Path, Dictionary<string, string> Query,
        Dictionary<string, string> Headers, string Body);

    private static Request? ReadRequest(NetworkStream stream)
    {
        // 先把头部读全（\r\n\r\n 截止），再按 Content-Length 补 body
        var buffer = new List<byte>(1024);
        var one = new byte[1];
        while (buffer.Count < 64 * 1024)
        {
            var read = stream.Read(one, 0, 1);
            if (read <= 0) break;
            buffer.Add(one[0]);
            var n = buffer.Count;
            if (n >= 4 && buffer[n - 4] == 13 && buffer[n - 3] == 10 && buffer[n - 2] == 13 && buffer[n - 1] == 10)
            {
                break;
            }
        }

        if (buffer.Count == 0) return null;

        var head = Encoding.UTF8.GetString(buffer.ToArray());
        var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;

        var method = parts[0].ToUpperInvariant();
        var target = parts[1];
        var qIndex = target.IndexOf('?');
        var path = qIndex >= 0 ? target[..qIndex] : target;
        var query = ParseQuery(qIndex >= 0 ? target[(qIndex + 1)..] : string.Empty);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        var body = string.Empty;
        if (headers.TryGetValue("Content-Length", out var lenText) && int.TryParse(lenText, out var len) && len > 0)
        {
            len = Math.Min(len, 1024 * 1024);
            var bodyBuffer = new byte[len];
            var offset = 0;
            while (offset < len)
            {
                var read = stream.Read(bodyBuffer, offset, len - offset);
                if (read <= 0) break;
                offset += read;
            }

            body = Encoding.UTF8.GetString(bodyBuffer, 0, offset);
        }

        return new Request(method, path, query, headers, body);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return result;

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0)
            {
                result[Uri.UnescapeDataString(pair)] = string.Empty;
            }
            else
            {
                result[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
        }

        return result;
    }

    private static bool TokenOk(Request request)
    {
        var expected = NoteStore.Instance.Settings.ApiToken;
        if (string.IsNullOrEmpty(expected)) return false;

        if (request.Headers.TryGetValue("X-FrostNote-Token", out var header) && header == expected) return true;
        if (request.Query.TryGetValue("token", out var q) && q == expected) return true;
        return false;
    }

    private (int Status, string Body) Dispatch(Request request)
    {
        // 所有数据改动都要回到 UI 线程：Notes 是绑定到界面的 ObservableCollection
        return Application.Current.Dispatcher.Invoke(() => Handle(request));
    }

    private (int Status, string Body) Handle(Request request)
    {
        var store = NoteStore.Instance;
        var path = request.Path.TrimEnd('/');
        if (path.Length == 0) path = "/";

        // 复合参数：查询串优先，其次 JSON body
        var p = MergeParams(request);

        switch (request.Method, path)
        {
            case ("GET", "/"):
            case ("GET", "/ping"):
                return Ok(new
                {
                    ok = true,
                    app = "FrostNote",
                    version = typeof(LocalApi).Assembly.GetName().Version?.ToString(),
                    count = store.Notes.Count,
                    dataFile = NoteStore.NotesPath,
                    glass = store.Settings.GlassMode,
                    font = new { family = store.Settings.FontFamily, size = store.Settings.FontSize, lineHeight = store.Settings.LineHeight },
                });

            case ("GET", "/notes"):
                return Ok(new { ok = true, notes = store.Notes.Select(Shape).ToList() });

            case ("GET", "/search"):
                var q = p.GetValueOrDefault("q", string.Empty);
                var hits = store.Notes
                    .Where(n => n.Text.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .Select(Shape)
                    .ToList();
                return Ok(new { ok = true, q, notes = hits });

            case ("POST", "/notes"):
                var text = p.GetValueOrDefault("text", string.Empty).Trim();
                if (text.Length == 0) return Fail(400, "text 不能为空");
                var added = store.Add(text);
                return Ok(new { ok = true, note = Shape(added) });

            case ("POST", "/notes/toggle"):
                var toggle = Find(p);
                if (toggle is null) return Fail(404, "找不到该 id");
                store.Toggle(toggle);
                return Ok(new { ok = true, note = Shape(toggle) });

            case ("POST", "/notes/text"):
                var rename = Find(p);
                if (rename is null) return Fail(404, "找不到该 id");
                var newText = p.GetValueOrDefault("text", string.Empty).Trim();
                if (newText.Length == 0) return Fail(400, "text 不能为空");
                rename.Text = newText;
                rename.UpdatedAt = DateTimeOffset.Now;
                store.SaveNotesSoon();
                return Ok(new { ok = true, note = Shape(rename) });

            case ("DELETE", "/notes"):
                var del = Find(p);
                if (del is null) return Fail(404, "找不到该 id");
                store.Remove(del);
                return Ok(new { ok = true, removed = del.Id });

            case ("POST", "/clear-completed"):
                var cleared = store.ClearCompleted();
                return Ok(new { ok = true, removed = cleared });

            case ("POST", "/window"):
                var action = p.GetValueOrDefault("action", "toggle").ToLowerInvariant();
                if (action is not ("show" or "hide" or "toggle")) return Fail(400, "action 只能是 show/hide/toggle");
                _windowAction(action);
                return Ok(new { ok = true, action });

            case ("POST", "/font"):
                var s = store.Settings;
                if (p.TryGetValue("family", out var family) && !string.IsNullOrWhiteSpace(family)) s.FontFamily = family;
                if (p.TryGetValue("size", out var sizeText) && double.TryParse(sizeText, out var size)) s.FontSize = Math.Clamp(size, 9, 48);
                if (p.TryGetValue("lineHeight", out var lhText) && double.TryParse(lhText, out var lh)) s.LineHeight = Math.Clamp(lh, 12, 96);
                store.SaveSettingsNow();
                _restyle();
                return Ok(new { ok = true, font = new { family = s.FontFamily, size = s.FontSize, lineHeight = s.LineHeight } });

            case ("POST", "/glass"):
                var mode = p.GetValueOrDefault("mode", string.Empty).ToLowerInvariant();
                if (mode is not ("acrylic" or "mica" or "solid")) return Fail(400, "mode 只能是 acrylic/mica/solid");
                store.Settings.GlassMode = mode;
                store.SaveSettingsNow();
                _restyle();
                return Ok(new { ok = true, glass = mode });

            default:
                return Fail(404, $"未知路由 {request.Method} {path}");
        }
    }

    private static NoteItem? Find(Dictionary<string, string> p)
    {
        if (!p.TryGetValue("id", out var id) || string.IsNullOrWhiteSpace(id)) return null;
        return NoteStore.Instance.Notes.FirstOrDefault(n => n.Id == id);
    }

    private static object Shape(NoteItem n) => new
    {
        id = n.Id,
        text = n.Text,
        isDone = n.IsDone,
        createdAt = n.CreatedAt,
        updatedAt = n.UpdatedAt,
    };

    private static Dictionary<string, string> MergeParams(Request request)
    {
        var result = new Dictionary<string, string>(request.Query, StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(request.Body)) return result;

        try
        {
            using var doc = JsonDocument.Parse(request.Body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    result[prop.Name] = prop.Value.ValueKind switch
                    {
                        JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                        JsonValueKind.Number => prop.Value.GetRawText(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => prop.Value.GetRawText(),
                    };
                }
            }
        }
        catch (JsonException)
        {
            // body 不是 JSON 就当没有，不影响查询串参数
        }

        return result;
    }

    private static (int, string) Ok(object payload) => (200, JsonSerializer.Serialize(payload, OutJson));

    private static (int, string) Fail(int status, string message) =>
        (status, JsonSerializer.Serialize(new { ok = false, error = message }, OutJson));

    private static string Error(string message) =>
        JsonSerializer.Serialize(new { ok = false, error = message }, OutJson);

    private static void WriteResponse(NetworkStream stream, int status, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            _ => "Internal Server Error",
        };

        var head = new StringBuilder()
            .Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n")
            .Append("Content-Type: application/json; charset=utf-8\r\n")
            .Append("Content-Length: ").Append(bytes.Length).Append("\r\n")
            .Append("Connection: close\r\n")
            .Append("\r\n")
            .ToString();

        var headBytes = Encoding.ASCII.GetBytes(head);
        stream.Write(headBytes, 0, headBytes.Length);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _listener?.Stop();
        }
        catch
        {
            // 退出路径不抛
        }

        _listener = null;
    }
}
