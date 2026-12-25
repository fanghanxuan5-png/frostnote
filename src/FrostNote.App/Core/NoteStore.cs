using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace FrostNote.App.Core;

/// <summary>
/// 唯一的真相来源：内存里的 Notes 集合 + 磁盘上的 notes.json / settings.json。
///
/// 设计要点：
/// 1. 落盘用「写临时文件再原子替换」，断电不会留下半个 JSON。
/// 2. 磁盘文件是给人和 DSH 看的，所以缩进 + 中文不转义。
/// 3. 外部改了 notes.json（DSH 直接写文件）→ 监听器把内容合并回内存，
///    但会先跟自己刚写出去的内容比对，避免自己写自己读的死循环。
/// </summary>
public sealed class NoteStore : IDisposable
{
    public static NoteStore Instance { get; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _notesTimer;
    private string _lastNotesJson = string.Empty;
    private bool _loading;

    /// <summary>Load() 成功走过才算「已接管磁盘文件」，否则绝不允许写盘。</summary>
    private bool _loaded;

    private NoteStore()
    {
    }

    public ObservableCollection<NoteItem> Notes { get; } = [];

    public AppSettings Settings { get; private set; } = new();

    /// <summary>
    /// 数据目录。默认 %APPDATA%\FrostNote；
    /// 设了 FROSTNOTE_DATA 就用它（绿色版 / 自动化测试用）。
    /// </summary>
    public static string DataDir
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("FROSTNOTE_DATA");
            if (!string.IsNullOrWhiteSpace(custom)) return custom.Trim();

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FrostNote");
        }
    }

    public static string NotesPath => Path.Combine(DataDir, "notes.json");

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");

    public void Load()
    {
        Directory.CreateDirectory(DataDir);
        Settings = ReadSettings();
        ReloadNotes();
        StartWatcher();
        _loaded = true;
        AppLog.Write($"加载完成：{Notes.Count} 条，玻璃={Settings.GlassMode}，字体={Settings.FontFamily} {Settings.FontSize}px");
    }

    // ---------- 备忘操作（界面、DSH、以后可能有的 HTTP 都走这几个） ----------

    public NoteItem Add(string text)
    {
        var item = new NoteItem { Text = text.Trim() };
        Attach(item);
        Notes.Insert(0, item);
        AppLog.Write($"Add {item.Id}（{item.Text.Length} 字）→ {Notes.Count} 条");
        SaveNotesSoon();
        return item;
    }

    public void Remove(NoteItem item)
    {
        item.PropertyChanged -= OnItemChanged;
        Notes.Remove(item);
        AppLog.Write($"Remove {item.Id} → {Notes.Count} 条");
        SaveNotesSoon();
    }

    public void Toggle(NoteItem item) => item.IsDone = !item.IsDone;

    /// <summary>拖拽排序：把 from 位置的条目挪到 to 位置。数组顺序就是显示顺序，也是落盘顺序。</summary>
    public void Move(int from, int to)
    {
        if (from == to) return;
        if (from < 0 || from >= Notes.Count) return;
        if (to < 0 || to >= Notes.Count) return;
        Notes.Move(from, to);
        AppLog.Write($"Move {from} → {to}（{Notes.Count} 条）");
        SaveNotesSoon();
    }

    public int ClearCompleted()
    {
        var done = Notes.Where(n => n.IsDone).ToList();
        foreach (var item in done) Remove(item);
        return done.Count;
    }

    // ---------- 持久化 ----------

    public void SaveSettingsNow()
    {
        try
        {
            WriteAtomic(SettingsPath, JsonSerializer.Serialize(Settings, JsonOptions));
        }
        catch (Exception ex)
        {
            AppLog.Write("保存设置失败: " + ex.Message);
        }
    }

    public void SaveNotesSoon()
    {
        if (_loading) return;
        EnsureNotesTimer();
        _notesTimer!.Stop();
        _notesTimer.Start();
    }

    private void EnsureNotesTimer()
    {
        if (_notesTimer is not null) return;
        _notesTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _notesTimer.Tick += (_, _) =>
        {
            _notesTimer!.Stop();
            FlushNotes();
        };
    }

    private void FlushNotes()
    {
        // 没 Load 过就写盘 = 把别人的数据抹成空数组。
        // 第二个实例起来打个招呼就退出时正好会走到这里，必须挡住。
        if (!_loaded) return;

        try
        {
            var json = JsonSerializer.Serialize(Notes.ToList(), JsonOptions);
            WriteAtomic(NotesPath, json);
            _lastNotesJson = json;
            AppLog.Write($"Flush {Notes.Count} 条 → notes.json（{json.Length} 字节）");
        }
        catch (Exception ex)
        {
            AppLog.Write("保存备忘失败: " + ex.Message);
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(DataDir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, true);
    }

    private AppSettings ReadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(
                    File.ReadAllText(SettingsPath), JsonOptions);
                if (loaded is not null) return loaded;
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("读取设置失败（用默认值）: " + ex.Message);
        }

        var fresh = new AppSettings();
        return fresh;
    }

    private void ReloadNotes()
    {
        _loading = true;
        try
        {
            string? text = null;
            if (File.Exists(NotesPath))
            {
                text = File.ReadAllText(NotesPath);
            }

            if (text is null)
            {
                // 首次运行：写一个空数组，让 DSH 有文件可读
                FlushNotes();
                return;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                // 别人正写到一半（截断后还没落完），这不算「清空」
                return;
            }

            // 先解析成功再替换内存：解析失败绝不能把已有条目清空（丢数据）
            List<NoteItem> parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<List<NoteItem>>(text, JsonOptions) ?? [];
            }
            catch (JsonException ex)
            {
                AppLog.Write("notes.json 解析失败，保持内存不变: " + ex.Message);
                return;
            }

            var before = Notes.Count;
            foreach (var item in Notes) item.PropertyChanged -= OnItemChanged;
            Notes.Clear();
            foreach (var item in parsed)
            {
                Attach(item);
                Notes.Add(item);
            }

            _lastNotesJson = text;
            AppLog.Write($"Reload {before} → {parsed.Count} 条");
        }
        catch (Exception ex)
        {
            AppLog.Write("读取备忘失败: " + ex.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    private void Attach(NoteItem item) => item.PropertyChanged += OnItemChanged;

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NoteItem.Text) or nameof(NoteItem.IsDone))
        {
            SaveNotesSoon();
        }
    }

    // ---------- 外部改动监听（DSH 第 1 层：文件即接口） ----------

    private void StartWatcher()
    {
        try
        {
            _watcher = new FileSystemWatcher(DataDir, "notes.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += OnNotesFileChanged;
            _watcher.Created += OnNotesFileChanged;
            _watcher.Renamed += OnNotesFileChanged;
        }
        catch (Exception ex)
        {
            AppLog.Write("文件监听启动失败: " + ex.Message);
        }
    }

    private void OnNotesFileChanged(object sender, FileSystemEventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(() =>
        {
            if (_loading) return;
            try
            {
                if (!File.Exists(NotesPath)) return;
                var text = File.ReadAllText(NotesPath);
                if (text == _lastNotesJson) return; // 自己刚写的，忽略
                AppLog.Write("检测到外部修改 notes.json，同步进内存");
                ReloadNotes();
            }
            catch (IOException)
            {
                // 对方还没写完，等下一个事件
            }
            catch (Exception ex)
            {
                AppLog.Write("同步外部修改失败: " + ex.Message);
            }
        });
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _notesTimer?.Stop();

        // 没接管过文件就什么都不写（第二个实例退出时会走到这里）
        if (!_loaded) return;

        foreach (var item in Notes) item.PropertyChanged -= OnItemChanged;
        FlushNotes();
        SaveSettingsNow();
    }
}
