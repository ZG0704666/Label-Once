using System.Windows;
using System.Windows.Controls;
namespace LabelOnce.Desktop.Views;
public partial class LibraryPage : StudioPage
{
    bool preview, narrow;
    double listWidth=320;
    public LibraryPage() => InitializeComponent();
    public override void ApplyLayout(double width,double height)
    {
        bool next=width<900;
        if(next && !narrow && FilesColumn.ActualWidth>0)listWidth=FilesColumn.ActualWidth;
        narrow=next;
        FilesColumn.Width=narrow?new GridLength(preview?0:1,GridUnitType.Star):new GridLength(listWidth);
        FilesSplitterColumn.Width=new GridLength(narrow?0:8);
        LibrarySplit.ColumnDefinitions[2].Width=narrow?new GridLength(preview?1:0,GridUnitType.Star):new GridLength(1,GridUnitType.Star);
        FilesPane.Visibility=narrow&&preview?Visibility.Collapsed:Visibility.Visible;
        PreviewPane.Visibility=narrow&&!preview?Visibility.Collapsed:Visibility.Visible;
        FilesSplitter.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
    }
    void ToggleLibraryPreview(object sender,RoutedEventArgs e){preview=!preview;ApplyLayout(Host?.ActualWidth??ActualWidth,ActualHeight);}
}
