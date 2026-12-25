using System.Threading;
using System.Windows;
using FrostNote.App.Core;
using FrostNote.App.Interop;
using FrostNote.App.Views;

namespace FrostNote.App;

public partial class App : Application
{
    /// <summary>第二个实例起来时，用它叫醒已经在跑的那个（窗口是藏起来的，广播也能收到）。</summary>
    public static readonly int ShowMessageId = Win32.RegisterWindowMessage("FrostNote.ShowPanel");

    /// <summary>explorer.exe 重启后托盘图标会消失，收到这条就补回去。</summary>
    public static readonly int TaskbarCreatedMessage = Win32.RegisterWindowMessage("TaskbarCreated");

    private Mutex? _mutex;
    private bool _ownsMutex;
    private LocalApi? _api;

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, @"Local\FrostNote.SingleInstance", out var createdNew);
        _ownsMutex = createdNew;

        if (!createdNew)
        {
            Win32.PostMessage(Win32.HWND_BROADCAST, ShowMessageId, IntPtr.Zero, IntPtr.Zero);
            Shutdown();
            return;
        }

        base.OnStartup(e);

        // 主窗口是「藏」而不是「关」，所以不能让 WPF 自己决定何时退出
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        NoteStore.Instance.Load();

        // 开机自启对账：以 settings.json 为准反推注册表。
        // 用户挪了 exe 位置、或注册表被清理工具删掉，下次启动都会自动修回来。
        ReconcileAutoStart();

        if (e.Args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase)))
        {
            SeedDemoNotes();
        }

        // --stripes 与 --demo 解耦：条纹窗只用于验收磨砂，正常启动不开
        if (e.Args.Any(a => a.Equals("--stripes", StringComparison.OrdinalIgnoreCase)))
        {
            new StripeBackdropWindow().Show();
        }

        var shell = new ShellWindow();
        MainWindow = shell;
        shell.Show();

        // 本地 HTTP 接口（DSH 交互第 2 层）：只绑 127.0.0.1，带令牌
        _api = new LocalApi(
            action =>
            {
                switch (action)
                {
                    case "show": shell.ShowFromExternal(); break;
                    case "hide": shell.HideFromExternal(); break;
                    default: shell.ToggleFromExternal(); break;
                }
            },
            () => shell.ApplyExternalSettings());
        _api.Start();

        // 截图/调试用：--settings 启动即展开外观设置
        if (e.Args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase)))
        {
            shell.ShowSettingsPanel();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _api?.Dispose();

        if (_ownsMutex)
        {
            NoteStore.Instance.Dispose();
        }

        if (_ownsMutex)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // 从来没持有过就释放会抛，忽略
            }
        }

        _mutex?.Dispose();
        base.OnExit(e);
    }

    private static void SeedDemoNotes()
    {
        var store = NoteStore.Instance;
        if (store.Notes.Count > 0) return;

        store.Add("磨砂玻璃已生效：DWM Acrylic，条纹被糊成灰");
        store.Add("右侧贴边、可拖动、Ctrl+Alt+M 呼出");
        store.Add("字体自定义：家族 / 字号 / 行高");
        store.Add("与 DSH 双向交互");
    }

    /// <summary>
    /// 开机自启以 settings.json 为准对账注册表：
    /// 勾了但注册表里没有（或被清掉、或 exe 换了路径）就补回去；
    /// 没勾却还挂着就删掉。任何异常都只记日志，绝不让启动失败。
    /// </summary>
    private static void ReconcileAutoStart()
    {
        try
        {
            var want = NoteStore.Instance.Settings.AutoStart;
            var has = AutoStart.IsEnabled();
            if (want == has) return;

            AutoStart.Set(want);
            AppLog.Write($"开机自启已对账：settings={want}，注册表现状={has} → 写入后={AutoStart.IsEnabled()}");
        }
        catch (Exception ex)
        {
            AppLog.Write("开机自启对账失败: " + ex.Message);
        }
    }
}
