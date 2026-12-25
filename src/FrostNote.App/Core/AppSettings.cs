namespace FrostNote.App.Core;

public sealed class AppSettings
{
    public string FontFamily { get; set; } = "Microsoft YaHei UI";

    public double FontSize { get; set; } = 14;

    /// <summary>行高（像素）。界面上换算成倍率显示，落盘用绝对值，避免不同字号下倍率失真。</summary>
    public double LineHeight { get; set; } = 22;

    /// <summary>acrylic / mica / solid</summary>
    public string GlassMode { get; set; } = "acrylic";

    public bool AutoStart { get; set; }

    public bool ShowCompleted { get; set; } = true;

    public WindowPlacement? Placement { get; set; }

    /// <summary>本地接口开关（DSH 交互第 2 层）。关掉就完全不监听端口。</summary>
    public bool ApiEnabled { get; set; } = true;

    /// <summary>本地接口端口，只绑 127.0.0.1，不对外。</summary>
    public int ApiPort { get; set; } = 5117;

    /// <summary>本地接口令牌，首次运行自动生成。请求头 X-FrostNote-Token 或 ?token= 都要对得上。</summary>
    public string ApiToken { get; set; } = string.Empty;
}

public sealed class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; } = 360;
    public double Height { get; set; } = 720;
}
