using System.Windows;
namespace LabelOnce.Desktop.Views;
public partial class TrainingPage : StudioPage
{
    bool results,narrow; double parametersWidth=320;
    public TrainingPage()=>InitializeComponent();
    public override void ApplyLayout(double width,double height)
    {
        bool next=width<900;
        if(next&&!narrow&&ParametersColumn.ActualWidth>0)parametersWidth=ParametersColumn.ActualWidth;
        narrow=next;
        ParametersColumn.Width=narrow?new GridLength(results?0:1,GridUnitType.Star):new GridLength(parametersWidth);
        TrainingSplitterColumn.Width=new GridLength(narrow?0:8);
        ParametersPane.Visibility=narrow&&results?Visibility.Collapsed:Visibility.Visible;
        ResultsPane.Visibility=narrow&&!results?Visibility.Collapsed:Visibility.Visible;
        var grid=(System.Windows.Controls.Grid)ResultsPane.Parent;
        grid.ColumnDefinitions[2].Width=narrow?new GridLength(results?1:0,GridUnitType.Star):new GridLength(1,GridUnitType.Star);
        TrainingSplitter.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
    }
    void ToggleTrainingPane(object sender,RoutedEventArgs e){results=!results;ApplyLayout(Host?.ActualWidth??ActualWidth,ActualHeight);}
}
