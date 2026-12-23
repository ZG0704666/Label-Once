using System.Windows;

namespace LabelOnce.Desktop.Views;

public partial class SettingsPage : StudioPage
{
    public SettingsPage() => InitializeComponent();
    public override void ApplyLayout(double width,double height)=>SettingsBody.Margin=width<700?new Thickness(12,12,12,16):new Thickness(24,20,24,24);
}
