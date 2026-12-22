using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LabelOnce.Desktop.ViewModels;
using Wpf.Ui.Controls;
using Microsoft.Win32;
namespace LabelOnce.Desktop;
public partial class MainWindow : FluentWindow
{
    readonly StudioViewModel vm=new();
    internal Controls.AnnotationCanvas Canvas => (Controls.AnnotationCanvas)AnnotationPage.FindName("Canvas");
    internal Controls.AnnotationCanvas LibraryCanvas => (Controls.AnnotationCanvas)LibraryPage.FindName("LibraryCanvas");
    internal Border VideoBar => (Border)AnnotationPage.FindName("VideoBar");
    internal ListBox ObjectList => (ListBox)AnnotationPage.FindName("ObjectList");
    internal ListBox ClassList => (ListBox)AnnotationPage.FindName("ClassList");
    internal ListBox AnnotationFiles => (ListBox)AnnotationPage.FindName("AnnotationFiles");
    internal ListBox LibraryFiles => (ListBox)LibraryPage.FindName("LibraryFiles");
    internal ListBox ExperimentList => (ListBox)TrainingPage.FindName("ExperimentList");
    internal ColumnDefinition SidebarColumn => (ColumnDefinition)AnnotationPage.FindName("SidebarColumn");
    internal ColumnDefinition SidebarSplitterColumn => (ColumnDefinition)AnnotationPage.FindName("SidebarSplitterColumn");
    internal Border Sidebar => (Border)AnnotationPage.FindName("Sidebar");
    internal GridSplitter SidebarSplitter => (GridSplitter)AnnotationPage.FindName("SidebarSplitter");
    internal Expander AiAdvancedSettings => (Expander)SettingsPage.FindName("AiAdvancedSettings");
    internal Grid AnnotationWorkspace => (Grid)AnnotationPage.FindName("AnnotationWorkspace");
    bool syncing,focus,manualSidebar,closing;
    bool confirmingCandidate;
    DateTime lastEscape;
    double sidebarWidth=280;
    public MainWindow():this(true) { }
    public MainWindow(bool openCommandLineProject,bool initializeBackend=true)
    {
        InitializeComponent();DataContext=vm;LibraryCanvas.ReadOnly=true;
        RegisterName("Canvas",Canvas);RegisterName("ToolDraw",AnnotationPage.FindName("ToolDraw")!);RegisterName("ToolPolygon",AnnotationPage.FindName("ToolPolygon")!);RegisterName("ToolSelect",AnnotationPage.FindName("ToolSelect")!);RegisterName("ToolSamPositive",AnnotationPage.FindName("ToolSamPositive")!);RegisterName("ToolSamNegative",AnnotationPage.FindName("ToolSamNegative")!);RegisterName("ToolSamBox",AnnotationPage.FindName("ToolSamBox")!);RegisterName("LibraryCanvas",LibraryCanvas);RegisterName("VideoBar",VideoBar);RegisterName("ObjectList",ObjectList);RegisterName("ClassList",ClassList);RegisterName("AnnotationFiles",AnnotationFiles);RegisterName("LibraryFiles",LibraryFiles);RegisterName("ExperimentList",ExperimentList);RegisterName("SidebarColumn",SidebarColumn);RegisterName("SidebarSplitterColumn",SidebarSplitterColumn);RegisterName("Sidebar",Sidebar);RegisterName("SidebarSplitter",SidebarSplitter);RegisterName("AiAdvancedSettings",AiAdvancedSettings);RegisterName("AnnotationWorkspace",AnnotationWorkspace);
        ShowPage(vm.Page);
        vm.ResolveCandidate=ResolveCandidate;
        Canvas.CandidateReady+=candidate=>{ _ = vm.Safe(async()=>{ await ConfirmCandidate(); }); };
        PreviewKeyDown+=WindowKeyDown;
        vm.GetBoxes=()=>Canvas.Boxes.Select(b=>b.Copy()).ToList();vm.GetNextId=()=>Canvas.NextTargetId;vm.GetSamLabel=()=>Canvas.Mode=="sam-negative"?0:1;Canvas.SamStateChanged+=(state,infer)=>_=vm.Safe(()=>vm.SetSamState(state,infer));Canvas.NewTarget+=vm.NewSamTarget;Canvas.ModeChanged+=mode=>{if(mode.StartsWith("sam")||mode=="roi")vm.AnnotationMethod="SAM 辅助";UpdateToolStates(mode);};UpdateToolStates(Canvas.Mode);
        vm.DocumentChanged+=doc=>
        {
            syncing=true;
            vm.CurrentSourcePath=doc.Source;
            try{Canvas.Classes=LibraryCanvas.Classes=vm.Classes.ToArray();Canvas.Load(doc.Path,doc.Source,doc.Width,doc.Height,doc.Orientation,doc.Boxes,doc.Video);LibraryCanvas.Load(doc.Path,doc.Source,doc.Width,doc.Height,doc.Orientation,doc.Boxes,doc.Video);}
            finally{syncing=false;}
            VideoBar.Visibility=doc.Video?Visibility.Visible:Visibility.Collapsed;
            UpdateReadOnly();
        };
        vm.CanvasAction+=CanvasAction;vm.PageRequested+=ShowPage;vm.MaterialChanged+=ApplyMaterial;
        vm.PropertyChanged+=(s,e)=>{if(e.PropertyName is nameof(vm.Busy) or nameof(vm.VideoState) or nameof(vm.Saving))UpdateReadOnly();if(e.PropertyName==nameof(vm.AnnotationMethod)){if(vm.AnnotationMethod=="SAM 辅助"&&!Canvas.Mode.StartsWith("sam")&&Canvas.Mode!="roi")_=vm.Safe(()=>ChangeMode("sam-point"));else if(vm.AnnotationMethod!="SAM 辅助"&&(Canvas.Mode.StartsWith("sam")||Canvas.Mode=="roi"))_=vm.Safe(()=>ChangeMode("select"));}if(e.PropertyName==nameof(vm.Brand))Title=vm.Brand;if(e.PropertyName==nameof(vm.LogoPath))ApplyLogo();};
        Canvas.Changed+=()=>{if(!syncing)vm.AnnotationChanged();};
        Canvas.EditStarted+=vm.InvalidateSamRequests;
        Canvas.SelectionChanged+=()=>{if(syncing)return;syncing=true;try{ObjectList.SelectedIndex=Canvas.Selected;}finally{syncing=false;}};
        Canvas.Navigate+=step=>_=vm.Safe(()=>vm.Navigate(step));Canvas.Confirm+=()=>_=vm.Safe(vm.Confirm);
        Canvas.ViewChanged+=()=>vm.ViewStatus=Canvas.View.IsFit?"适配":"手动";
        Loaded+=async(s,e)=>{ApplyMaterial();if(!initializeBackend)return;await vm.Initialize();var args=Environment.GetCommandLineArgs();if(openCommandLineProject&&args.Length>1&&Directory.Exists(args[1]))await vm.Safe(()=>vm.OpenProject(args[1]));else if(!vm.ShowHomeAtStartup)vm.Go(StudioViewModel.PageLibrary);};
        SizeChanged+=(s,e)=>UpdateLayoutMode();Deactivated+=(s,e)=>Canvas.StopNavigation();Closing+=OnClosing;
        SystemEvents.UserPreferenceChanged+=SystemPreferenceChanged;
        Services.ThemeService.Changed+=ApplyMaterial;
        Closed+=(_,_)=>{SystemEvents.UserPreferenceChanged-=SystemPreferenceChanged;Services.ThemeService.Changed-=ApplyMaterial;};
    }
    void UpdateToolStates(string mode)
    {
        Mark("ToolDraw",mode=="draw");Mark("ToolPolygon",mode=="polygon");Mark("ToolSelect",mode=="select");
        Mark("ToolSamPositive",mode=="sam-point");Mark("ToolSamNegative",mode=="sam-negative");Mark("ToolSamBox",mode=="sam-box");
        void Mark(string name,bool selected)
        {
            if(AnnotationPage.FindName(name) is System.Windows.Controls.Button button)
            {
                button.Tag=selected?"selected":null;
                System.Windows.Automation.AutomationProperties.SetItemStatus(button,selected?"当前工具":"");
            }
        }
    }    void UpdateReadOnly(){Canvas.ReadOnly=vm.Saving||(vm.Busy&&vm.VideoState!="paused");if(vm.Busy)Canvas.StopNavigation();}
    void ShowPage(int page)
    {
        Canvas.StopNavigation();var pages=new FrameworkElement[]{HomePage,LibraryPage,AnnotationPage,TrainingPage,ModelPage,SettingsPage};
        for(int i=0;i<pages.Length;i++)pages[i].Visibility=i==page?Visibility.Visible:Visibility.Collapsed;
        ProjectToolbar.Visibility=page==StudioViewModel.PageAnnotation||page==StudioViewModel.PageHome||page==StudioViewModel.PageSettings||focus?Visibility.Collapsed:Visibility.Visible;
        ProjectToolbarRow.Height=new GridLength(page==StudioViewModel.PageAnnotation||page==StudioViewModel.PageHome||page==StudioViewModel.PageSettings||focus?0:40);
        if(page==StudioViewModel.PageAnnotation)Canvas.Refocus();UpdateLayoutMode();
    }
    void CanvasAction(string action)
    {
        switch(action)
        {
            case "replace-candidate":Canvas.SetBoxes(vm.PendingSam);break;
            case "update-sam":Canvas.UpdateSam(vm.PendingSam);break;
            case "sam-finish":_=vm.Safe(async()=>{await ConfirmCandidate();});break;
            case "sam-new":_=vm.Safe(async()=>{if(await ConfirmCandidate())Canvas.NewSam();});break;
            case "sam-clear":Canvas.ClearSam();break;
            case "fit":Canvas.Fit();break;
            case "delete":Canvas.Delete();break;
            case "undo":Canvas.Undo(-1);break;
            case "redo":Canvas.Undo(1);break;
            case "clear-ai":Canvas.SetBoxes(Canvas.Boxes.Where(b=>b.Origin!="AI"));break;
            case "apply-sam":{bool locked=Canvas.ReadOnly;Canvas.ReadOnly=false;Canvas.Add(vm.PendingSam);Canvas.ReadOnly=locked;break;}
            case "tracking-targets":{bool locked=Canvas.ReadOnly;Canvas.ReadOnly=false;Canvas.SetBoxes(vm.PendingSam);Canvas.ReadOnly=locked;vm.SyncObjects();break;} // record=true：暂停期间可撤销注入取出/改绘前的状态
            case "tracking-next-id":Canvas.NextTargetId=Math.Max(Canvas.NextTargetId,vm.TrackingNextId);break;
            case "stop-navigation":Canvas.StopNavigation();break;
            case "clear-document":vm.CurrentSourcePath=Branding.ProductName;Canvas.Clear();LibraryCanvas.Clear();VideoBar.Visibility=Visibility.Collapsed;break;
            default:_=vm.Safe(()=>ChangeMode(action));break;
        }
    }
    void ApplyMaterial()
    {
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        bool transparency=Convert.ToInt32(key?.GetValue("EnableTransparency",1))!=0;
        bool enabled=vm.Acrylic&&transparency&&!SystemParameters.HighContrast&&Environment.OSVersion.Version.Build>=22000;
        WindowBackdropType=enabled?WindowBackdropType.Mica:WindowBackdropType.None;
        SetResourceReference(BackgroundProperty,"Bg0");
    }
    void SystemPreferenceChanged(object sender,UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(()=>Services.ThemeService.Apply(vm.ThemeMode));
    void UpdateLayoutMode()
    {
        ApplyLayoutMode(ActualWidth,ActualHeight);
    }
    void ApplyLayoutMode(double width,double height)
    {
        if(HomePage is null)return;
        bool compact=width<1200;
        NavigationColumn.Width=new GridLength(compact?64:184);
        var buttons=new[]{NavHome,NavLibrary,NavAnnotation,NavTraining,NavModel,NavSettings};
        var labels=new[]{NavHomeLabel,NavLibraryLabel,NavAnnotationLabel,NavTrainingLabel,NavModelLabel,NavSettingsLabel};
        for(int i=0;i<buttons.Length;i++){buttons[i].Tag=vm.Page==i?"selected":"";labels[i].Visibility=compact?Visibility.Collapsed:Visibility.Visible;}
        foreach(var page in new Views.StudioPage[]{HomePage,LibraryPage,AnnotationPage,TrainingPage,ModelPage,SettingsPage})page.ApplyLayout(width,height);
        LogsRow.MaxHeight=Math.Max(64,height*.45);
        UpdateSidebar(width);
    }
    async Task ChangeMode(string mode)
    {
        bool samMode=mode.StartsWith("sam")||mode=="roi";
        bool currentSam=Canvas.Mode.StartsWith("sam")||Canvas.Mode=="roi";
        if(Canvas.HasDraft&&mode!=Canvas.Mode&&!(samMode&&currentSam)&&!await ResolveCandidate())return;
        Canvas.SetMode(mode);
    }
    async Task<bool> ConfirmCandidate()
    {
        if(confirmingCandidate)return false;
        confirmingCandidate=true;Canvas.IsHitTestVisible=false;
        try
        {
            if(vm.SamWorking)vm.Status="SAM 正在推理，请稍候…"; // 等待排队结果时给出反馈
            while(vm.SamWorking)await Task.Delay(30);
            if(!Canvas.HasCandidate)return !Canvas.HasDraft;
            var classIndex = vm.SelectedClass;
            var className = classIndex >= 0 && classIndex < vm.Classes.Count ? vm.Classes[classIndex] : "";
            if (vm.Objects.Count > 0 && className.Length > 0)
            {
                // 已有对象时默认用当前选中的类别；新的首个对象/空项目才询问类别。
                var id = await vm.EnsureClass(className);Canvas.Classes=vm.Classes.ToArray();Canvas.CommitCandidate(id);vm.Status=$"已用 {className} 标注（侧栏可改类别）";return true;
            }
            var name=Services.UserDialogs.AnnotationCategory(vm.Classes,className);
            if(name is null)return false;
            var createdId=await vm.EnsureClass(name);Canvas.Classes=vm.Classes.ToArray();Canvas.CommitCandidate(createdId);return true;
        }
        finally{confirmingCandidate=false;Canvas.IsHitTestVisible=true;Canvas.Refocus();}
    }
    async Task<bool> ResolveCandidate()
    {
        if(!Canvas.HasDraft&&!vm.SamWorking)return true;
        if(confirmingCandidate)return false;
        var choice=Services.UserDialogs.ResolveCandidate();
        if(choice==1)return await ConfirmCandidate();
        if(choice==2){vm.InvalidateSamRequests();Canvas.DiscardCandidate();return true;}
        return false;
    }
    static bool InTextInput(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.ComboBox or System.Windows.Controls.PasswordBox) return true;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        return false;
    }
    void WindowKeyDown(object sender,KeyEventArgs e)
    {
        if(vm.Page!=StudioViewModel.PageAnnotation||confirmingCandidate||Keyboard.Modifiers!=ModifierKeys.None)return;
        if(InTextInput(e.OriginalSource as DependencyObject))return;
        if(e.Key is Key.A or Key.D)
        {
            _=vm.Safe(()=>vm.Navigate(e.Key==Key.A?-1:1));
            e.Handled=true;
            return;
        }
        if(e.Key==Key.Escape)
        {
            if(Canvas.ReadOnly)return; // 洪泛保护：忙碌/保存中不响应
            if(Canvas.IsPolygonFinishable)return; // 多边形 ≥3 点：交给画布闭合
            e.Handled=true;
            var quick=(DateTime.Now-lastEscape).TotalMilliseconds<500;lastEscape=DateTime.Now;
            if(quick)
            {
                // 连按两次 Esc＝快速放弃：丢弃预览与排队结果，回到选择模式（不弹窗）
                vm.InvalidateSamRequests();Canvas.DiscardCandidate();Canvas.SetMode("select");
                return;
            }
            _=vm.Safe(()=>ChangeMode("select")); // 与“选择 Esc”按钮一致：三选一弹窗
        }
        string? mode=e.Key switch{Key.Q=>"sam-point",Key.E=>"sam-negative",Key.W=>"draw",Key.P=>"polygon",_=>null};
        if(mode is not null){_=vm.Safe(()=>ChangeMode(mode));e.Handled=true;}

    }
    void ApplyLogo()
    {
        try
        {
            string source=File.Exists(vm.LogoPath)?vm.LogoPath:"pack://application:,,,/logo.png"; // 未配置时使用内置产品 LOGO
            using var stream=Application.GetResourceStream(new Uri(source,UriKind.Absolute)) is { } rs?rs.Stream:File.OpenRead(source);
            Icon=System.Windows.Media.Imaging.BitmapFrame.Create(stream,System.Windows.Media.Imaging.BitmapCreateOptions.None,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }
        catch(IOException){vm.Status="图标无法读取，请重新选择";}
        catch(NotSupportedException){vm.Status="不支持的图标格式";}
    }
    void UpdateSidebar(double? availableWidth=null)
    {
        double width=availableWidth??ActualWidth;
        bool show=!focus&&(width>=1200||manualSidebar);
        if(!show&&SidebarColumn.ActualWidth>0)sidebarWidth=SidebarColumn.ActualWidth;
        SidebarColumn.Width=show?new GridLength(Math.Min(sidebarWidth,Math.Max(160,width*.35))):new GridLength(0);SidebarSplitterColumn.Width=new GridLength(show?6:0);
        Sidebar.Visibility=SidebarSplitter.Visibility=show?Visibility.Visible:Visibility.Collapsed;
    }
    internal void ToggleSidebar(object sender,RoutedEventArgs e)
    {
        if(Sidebar.Visibility==Visibility.Visible){focus=true;manualSidebar=false;}else{focus=false;manualSidebar=true;}UpdateSidebar();
    }
    internal void ToggleFocus(object sender,RoutedEventArgs e){focus=!focus;ProjectToolbar.Visibility=focus||vm.Page is StudioViewModel.PageAnnotation or StudioViewModel.PageHome or StudioViewModel.PageSettings?Visibility.Collapsed:Visibility.Visible;ProjectToolbarRow.Height=new GridLength(focus||vm.Page is StudioViewModel.PageAnnotation or StudioViewModel.PageHome or StudioViewModel.PageSettings?0:40);UpdateSidebar();Canvas.Refocus();}
    internal void ToggleLogs(object sender,RoutedEventArgs e)
    {
        bool open=LogsPanel.Visibility!=Visibility.Visible;
        LogsPanel.Visibility=LogSplitter.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        LogsRow.Height=new GridLength(open?Math.Min(180,ActualHeight*.35):0);LogSplitterRow.Height=new GridLength(open?4:0);
    }
    internal async void ToggleAnnotationSettings(object sender,RoutedEventArgs e)=>await vm.RunAction("settings");
    void ProjectMenu(object sender,RoutedEventArgs e){if(sender is System.Windows.Controls.Button button&&button.ContextMenu is { } menu){menu.DataContext=vm;menu.PlacementTarget=button;menu.IsOpen=true;}}
    internal async void FileSelection(object sender,SelectionChangedEventArgs e)
    {
        if(syncing||sender is not ListBox list||list.SelectedItem is not ImageEntry image)return;
        if(image.Name!=vm.CurrentName)await vm.Safe(()=>vm.OpenImage(image.Name));
        if(vm.CurrentName!=image.Name){syncing=true;list.SelectedItem=vm.Images.FirstOrDefault(x=>x.Name==vm.CurrentName);syncing=false;}
    }
    internal async void AnnotateDoubleClick(object sender,MouseButtonEventArgs e)=>await vm.RunAction("annotation");
    internal void ClassSelection(object sender,SelectionChangedEventArgs e){if(Canvas is not null)Canvas.ClassId=Math.Max(0,vm.SelectedClass);}
    internal void ObjectSelection(object sender,SelectionChangedEventArgs e){if(!syncing&&ObjectList.SelectedItem is ObjectEntry item)Canvas.Select(item.Index);}
    internal async void TrashImages(object sender,RoutedEventArgs e)=>await vm.Safe(()=>vm.Trash(LibraryFiles.SelectedItems.Cast<ImageEntry>().Select(i=>i.Name).ToArray()));
    internal async void TransferImages(object sender,RoutedEventArgs e)=>await vm.Safe(()=>vm.Transfer(LibraryFiles.SelectedItems.Cast<ImageEntry>().Select(i=>i.Name).ToArray(),(sender as FrameworkElement)?.Tag?.ToString()=="move"));
    internal void ExperimentSelection(object sender,SelectionChangedEventArgs e)=>vm.ShowExperiment(ExperimentList.SelectedIndex);
    internal void CompareExperiments(object sender,RoutedEventArgs e)=>vm.CompareExperiments(ExperimentList.SelectedItems.Cast<object>().Select(x=>ExperimentList.Items.IndexOf(x)).ToArray());
    internal async void RecentProject(object sender,MouseButtonEventArgs e){if((sender as ListBox)?.SelectedItem is StudioViewModel.RecentEntry entry)await vm.Safe(()=>vm.OpenProject(entry.Path));}
    void WindowDragOver(object sender,DragEventArgs e){e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;}
    async void WindowDrop(object sender,DragEventArgs e)
    {
        if(e.Data.GetData(DataFormats.FileDrop) is string[] paths)await vm.Safe(()=>vm.ImportChainedFiles(paths,false));
    }
    async void OnClosing(object? sender,CancelEventArgs e)
    {
        Canvas.StopNavigation();if(closing)return;e.Cancel=true;
        if(vm.Busy)
        {
            if(Services.UserDialogs.Confirm("任务正在运行。请求停止并等待输出保存？"))await vm.RunAction("stop");return;
        }
        if(!await vm.Save())return;closing=true;vm.Dispose();_=Dispatcher.BeginInvoke(Close);
    }
}
