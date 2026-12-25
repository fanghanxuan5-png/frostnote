using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FrostNote.App.Core;
using FrostNote.App.Interop;

namespace FrostNote.App.Views;

public partial class ShellWindow : Window, INotifyPropertyChanged
{
    private const int HotkeyId = 0x4654;
    private const uint HotkeyVk = 0x4D; // M

    private readonly NoteStore _store = NoteStore.Instance;
    private HwndSource? _source;
    private IntPtr _hwnd;
    private TrayIcon? _tray;
    private DispatcherTimer? _placementTimer;
    private bool _allowClose;
    private bool _suppressEvents;
    private bool _fontsLoaded;

    public ShellWindow()
    {
        InitializeComponent();
        DataContext = this;

        ApplyPlacement();
        ApplyTypography();
        UpdateCounter();

        List.ItemsSource = _store.Notes;
        _store.Notes.CollectionChanged += OnNotesChanged;
        foreach (var note in _store.Notes) note.PropertyChanged += OnNotePropertyChanged;

        Input.TextChanged += (_, _) =>
            InputHint.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        LocationChanged += (_, _) => SavePlacementSoon();
        SizeChanged += (_, _) => SavePlacementSoon();

        Loaded += (_, _) =>
        {
            ApplyGlass();
            Input.Focus();
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CountText { get; private set; } = string.Empty;

    /// <summary>条目字号；模板里的 TextBlock 直接绑它（Style 的 Setter 不支持 Binding）。</summary>
    public double ItemFontSize => _store.Settings.FontSize;

    public double ItemLineHeight => _store.Settings.LineHeight;

    // ---------- 生命周期 ----------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _source = PresentationSource.FromVisual(this) as HwndSource;
        _source?.AddHook(WndProc);
        _hwnd = new WindowInteropHelper(this).Handle;

        _tray = new TrayIcon(_hwnd);
        _tray.LeftClick += TogglePanel;
        _tray.RightClick += ShowTrayMenu;
        _tray.Show("FrostNote · 备忘录");

        if (!Win32.RegisterHotKey(_hwnd, HotkeyId, Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT, HotkeyVk))
        {
            AppLog.Write("热键 Ctrl+Alt+M 注册失败（可能被别的程序占用）");
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // 关窗默认只是藏起来：常驻的东西不该被误关掉
            e.Cancel = true;
            HidePanel();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_hwnd != IntPtr.Zero)
        {
            Win32.UnregisterHotKey(_hwnd, HotkeyId);
        }

        _source?.RemoveHook(WndProc);
        _source = null;
        _tray?.Dispose();
        _tray = null;

        _store.Notes.CollectionChanged -= OnNotesChanged;
        foreach (var note in _store.Notes) note.PropertyChanged -= OnNotePropertyChanged;

        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == App.ShowMessageId)
        {
            ShowPanel();
            handled = true;
        }
        else if (msg == Win32.WM_HOTKEY)
        {
            TogglePanel();
            handled = true;
        }
        else if (_tray is not null && _tray.HandleMessage(msg, lParam))
        {
            handled = true;
        }
        else if (msg == App.TaskbarCreatedMessage)
        {
            _tray?.ReAdd("FrostNote · 备忘录");
        }

        return IntPtr.Zero;
    }

    // ---------- 磨砂玻璃 ----------

    private void ApplyGlass()
    {
        if (_hwnd == IntPtr.Zero) return;

        DwmApi.SetRoundedCorners(_hwnd, true);
        DwmApi.SetDarkMode(_hwnd, true);

        // 非分层窗口的关键一步：让 WPF 的合成目标透出 DWM 画的 backdrop
        TryMakeCompositionTransparent();

        if (!DwmApi.SupportsSystemBackdrop)
        {
            Panel.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x0E, 0x11, 0x16));
            AppLog.Write("系统不支持 SystemBackdrop，退回纯色");
            return;
        }

        DwmApi.ExtendFrameIntoClientArea(_hwnd);

        var mode = _store.Settings.GlassMode;
        var type = mode switch
        {
            "mica" => DwmApi.DWMSBT_MAINWINDOW,
            "solid" => DwmApi.DWMSBT_NONE,
            _ => DwmApi.DWMSBT_TRANSIENTWINDOW,
        };

        var ok = DwmApi.TrySetBackdropType(_hwnd, type);
        AppLog.Write($"玻璃已应用 mode={mode} type={type} ok={ok}");

        Panel.Background = mode == "solid"
            ? new SolidColorBrush(Color.FromArgb(0xE6, 0x0E, 0x11, 0x16))
            : (Brush)FindResource("PanelTint");
    }

    /// <summary>
    /// WPF 的 D3D 交换链默认不透明（透明画刷会被清成黑），这是「扩展边框了却看不见磨砂」的根因。
    /// BackgroundColor 在 BCL 里是 internal，所以走反射；且必须在 HWND 建好之后调用。
    /// </summary>
    private void TryMakeCompositionTransparent()
    {
        try
        {
            var target = PresentationSource.FromVisual(this)?.CompositionTarget;
            if (target is null) return;

            var prop = target.GetType().GetProperty("BackgroundColor");
            prop?.SetValue(target, Colors.Transparent);
        }
        catch (Exception ex)
        {
            AppLog.Write("设置透明合成目标失败: " + ex.Message);
        }
    }

    // ---------- 字体 ----------

    private void ApplyTypography()
    {
        var s = _store.Settings;

        FontFamily = new FontFamily(s.FontFamily);
        FontSizeText.Text = ((int)Math.Round(s.FontSize)).ToString();
        LineHeightText.Text = ((int)Math.Round(s.LineHeight)).ToString();

        OnPropertyChanged(nameof(ItemFontSize));
        OnPropertyChanged(nameof(ItemLineHeight));
    }

    private void LoadFonts()
    {
        _fontsLoaded = true;
        try
        {
            var names = Fonts.SystemFontFamilies
                .Select(f => f.Source)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.CurrentCulture)
                .ToList();

            FontCombo.ItemsSource = names;
        }
        catch (Exception ex)
        {
            AppLog.Write("枚举系统字体失败: " + ex.Message);
        }
    }

    private void ChangeFontSize(double delta)
    {
        var s = _store.Settings;
        s.FontSize = Math.Clamp(s.FontSize + delta, 11, 26);
        ApplyTypography();
        _store.SaveSettingsNow();
    }

    private void ChangeLineHeight(double delta)
    {
        var s = _store.Settings;
        s.LineHeight = Math.Clamp(s.LineHeight + delta, 14, 44);
        ApplyTypography();
        _store.SaveSettingsNow();
    }

    // ---------- 位置记忆 ----------

    private void ApplyPlacement()
    {
        var wa = SystemParameters.WorkArea;
        var p = _store.Settings.Placement;

        if (p is not null && p.Width > 100 && p.Height > 100
            && p.Left > wa.Left - 200 && p.Left < wa.Right - 100
            && p.Top > wa.Top - 200 && p.Top < wa.Bottom - 100)
        {
            Width = Math.Clamp(p.Width, 280, wa.Width);
            Height = Math.Clamp(p.Height, 220, wa.Height);
            Left = p.Left;
            Top = p.Top;
            return;
        }

        // 首次：贴右侧
        Width = 360;
        Height = Math.Min(720, wa.Height - 96);
        Left = wa.Right - Width - 24;
        Top = wa.Top + 48;
    }

    private void SavePlacementSoon()
    {
        if (_placementTimer is null)
        {
            _placementTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _placementTimer.Tick += (_, _) =>
            {
                _placementTimer!.Stop();
                SavePlacement();
            };
        }

        _placementTimer.Stop();
        _placementTimer.Start();
    }

    private void SavePlacement()
    {
        if (WindowState != WindowState.Normal || ActualWidth < 100) return;

        _store.Settings.Placement = new WindowPlacement
        {
            Left = Left,
            Top = Top,
            Width = ActualWidth,
            Height = ActualHeight,
        };
        _store.SaveSettingsNow();
    }

    // ---------- 显示/隐藏 ----------

    private void ShowPanel()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

        // Topmost 翻一下，绕过「系统不允许后台进程抢焦点」的限制
        Topmost = false;
        Topmost = true;
        Activate();
        Input.Focus();
    }

    private void HidePanel()
    {
        SavePlacement();
        Hide();
    }

    private void TogglePanel()
    {
        if (IsVisible && IsActive) HidePanel();
        else ShowPanel();
    }

    // ---------- 给本地接口（DSH）用的对外入口 ----------

    public void ShowFromExternal() => ShowPanel();

    public void HideFromExternal() => HidePanel();

    public void ToggleFromExternal() => TogglePanel();

    private void QuitApp()
    {
        _allowClose = true;
        SavePlacement();
        Application.Current.Shutdown();
    }

    private void ShowTrayMenu()
    {
        var menu = new ContextMenu();

        var toggle = new MenuItem { Header = IsVisible ? "隐藏面板" : "显示面板" };
        toggle.Click += (_, _) => TogglePanel();

        var settings = new MenuItem { Header = "外观设置…" };
        settings.Click += (_, _) =>
        {
            ShowPanel();
            OpenSettings();
        };

        var quit = new MenuItem { Header = "退出" };
        quit.Click += (_, _) => QuitApp();

        menu.Items.Add(toggle);
        menu.Items.Add(settings);
        menu.Items.Add(new Separator());
        menu.Items.Add(quit);

        menu.Placement = PlacementMode.MousePoint;
        Win32.SetForegroundWindow(_hwnd); // 不置前的话菜单点外面不会自己关
        menu.IsOpen = true;
    }

    // ---------- 界面事件 ----------

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => HidePanel();

    private void Close_Click(object sender, RoutedEventArgs e) => QuitApp();

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(Input.Text))
        {
            _store.Add(Input.Text);
            Input.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (SettingsLayer.Visibility == Visibility.Visible) CloseSettings();
            else Input.Clear();
        }
    }

    private void Row_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        if (sender is FrameworkElement { DataContext: NoteItem note })
        {
            note.IsEditing = true;
            e.Handled = true;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NoteItem note })
        {
            _store.Remove(note);
        }
    }

    // ---------- 拖拽排序 ----------

    private Point _dragStartPoint;
    private NoteItem? _dragCandidate;

    private void Row_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        if (e.OriginalSource is not DependencyObject src) return;
        // 勾选框、删除按钮、行内编辑框上的按下都不算拖拽
        if (FindAncestor<CheckBox>(src) != null) return;
        if (FindAncestor<Button>(src) != null) return;
        if (FindAncestor<TextBox>(src) != null) return;

        if (sender is FrameworkElement { DataContext: NoteItem note })
        {
            _dragCandidate = note;
            _dragStartPoint = e.GetPosition(this);
        }
    }

    private void Row_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragCandidate = null;
            return;
        }

        var now = e.GetPosition(this);
        if (Math.Abs(now.X - _dragStartPoint.X) < 4 && Math.Abs(now.Y - _dragStartPoint.Y) < 4) return;

        var item = _dragCandidate;
        _dragCandidate = null; // 先清，免得松手后残留的 MouseMove 再拖一次
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(NoteItem), item), DragDropEffects.Move);
        }
        finally
        {
            ClearDragHint();
        }
    }

    private void List_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(NoteItem)))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        ShowDragHint(e.GetPosition(List));
        e.Handled = true;
    }

    private void List_DragLeave(object sender, DragEventArgs e) => ClearDragHint();

    private void List_Drop(object sender, DragEventArgs e)
    {
        ClearDragHint();
        if (e.Data.GetData(typeof(NoteItem)) is not NoteItem dragged) return;

        var oldIndex = _store.Notes.IndexOf(dragged);
        if (oldIndex < 0) return;

        var (index, after) = ComputeDropTarget(e.GetPosition(List));
        var target = after ? index + 1 : index;
        if (target > oldIndex) target--; // 自己被抽走后，目标下标要往前挪一格
        target = Math.Clamp(target, 0, _store.Notes.Count - 1);

        e.Handled = true;
        _store.Move(oldIndex, target);
    }

    /// <summary>按几何位置算插入点：落在某行上半 → 插在它前面，下半 → 插在它后面。</summary>
    private (int Index, bool After) ComputeDropTarget(Point p)
    {
        var notes = _store.Notes;
        for (var i = 0; i < notes.Count; i++)
        {
            if (List.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement fe || !fe.IsVisible) continue;

            var origin = fe.TranslatePoint(new Point(0, 0), List);
            var half = fe.ActualHeight / 2;
            if (p.Y < origin.Y + half) return (i, false);
            if (p.Y < origin.Y + fe.ActualHeight) return (i, true);
        }

        return (Math.Max(0, notes.Count - 1), true);
    }

    private void ShowDragHint(Point p)
    {
        var notes = _store.Notes;
        if (notes.Count == 0) return;

        var (index, after) = ComputeDropTarget(p);
        index = Math.Clamp(index, 0, notes.Count - 1);

        for (var i = 0; i < notes.Count; i++)
        {
            notes[i].DragHint = i == index ? (after ? "below" : "above") : "none";
        }
    }

    private void ClearDragHint()
    {
        foreach (var note in _store.Notes) note.DragHint = "none";
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null && node is not T)
        {
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return node as T;
    }

    private void Edit_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || !box.IsVisible) return;

        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    private void Edit_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: NoteItem note }) return;

        if (e.Key is Key.Enter)
        {
            note.IsEditing = false;
            e.Handled = true;
        }
        else if (e.Key is Key.Escape)
        {
            note.IsEditing = false;
            e.Handled = true;
        }
    }

    private void Edit_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: NoteItem note })
        {
            note.IsEditing = false;
        }
    }

    // ---------- 设置面板 ----------

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>调试/截图用：启动后直接把设置层打开（--settings）。</summary>
    public void ShowSettingsPanel() => OpenSettings();

    private void OpenSettings()
    {
        if (!_fontsLoaded) LoadFonts();
        SyncSettingsUi();
        SettingsLayer.Visibility = Visibility.Visible;
    }

    private void CloseSettings_Click(object sender, RoutedEventArgs e) => CloseSettings();

    private void CloseSettings()
    {
        SettingsLayer.Visibility = Visibility.Collapsed;
        Input.Focus();
    }

    /// <summary>本地接口（DSH）改完字体/玻璃后，把界面拉回与 settings 一致。</summary>
    public void ApplyExternalSettings()
    {
        ApplyGlass();
        ApplyTypography();
        if (!_fontsLoaded) LoadFonts();
        SyncSettingsUi();
    }

    private void SyncSettingsUi()
    {
        _suppressEvents = true;
        try
        {
            var s = _store.Settings;

            FontCombo.SelectedItem = s.FontFamily;
            FontSizeText.Text = ((int)Math.Round(s.FontSize)).ToString();
            LineHeightText.Text = ((int)Math.Round(s.LineHeight)).ToString();

            GlassAcrylic.IsChecked = s.GlassMode == "acrylic";
            GlassMica.IsChecked = s.GlassMode == "mica";
            GlassSolid.IsChecked = s.GlassMode is not ("acrylic" or "mica");

            AutoStartCheck.IsChecked = AutoStart.IsEnabled();
            DataPathText.Text = "数据文件：" + NoteStore.NotesPath;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void FontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (FontCombo.SelectedItem is not string name) return;

        _store.Settings.FontFamily = name;
        ApplyTypography();
        _store.SaveSettingsNow();
    }

    private void FontSizeMinus_Click(object sender, RoutedEventArgs e) => ChangeFontSize(-1);

    private void FontSizePlus_Click(object sender, RoutedEventArgs e) => ChangeFontSize(+1);

    private void LineHeightMinus_Click(object sender, RoutedEventArgs e) => ChangeLineHeight(-2);

    private void LineHeightPlus_Click(object sender, RoutedEventArgs e) => ChangeLineHeight(+2);

    private void Glass_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender is not RadioButton { Tag: string mode }) return;

        AppLog.Write($"Glass_Checked tag={mode}（谁点的？）\n{Environment.StackTrace}");

        _store.Settings.GlassMode = mode;
        ApplyGlass();
        _store.SaveSettingsNow();
    }

    private void AutoStart_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;

        var enabled = AutoStartCheck.IsChecked == true;
        _store.Settings.AutoStart = enabled;
        AutoStart.Set(enabled);
        _store.SaveSettingsNow();
    }

    // ---------- 通知 ----------

    private void OnNotesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (NoteItem old in e.OldItems) old.PropertyChanged -= OnNotePropertyChanged;
        }

        if (e.NewItems is not null)
        {
            foreach (NoteItem added in e.NewItems) added.PropertyChanged += OnNotePropertyChanged;
        }

        UpdateCounter();
    }

    private void OnNotePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NoteItem.IsDone)) UpdateCounter();
    }

    private void UpdateCounter()
    {
        var total = _store.Notes.Count;
        var done = _store.Notes.Count(n => n.IsDone);
        CountText = total == 0 ? "空" : $"{done}/{total}";
        OnPropertyChanged(nameof(CountText));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
