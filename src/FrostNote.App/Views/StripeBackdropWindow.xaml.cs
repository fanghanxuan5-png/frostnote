using System.Windows;

namespace FrostNote.App.Views;

/// <summary>
/// 仅用于 M0 验收：铺满屏幕的高对比条纹，用来客观判定面板是否真的在模糊背景。
/// 必须置顶，否则会被聊天软件的置顶窗口压住（第一次就踩了）。
/// </summary>
public partial class StripeBackdropWindow : Window
{
    public StripeBackdropWindow()
    {
        InitializeComponent();

        var wa = SystemParameters.WorkArea;
        Left = wa.Left;
        Top = wa.Top;
        Width = wa.Width;
        Height = wa.Height;
        Topmost = true;
        ShowActivated = false;
    }
}
