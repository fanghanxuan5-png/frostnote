using System.Runtime.InteropServices;

namespace FrostNote.App.Interop;

/// <summary>
/// DWM 原生磨砂玻璃（Win11 22H2+ 的 SystemBackdrop）。
/// 这是"Mica / Acrylic"两档的统一入口。
/// </summary>
internal static class DwmApi
{
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    public const int DWMWCP_ROUND = 2;
    public const int DWMWCP_ROUNDSMALL = 3;

    public const int DWMSBT_AUTO = 0;
    public const int DWMSBT_NONE = 1;
    public const int DWMSBT_MAINWINDOW = 2;      // Mica：取桌面壁纸色调
    public const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic：实时模糊身后窗口
    public const int DWMSBT_TABBEDWINDOW = 4;    // Mica Alt

    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    /// <summary>系统是否支持 SystemBackdrop（Win11 22H2 / build 22621 起）。</summary>
    public static bool SupportsSystemBackdrop => Environment.OSVersion.Version.Build >= 22621;

    /// <summary>把客户区交给 DWM 用 backdrop 填充。必须在窗口有 HWND 之后、显示之前/之后都可以调。</summary>
    public static bool ExtendFrameIntoClientArea(IntPtr hwnd)
    {
        var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
        return DwmExtendFrameIntoClientArea(hwnd, ref margins) == 0;
    }

    public static bool TrySetBackdropType(IntPtr hwnd, int type)
    {
        var v = type;
        return DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref v, sizeof(int)) == 0;
    }

    public static void SetRoundedCorners(IntPtr hwnd, bool round)
    {
        var v = round ? DWMWCP_ROUND : DWMWCP_ROUNDSMALL;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref v, sizeof(int));
    }

    public static void SetDarkMode(IntPtr hwnd, bool dark)
    {
        var v = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref v, sizeof(int));
    }
}
