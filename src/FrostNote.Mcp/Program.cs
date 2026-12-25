using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FrostNote.Mcp;

/// <summary>
/// FrostNote 的 MCP 服务器（DSH 交互第 3 层）。
///
/// 传输：stdio。一行一条 JSON-RPC 2.0 消息；stdout 只允许出现协议消息，
/// 所有诊断信息一律走 stderr，否则会把客户端的解析搞坏。
///
/// 它自己不碰 notes.json，而是转调 FrostNote.exe 的本地 HTTP 接口
/// （127.0.0.1:5117，令牌来自 settings.json），这样 UI 能立刻刷新、
/// 也不会和正在运行的应用抢同一个文件。
/// </summary>
internal static class Program
{
    private static readonly JsonSerializerOptions OutJson = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly StreamWriter Out = new(
        Console.OpenStandardOutput(),
        new UTF8Encoding(false))
    {
        AutoFlush = true,
    };

    private static async Task<int> Main()
    {
        var api = new ApiClient();
        Log($"frostnote-mcp 启动，后端 {api.BaseUrl}");

        using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        while (await stdin.ReadLineAsync() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                await HandleAsync(api, line);
            }
            catch (Exception ex)
            {
                Log("处理失败: " + ex);
            }
        }

        return 0;
    }

    private static async Task HandleAsync(ApiClient api, string line)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(line);
        }
        catch (JsonException ex)
        {
            Log("收到非法 JSON: " + ex.Message);
            return;
        }

        if (root is not JsonObject message) return;

        var method = message["method"]?.GetValue<string>();
        var idNode = message["id"];

        // notification（没有 id）不需要回包
        if (idNode is null)
        {
            if (method == "notifications/initialized") Log("客户端初始化完成");
            return;
        }

        var id = idNode.DeepClone();
        var parameters = message["params"] as JsonObject;

        JsonNode result;
        try
        {
            result = method switch
            {
                "initialize" => Initialize(),
                "tools/list" => ToolsList(),
                "tools/call" => await CallToolAsync(api, parameters),
                "ping" => new JsonObject(),
                _ => throw new McpError(-32601, $"未知方法 {method}"),
            };
        }
        catch (McpError ex)
        {
            WriteError(id, ex.Code, ex.Message);
            return;
        }
        catch (Exception ex)
        {
            WriteError(id, -32603, ex.Message);
            return;
        }

        Write(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        });
    }

    private static JsonObject Initialize() => new()
    {
        ["protocolVersion"] = "2024-11-05",
        ["capabilities"] = new JsonObject
        {
            ["tools"] = new JsonObject(),
        },
        ["serverInfo"] = new JsonObject
        {
            ["name"] = "frostnote",
            ["version"] = "1.0.0",
        },
    };

    private static JsonObject ToolsList()
    {
        static JsonObject Tool(string name, string description, JsonObject properties, params string[] required)
        {
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["additionalProperties"] = false,
            };

            if (required.Length > 0)
            {
                var arr = new JsonArray();
                foreach (var r in required) arr.Add(r);
                schema["required"] = arr;
            }

            return new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["inputSchema"] = schema,
            };
        }

        static JsonObject Prop(string type, string description) => new()
        {
            ["type"] = type,
            ["description"] = description,
        };

        var tools = new JsonArray
        {
            Tool("memo_list", "列出全部备忘（含 id / 文本 / 是否完成 / 时间戳）",
                new JsonObject()),

            Tool("memo_add", "新增一条备忘，默认插到最前面",
                new JsonObject { ["text"] = Prop("string", "备忘正文") },
                "text"),

            Tool("memo_toggle", "把某条备忘在「完成 / 未完成」之间切换",
                new JsonObject { ["id"] = Prop("string", "备忘 id") },
                "id"),

            Tool("memo_update", "改写某条备忘的正文",
                new JsonObject
                {
                    ["id"] = Prop("string", "备忘 id"),
                    ["text"] = Prop("string", "新的正文"),
                },
                "id", "text"),

            Tool("memo_delete", "删除一条备忘，顺手清掉已经完成的条目",
                new JsonObject { ["id"] = Prop("string", "备忘 id") },
                "id"),

            Tool("memo_search", "按关键词搜索备忘（不区分大小写）",
                new JsonObject { ["q"] = Prop("string", "关键词") },
                "q"),

            Tool("memo_set_font", "改字体：字体族 / 字号 / 行高，改完面板立即重绘",
                new JsonObject
                {
                    ["family"] = Prop("string", "字体族，例如 Microsoft YaHei UI、Consolas"),
                    ["size"] = Prop("number", "字号（9–48）"),
                    ["lineHeight"] = Prop("number", "行高像素（12–96）"),
                }),

            Tool("memo_window", "控制面板：显示 / 隐藏 / 切换",
                new JsonObject { ["action"] = Prop("string", "show | hide | toggle") },
                "action"),
        };

        return new JsonObject { ["tools"] = tools };
    }

    private static async Task<JsonNode> CallToolAsync(ApiClient api, JsonObject? parameters)
    {
        var name = parameters?["name"]?.GetValue<string>()
                   ?? throw new McpError(-32602, "缺少工具名");
        var args = parameters?["arguments"] as JsonObject ?? new JsonObject();

        string? Arg(string key) => args[key]?.GetValue<string>();

        double? Num(string key)
        {
            if (args[key] is not JsonNode node) return null;
            try
            {
                return node.GetValue<double>();
            }
            catch
            {
                return double.TryParse(node.ToString(), out var d) ? d : null;
            }
        }

        ApiResult result = name switch
        {
            "memo_list" => await api.GetAsync("/notes"),
            "memo_add" => await api.PostJsonAsync("/notes", Body(("text", Arg("text")))),
            "memo_toggle" => await api.PostJsonAsync($"/notes/toggle?id={Uri.EscapeDataString(Arg("id") ?? string.Empty)}", null),
            "memo_update" => await api.PostJsonAsync($"/notes/text?id={Uri.EscapeDataString(Arg("id") ?? string.Empty)}", Body(("text", Arg("text")))),
            "memo_delete" => await api.DeleteAsync($"/notes?id={Uri.EscapeDataString(Arg("id") ?? string.Empty)}"),
            "memo_search" => await api.GetAsync($"/search?q={Uri.EscapeDataString(Arg("q") ?? string.Empty)}"),
            "memo_set_font" => await api.PostJsonAsync("/font", Body(("family", Arg("family")), ("size", Num("size")), ("lineHeight", Num("lineHeight")))),
            "memo_window" => await api.PostJsonAsync("/window", Body(("action", Arg("action") ?? "toggle"))),
            _ => throw new McpError(-32602, $"未知工具 {name}"),
        };

        var text = result.Payload ?? result.Error ?? "(空响应)";

        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text,
                },
            },
            ["isError"] = !result.Ok,
        };
    }

    private static JsonObject Body(params (string Key, object? Value)[] pairs)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in pairs)
        {
            if (value is null) continue;
            obj[key] = value switch
            {
                string s => JsonValue.Create(s),
                double d => JsonValue.Create(d),
                _ => JsonValue.Create(value.ToString()),
            };
        }

        return obj;
    }

    private static void Write(JsonNode message)
    {
        Out.WriteLine(message.ToJsonString(OutJson));
    }

    private static void WriteError(JsonNode id, int code, string message)
    {
        Write(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            },
        });
    }

    private static void Log(string message) =>
        Console.Error.WriteLine($"[frostnote-mcp] {message}");
}

internal sealed class McpError(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

internal readonly record struct ApiResult(bool Ok, string? Payload, string? Error);

internal sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string _token;

    public ApiClient()
    {
        var port = Environment.GetEnvironmentVariable("FROSTNOTE_PORT");
        if (!int.TryParse(port, out var p)) p = 5117;
        BaseUrl = $"http://127.0.0.1:{p}";

        _token = Environment.GetEnvironmentVariable("FROSTNOTE_TOKEN") ?? ReadTokenFromSettings() ?? string.Empty;
    }

    public string BaseUrl { get; }

    private static string? ReadTokenFromSettings()
    {
        try
        {
            var dir = Environment.GetEnvironmentVariable("FROSTNOTE_DATA");
            if (string.IsNullOrWhiteSpace(dir))
            {
                dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "FrostNote");
            }

            var path = Path.Combine(dir, "settings.json");
            if (!File.Exists(path)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("apiToken", out var token) ? token.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    public Task<ApiResult> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);

    public Task<ApiResult> PostJsonAsync(string path, JsonObject? body) => SendAsync(HttpMethod.Post, path, body);

    public Task<ApiResult> DeleteAsync(string path) => SendAsync(HttpMethod.Delete, path, null);

    private async Task<ApiResult> SendAsync(HttpMethod method, string path, JsonObject? body)
    {
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.TryAddWithoutValidation("X-FrostNote-Token", _token);

        if (body is not null)
        {
            request.Content = new StringContent(
                body.ToJsonString(),
                new UTF8Encoding(false),
                "application/json");
        }

        try
        {
            using var response = await _http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                return new ApiResult(false, null, $"HTTP {(int)response.StatusCode}: {text}");
            }

            return new ApiResult(true, Pretty(text), null);
        }
        catch (Exception ex)
        {
            return new ApiResult(false, null,
                $"连不上 FrostNote（{BaseUrl}）。请确认应用正在运行：{ex.Message}");
        }
    }

    private static string Pretty(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        }
        catch
        {
            return json;
        }
    }

    public void Dispose() => _http.Dispose();
}
