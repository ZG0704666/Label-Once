using System.Windows;

namespace LabelOnce.Desktop.Views;

public partial class HomePage : StudioPage
{
    public HomePage() => InitializeComponent();
    public override void ApplyLayout(double width,double height)=>HomeBody.Margin=width<700?new Thickness(14,16,14,20):width<1000?new Thickness(24,22,24,26):new Thickness(36,28,36,32);
}
