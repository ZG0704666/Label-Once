using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LabelOnce.Desktop.ViewModels;

namespace LabelOnce.Desktop.Views;

/// <summary>Page-local visual trees share the existing window's annotation coordinator.</summary>
public class StudioPage : UserControl
{
    protected MainWindow? Host => Window.GetWindow(this) as MainWindow;
    public StudioPage()
    {
        SetResourceReference(ForegroundProperty,"TextPrimary");
        FontSize=14; FontFamily=new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI");
        UseLayoutRounding=true; SnapsToDevicePixels=true;
    }
    public virtual void ApplyLayout(double width,double height)
    {
        // The scroll body owns page padding; reduce it as a unit on narrow windows.
        if(Content is ScrollViewer { Content:FrameworkElement body }) body.Margin=new Thickness(width<900?16:24);
    }
    protected void FileSelection(object sender,SelectionChangedEventArgs e)=>Host?.FileSelection(sender,e);
    protected void ClassSelection(object sender,SelectionChangedEventArgs e)=>Host?.ClassSelection(sender,e);
    protected void ObjectSelection(object sender,SelectionChangedEventArgs e)=>Host?.ObjectSelection(sender,e);
    protected void ExperimentSelection(object sender,SelectionChangedEventArgs e)=>Host?.ExperimentSelection(sender,e);
    protected void CompareExperiments(object sender,RoutedEventArgs e)=>Host?.CompareExperiments(sender,e);
    protected void TrashImages(object sender,RoutedEventArgs e)=>Host?.TrashImages(sender,e);
    protected void TransferImages(object sender,RoutedEventArgs e)=>Host?.TransferImages(sender,e);
    protected void ToggleSidebar(object sender,RoutedEventArgs e)=>Host?.ToggleSidebar(sender,e);
    protected void ToggleFocus(object sender,RoutedEventArgs e)=>Host?.ToggleFocus(sender,e);
    protected void ToggleLogs(object sender,RoutedEventArgs e)=>Host?.ToggleLogs(sender,e);
    protected void ToggleAnnotationSettings(object sender,RoutedEventArgs e)=>Host?.ToggleAnnotationSettings(sender,e);
    protected void AnnotateDoubleClick(object sender,MouseButtonEventArgs e)=>Host?.AnnotateDoubleClick(sender,e);
    protected void RecentProject(object sender,MouseButtonEventArgs e)=>Host?.RecentProject(sender,e);
    protected async void RecentKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Enter && sender is ListBox { SelectedItem:StudioViewModel.RecentEntry entry } && DataContext is StudioViewModel vm)
        { e.Handled=true; await vm.Safe(()=>vm.OpenProject(entry.Path)); }
    }
    protected void ProjectMenu(object sender,RoutedEventArgs e)
    {
        if(sender is Button button && button.ContextMenu is { } menu)
        { menu.DataContext=DataContext; menu.PlacementTarget=button; menu.IsOpen=true; }
    }
}
