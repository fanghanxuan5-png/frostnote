using System.IO;
using System.Runtime.InteropServices;
using FrostNote.App.Core;

namespace FrostNote.App.Interop;

/// <summary>
/// 托盘图标。刻意不用 WinForms 的 NotifyIcon —— 引 whole WinForms 框架只为一个小图标
/// 不划算（内存指标要抠），这里直接 Shell_NotifyIcon。
/// 回调消息发给宿主窗口的 WndProc，由宿主转给 <see cref="HandleMessage"/>。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const string IconResourceName = "FrostNote.App.Assets.app.ico";

    private readonly IntPtr _hwnd;
    private readonly int _id;
    private readonly int _callbackMessage;
    private readonly string _iconPath;
    private IntPtr _hIcon;
    private bool _added;

    public TrayIcon(IntPtr hwnd, int id = 1)
    {
        _hwnd = hwnd;
        _id = id;
        _callbackMessage = 0x8000 + 0x21; // WM_APP + 33，避开别人常用的值
        _iconPath = EnsureIconFile();
    }

    /// <summary>托盘消息的 wParam 匹配值；宿主 WndProc 用它判断这条消息归自己。</summary>
    public int CallbackMessage => _callbackMessage;

    public event Action? LeftClick;

    public event Action? RightClick;

    public void Show(string tooltip)
    {
        _hIcon = LoadIconHandle(_iconPath);

        var data = new Win32.NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<Win32.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = _id,
            uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP,
            uCallbackMessage = _callbackMessage,
            hIcon = _hIcon,
            szTip = tooltip.Length > 127 ? tooltip[..127] : tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

        _added = Win32.Shell_NotifyIcon(Win32.NIM_ADD, ref data);
        if (!_added)
        {
            var err = Marshal.GetLastWin32Error();
            AppLog.Write($"托盘图标添加失败 err={err} hwnd=0x{_hwnd.ToInt64():X} hIcon=0x{_hIcon.ToInt64():X} " +
                         $"cbSize={data.cbSize} icon={_iconPath} exists={File.Exists(_iconPath)}");
        }
    }

    /// <summary>资源管理器重启后托盘图标会消失，需要重新加一次。</summary>
    public void ReAdd(string tooltip)
    {
        if (_added)
        {
            var del = MakeDeleteData();
            Win32.Shell_NotifyIcon(Win32.NIM_DELETE, ref del);
        }

        _added = false;
        Show(tooltip);
    }

    /// <summary>处理 WndProc 收到的托盘消息；返回 true 表示已消费。</summary>
    public bool HandleMessage(int msg, IntPtr lParam)
    {
        if (msg != _callbackMessage) return false;

        switch ((int)(lParam.ToInt64() & 0xFFFF))
        {
            case Win32.WM_LBUTTONUP:
            case Win32.WM_LBUTTONDBLCLK:
                LeftClick?.Invoke();
                return true;
            case Win32.WM_RBUTTONUP:
                RightClick?.Invoke();
                return true;
            default:
                return false;
        }
    }

    private Win32.NOTIFYICONDATA MakeDeleteData() => new()
    {
        cbSize = Marshal.SizeOf<Win32.NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = _id,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private static IntPtr LoadIconHandle(string path)
    {
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            var handle = Win32.LoadImage(IntPtr.Zero, path, Win32.IMAGE_ICON, 0, 0, Win32.LR_LOADFROMFILE);
            if (handle != IntPtr.Zero) return handle;
        }

        return Win32.LoadIcon(IntPtr.Zero, new IntPtr(Win32.IDI_APPLICATION));
    }

    /// <summary>
    /// 图标以嵌入资源形式随程序走（为 M6 单文件发布留路），首次运行摊到本地目录，
    /// LoadImage 只认路径，所以必须落个文件。
    /// </summary>
    private static string EnsureIconFile()
    {
        var target = Path.Combine(NoteStore.DataDir, "app.ico");
        try
        {
            if (File.Exists(target) && new FileInfo(target).Length > 0) return target;

            Directory.CreateDirectory(NoteStore.DataDir);
            var asm = typeof(TrayIcon).Assembly;
            using var stream = asm.GetManifestResourceStream(IconResourceName);
            if (stream is null)
            {
                AppLog.Write("找不到嵌入图标资源: " + IconResourceName);
                return target;
            }

            using var file = File.Create(target);
            stream.CopyTo(file);
            return target;
        }
        catch (Exception ex)
        {
            AppLog.Write("释放图标失败: " + ex.Message);
            return target;
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = MakeDeleteData();
            Win32.Shell_NotifyIcon(Win32.NIM_DELETE, ref data);
            _added = false;
        }

        if (_hIcon != IntPtr.Zero)
        {
            Win32.DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }
}
