using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using LabelOnce.Desktop.Controls;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace LabelOnce.Desktop.Services;

public sealed record ConfirmationOptions(string Title, string Text, string ActionText = "确认", bool Dangerous = false, bool DefaultCancel = false);

/// <summary>A content-sized, bounded dialog. No FluentWindow default minimum dimensions.</summary>
public sealed class DialogShell : FluentWindow
{
    readonly IInputElement? previousFocus = Keyboard.FocusedElement;
    public ContentControl Body { get; } = new();
    public ActionPanel Actions { get; } = new() { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,24,0,0) };
    public Grid Layout { get; } = new() { Margin = new Thickness(24) };
    public DialogShell(string title, double width = 440)
    {
        Title = title; Width = width; MinWidth = MinHeight = 0;
        SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = Application.Current.MainWindow is { IsVisible:true } owner ? owner : null;
        WindowBackdropType = WindowBackdropType.None;
        FontSize = 14; FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI");
        SetResourceReference(BackgroundProperty,"Bg2"); SetResourceReference(ForegroundProperty,"TextPrimary");
        Layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Layout.RowDefinitions.Add(new() { Height = new GridLength(1,GridUnitType.Star) });
        Layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var heading = new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,16) };
        var scroll = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll,1); Grid.SetRow(Actions,2);
        Layout.Children.Add(heading); Layout.Children.Add(scroll); Layout.Children.Add(Actions); Content = Layout;
        var area = WorkArea(Owner);
        MaxHeight = Math.Max(160,area.Height-32); MaxWidth = Math.Max(240,area.Width-32);
        Width = Math.Min(width,MaxWidth);
        Closed += (_,_) => { if (previousFocus is UIElement element && element.IsVisible && element.IsEnabled) element.Focus(); };
    }
    public Button AddAction(string label, Action action, bool primary=false, bool cancel=false, bool defaultAction=false, bool dangerous=false)
    {
        var button = new Button { Content=label, MinWidth=88, IsCancel=cancel, IsDefault=defaultAction };
        button.SetResourceReference(StyleProperty, dangerous?"DangerButton":primary?"Primary":typeof(Button));
        System.Windows.Automation.AutomationProperties.SetName(button,label);
        button.Click += (_,_) => action();
        Actions.Children.Add(button);
        if (defaultAction) Loaded += (_,_) => button.Focus();
        return button;
    }
    public static DialogShell Confirmation(ConfirmationOptions options)
    {
        var dialog = new DialogShell(options.Title);
        dialog.Body.Content = new TextBlock { Text=options.Text, TextWrapping=TextWrapping.Wrap };
        bool safe = options.Dangerous || options.DefaultCancel;
        dialog.AddAction(options.ActionText,()=>dialog.DialogResult=true,primary:!options.Dangerous,defaultAction:!safe,dangerous:options.Dangerous);
        dialog.AddAction("取消",()=>dialog.DialogResult=false,cancel:true,defaultAction:safe);
        // Destructive confirmations never execute from an accidental Enter.
        if (options.Dangerous) dialog.PreviewKeyDown += (_,e) => { if(e.Key==Key.Enter) { e.Handled=true; dialog.DialogResult=false; } };
        return dialog;
    }

    static Rect WorkArea(Window? owner)
    {
        if (owner is null) return SystemParameters.WorkArea;
        var handle = new WindowInteropHelper(owner).Handle;
        var info = new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
        if (handle!=IntPtr.Zero && GetMonitorInfo(MonitorFromWindow(handle,2),ref info))
        {
            var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(owner);
            return new Rect(info.Work.Left/dpi.DpiScaleX,info.Work.Top/dpi.DpiScaleY,
                (info.Work.Right-info.Work.Left)/dpi.DpiScaleX,(info.Work.Bottom-info.Work.Top)/dpi.DpiScaleY);
        }
        return SystemParameters.WorkArea;
    }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public NativeRect Monitor,Work; public uint Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Auto)] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
}
