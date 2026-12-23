using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using LabelOnce.Desktop.ViewModels;

namespace LabelOnce.Desktop.Views;

public partial class TrainingPage : StudioPage
{
    StudioViewModel? vm;
    bool results;
    public TrainingPage()
    {
        InitializeComponent();
        DataContextChanged+=(_,_)=>Attach(DataContext as StudioViewModel);
    }
    void Attach(StudioViewModel? model)
    {
        if(ReferenceEquals(vm,model))return;
        if(vm is not null)vm.PropertyChanged-=OnViewModelChanged;
        vm=model;
        if(vm is null)return;
        vm.PropertyChanged+=OnViewModelChanged;
        SetResults(vm.TrainingRunning);
    }
    void OnViewModelChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(vm is null)return;
        if(e.PropertyName==nameof(StudioViewModel.TrainingRunning)&&vm.TrainingRunning)SetResults(true);
        else if(e.PropertyName==nameof(StudioViewModel.Project)&&!vm.Busy)SetResults(false);
    }
    void SetResults(bool show)
    {
        results=show;
        ConfigView.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        ResultsView.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(show&&vm is { Busy:false }&&ExperimentList.SelectedIndex<0&&ExperimentList.Items.Count>0)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(results&&ExperimentList.SelectedIndex<0&&ExperimentList.Items.Count>0)ExperimentList.SelectedIndex=0;}));
    }
    void ShowResults(object sender,RoutedEventArgs e){SetResults(true);if(vm is { Busy:false }&&ExperimentList.SelectedIndex<0&&ExperimentList.Items.Count>0)ExperimentList.SelectedIndex=0;}
    void ShowConfig(object sender,RoutedEventArgs e)=>SetResults(false);
    void VersionMenu(object sender,RoutedEventArgs e)=>ProjectMenu(sender,e);
    public override void ApplyLayout(double width,double height)
    {
        var margin=width<700?new Thickness(12,12,12,16):new Thickness(24,20,24,24);
        ConfigBody.Margin=margin;ResultsBody.Margin=margin;ChartHost.Height=width<700?280:360;
    }
}
