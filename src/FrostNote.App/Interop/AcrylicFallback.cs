using System.Runtime.InteropServices;

namespace FrostNote.App.Interop;

/// <summary>
/// 兜底方案：SetWindowCompositionAttribute + ACCENT_ENABLE_ACRYLICBLURBEHIND。
/// 未文档化 API，Win10 1803+ 可用；当 DWM SystemBackdrop 不生效（远程桌面、部分驱动）时用它。
/// </summary>
internal static class AcrylicFallback
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor; // AABBGGRR
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    /// <param name="tintArgb">例如 0x99101418</param>
    public static bool Enable(IntPtr hwnd, uint tintArgb)
    {
        // AABBGGRR
        var a = (tintArgb >> 24) & 0xFF;
        var r = (tintArgb >> 16) & 0xFF;
        var g = (tintArgb >> 8) & 0xFF;
        var b = tintArgb & 0xFF;
        var gradient = (a << 24) | (b << 16) | (g << 8) | r;

        var policy = new AccentPolicy
        {
            AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
            AccentFlags = 2,
            GradientColor = unchecked((int)gradient),
        };

        var size = Marshal.SizeOf<AccentPolicy>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size,
            };
            return SetWindowCompositionAttribute(hwnd, ref data) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    public static bool DisableBlur(IntPtr hwnd)
    {
        var policy = new AccentPolicy { AccentState = 0, AccentFlags = 0, GradientColor = 0 };
        var size = Marshal.SizeOf<AccentPolicy>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size,
            };
            return SetWindowCompositionAttribute(hwnd, ref data) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }
}
