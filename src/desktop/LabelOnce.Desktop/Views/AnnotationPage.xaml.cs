namespace LabelOnce.Desktop.Views;

public partial class AnnotationPage : StudioPage
{
    public AnnotationPage() => InitializeComponent();
    public override void ApplyLayout(double width,double height)=>AnnotationRoot.Margin=width<700?new System.Windows.Thickness(8,8,8,8):new System.Windows.Thickness(12,10,12,12);
}
