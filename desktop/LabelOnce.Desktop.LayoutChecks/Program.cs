
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LabelOnce.Desktop;
using LabelOnce.Desktop.Controls;
using LabelOnce.Desktop.Services;
using LabelOnce.Desktop.ViewModels;
using LabelOnce.Desktop.Views;
using Button=System.Windows.Controls.Button;

internal static class Program
{
    static readonly List<object> results=[];
    static int checks;
    static readonly List<string> bindingErrors=[];
    sealed class BindingListener:TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message){if(message is not null)bindingErrors.Add(message);}
    }
    [STAThread] static int Main(string[] args)
    {
        try
        {
            var output=Path.GetFullPath(args.Length>0?args[0]:".build/ui-layout");Directory.CreateDirectory(output);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme=Wpf.Ui.Appearance.ApplicationTheme.Dark });
            app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("pack://application:,,,/LabelOnce;component/Styles.xaml") });
            PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingListener());
            PresentationTraceSources.DataBindingSource.Switch.Level=SourceLevels.Error;
            foreach(var theme in new[]{"light","dark"})
            {
                ThemeService.Apply(theme);
                Check(Contrast(ThemeService.Brush("TextPrimary"),ThemeService.Brush("Bg2"))>=4.5,$"{theme} primary text contrast");
                Check(Contrast(ThemeService.Brush("TextSecondary"),ThemeService.Brush("Bg2"))>=4.5,$"{theme} secondary text contrast");
                Check(Contrast(ThemeService.Brush("OnAccent"),ThemeService.Brush("Accent"))>=4.5,$"{theme} primary action contrast");
                var canvasBrush=(SolidColorBrush)ThemeService.Brush("CanvasBg");
                Check(theme=="light"?canvasBrush.Color.R>=200&&canvasBrush.Color.G>=200&&canvasBrush.Color.B>=200:canvasBrush.Color.R<=50&&canvasBrush.Color.G<=50&&canvasBrush.Color.B<=50,$"{theme} canvas background matches theme without stray dark blocks");
                Check(Contrast(ThemeService.Brush("TextSecondary"),ThemeService.Brush("CanvasBg"))>=4.5,$"{theme} canvas hint contrast");
                var hero=ThemeService.Brush("HeroGradient") as LinearGradientBrush;
                Check(hero is not null&&hero.GradientStops.Count>=3,$"{theme} hero uses multi-stop gradient");
                Check(hero!.GradientStops.All(stop=>Contrast(ThemeService.Brush("HeroText"),new SolidColorBrush(stop.Color))>=4.5),$"{theme} hero text contrast across gradient");
                var check=new CheckBox { Content="测试",IsChecked=true,Style=(Style)app.FindResource("CheckBoxStyle") };
                var checkRoot=new Border { Background=ThemeService.Brush("Bg2"),Child=check };
                checkRoot.Measure(new Size(300,120));checkRoot.Arrange(new Rect(0,0,300,120));checkRoot.UpdateLayout();
                var checkBoxBorder=(Border)check.Template.FindName("Box",check);var checkMark=(System.Windows.Shapes.Path)check.Template.FindName("CheckMark",check);
                Check(checkBoxBorder.Background is SolidColorBrush checkedFill&&checkedFill.Color==((SolidColorBrush)ThemeService.Brush("Accent")).Color,$"{theme} checked checkbox uses accent fill");
                Check(checkMark.Visibility==Visibility.Visible,$"{theme} checked checkbox shows checkmark");
                check.IsChecked=false;checkRoot.UpdateLayout();
                Check(checkMark.Visibility==Visibility.Collapsed&&checkBoxBorder.BorderBrush is SolidColorBrush uncheckedEdge&&uncheckedEdge.Color==((SolidColorBrush)ThemeService.Brush("ControlBorder")).Color,$"{theme} unchecked checkbox keeps a visible border");
                checkRoot.Child=null;
                foreach(var style in new[]{"Primary","Quiet","DangerButton","IconButton","Navigation"})
                {
                    var button=new Button { Content="测试按钮",Style=(Style)app.FindResource(style) };
                    button.Measure(new Size(400,100));
                    Check(button.Margin==new Thickness(0),style+" has no baked-in margin");
                    Check(button.DesiredSize.Height>=32,style+" minimum height");
                    if(style!="IconButton")Check(button.DesiredSize.Width<160,style+" follows content");
                }
                var normal=new Button { Content="确认" };normal.Measure(new Size(400,100));
                Check(normal.Margin==new Thickness(0),"ordinary button margin");Check(normal.DesiredSize.Width<120,"ordinary button width");
                var row=new ActionPanel();row.Children.Add(new Button{Content="第一项"});row.Children.Add(new Button{Content="第二项"});
                row.Measure(new Size(300,100));row.Arrange(new Rect(0,0,300,row.DesiredSize.Height));
                var first=(FrameworkElement)row.Children[0];var second=(FrameworkElement)row.Children[1];
                Check(Math.Abs(second.TranslatePoint(new Point(),row).X-first.ActualWidth-8)<.1,"action spacing is 8 DIP");
                row.Measure(new Size(90,200));row.Arrange(new Rect(0,0,90,row.DesiredSize.Height));
                Check(second.TranslatePoint(new Point(),row).Y>=first.ActualHeight+8,"wrapped actions keep row spacing");
                var dialog=DialogShell.Confirmation(new("强制结束任务？","将终止当前任务及其子进程。尚未保存的任务输出可能丢失。","强制结束",Dangerous:true));
                Check(dialog.MinHeight==0&&dialog.MinWidth==0,"short dialogs clear inherited minimums");
                var action=(Button)dialog.Actions.Children[0];var cancel=(Button)dialog.Actions.Children[1];
                Check((string)action.Content=="强制结束"&&!action.IsDefault&&cancel.IsDefault&&cancel.IsCancel,"dangerous confirmation is explicit and safe by default");
                dialog.Content=null;
                var dialogRoot=new Border { Background=ThemeService.Brush("Bg2"),Child=dialog.Layout }; // detach the actual shell content; no Show/ShowDialog/SendInput
                Render(dialogRoot,440,0,1,Path.Combine(output,$"{theme}-confirmation.png"));
                Check(dialogRoot.ActualHeight<280,"short confirmation fits content");
                var vm=new StudioViewModel();
                vm.Status="就绪 · 打开或新建项目";vm.RecentProjects.Add(new("产品图像标注",@"D:\Projects\产品图像标注"));
                vm.RecentProjects.Add(new("视频样本复核",@"D:\Projects\视频样本复核"));
                var pages=new StudioPage[]{new HomePage(),new LibraryPage(),new AnnotationPage(),new TrainingPage(),new ModelPage(),new SettingsPage()};
                Check(pages[0].FindName("HeroTitle") is TextBlock { FontSize:>=32 },"home hero title is prominent");
                Check(vm.ConfirmLabel=="完成（F）","confirm action always reads complete F");
                var annotationConfirm=(Button)((AnnotationPage)pages[2]).FindName("ConfirmButton");
                Check(annotationConfirm is not null,"annotation confirm button is addressable");
                foreach(var page in pages)
                {
                    page.DataContext=vm;
                    foreach(var (width,height) in new[]{(1240d,760d),(1080d,620d),(524d,272d)})
                    {
                        page.ApplyLayout(width+64,height+68);
                        var root=new Border { Background=ThemeService.Brush("Bg0"),Child=page };
                        root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
                        Check(root.DesiredSize.Width<=width+.5,$"{page.GetType().Name} fits {width}");
                        var bad=Descendants(root).OfType<Button>().Where(b=>b.Visibility==Visibility.Visible&&b.ActualHeight>0&&b.ActualHeight<28).ToArray();
                        Check(bad.Length==0,$"{page.GetType().Name} button heights");
                        if(width==1240)
                        {
                            if(page is AnnotationPage annotationPage && annotationPage.FindName("ToolSelect") is Button selectButton)selectButton.Tag="selected";
                            Render(root,width,height,1,Path.Combine(output,$"{theme}-{page.GetType().Name}.png"));
                            foreach(var scale in new[]{1.25,1.5,2d})Render(root,width,height,scale,Path.Combine(output,$"{theme}-{page.GetType().Name}-{(int)(scale*100)}.png"));
                        }
                        else if(width==524)Render(root,width,height,1,Path.Combine(output,$"{theme}-{page.GetType().Name}-compact.png"));
                        root.Child=null;
                    }
                }
                Render(pages[0],1240,760,1.25,Path.Combine(output,$"{theme}-HomePage-125.png"));
                Render(pages[0],1240,760,1.5,Path.Combine(output,$"{theme}-HomePage-150.png"));
                Render(pages[0],1240,760,2,Path.Combine(output,$"{theme}-HomePage-200.png"));
                // Training switches from the centered config state to the results state only when a run starts.
                var training=(TrainingPage)pages[3];
                Check(training.FindName("ConfigView") is ScrollViewer { Visibility:Visibility.Visible }&&training.FindName("ResultsView") is ScrollViewer { Visibility:Visibility.Collapsed },"training starts in config state without results");
                var trainVm=new StudioViewModel();training.DataContext=trainVm;
                trainVm.TrainingRunning=true;
                Check(training.FindName("ConfigView") is ScrollViewer { Visibility:Visibility.Collapsed }&&training.FindName("ResultsView") is ScrollViewer { Visibility:Visibility.Visible },"training switches to results when a run starts");
                training.ApplyLayout(1304,828);
                var trainingRoot=new Border { Background=ThemeService.Brush("Bg0"),Child=training };
                trainingRoot.Measure(new Size(1240,760));trainingRoot.Arrange(new Rect(0,0,1240,760));trainingRoot.UpdateLayout();
                Render(trainingRoot,1240,760,1,Path.Combine(output,$"{theme}-TrainingPage-results.png"));
                trainingRoot.Child=null;trainVm.Dispose();
                // Check actual window construction and x:Name compatibility without showing it.
                var window=new MainWindow(false,false);app.MainWindow=window;
                Check(window.FindName("Canvas") is AnnotationCanvas,"canvas coordinator survives view extraction");
                Check(window.FindName("AiAdvancedSettings") is Expander { IsExpanded:false },"advanced settings still collapsed");
                Check(window.FindName("ToolDraw") is Button&&window.FindName("ToolSelect") is Button,"coordinator retains annotation tool names");
                var coordinator=(StudioViewModel)window.DataContext;
                var pageNames=new[]{"HomePage","LibraryPage","AnnotationPage","TrainingPage","ModelPage","SettingsPage"};
                var navNames=new[]{"NavHome","NavLibrary","NavAnnotation","NavTraining","NavModel","NavSettings"};
                for(var index=0;index<pageNames.Length;index++)
                {
                    coordinator.Go(index);
                    Check(window.FindName(pageNames[index]) is FrameworkElement { Visibility:Visibility.Visible },$"page route {pageNames[index]} remains reachable");
                    Check(window.FindName(navNames[index]) is Button { Tag:"selected" },$"navigation selection follows {pageNames[index]}");
                }
                coordinator.Go(StudioViewModel.PageAnnotation);
                ((AnnotationCanvas)window.FindName("Canvas")!).SetMode("draw");
                Check(window.FindName("ToolDraw") is Button { Tag:"selected" },"active annotation mode is visibly selected");
                var applyLayout=typeof(MainWindow).GetMethod("ApplyLayoutMode",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                    ??throw new MissingMethodException(nameof(MainWindow),"ApplyLayoutMode");
                for(var index=0;index<pageNames.Length;index++)coordinator.Go(index);
                coordinator.Go(StudioViewModel.PageHome);
                foreach(var (width,height) in new[]{(1440d,900d),(1280d,720d),(620d,340d)})
                {
                    applyLayout.Invoke(window,[width,height]);
                    Check(window.FindName("NavigationColumn") is ColumnDefinition navigation&&navigation.Width.Value==(width<1200?64:184),$"navigation adapts at {width}×{height}");
                    Check(window.FindName("SidebarColumn") is ColumnDefinition sidebar&&sidebar.Width.Value==0,$"sidebar stays hidden outside annotation at {width}×{height}");
                    Check((window.FindName("NavHomeLabel") is TextBlock label&&label.Visibility==Visibility.Visible)==(width>=1200),$"navigation labels adapt at {width}×{height}");
                    if(window.Content is FrameworkElement shell)Render(shell,width,height,1,Path.Combine(output,$"{theme}-MainWindow-{(int)width}x{(int)height}.png"));
                }
                // Annotation uses a slim icon rail while keeping the sidebar adaptive and toggleable.
                coordinator.Go(StudioViewModel.PageAnnotation);
                foreach(var (width,height) in new[]{(1440d,900d),(1280d,720d),(620d,340d)})
                {
                    applyLayout.Invoke(window,[width,height]);
                    Check(window.FindName("NavigationColumn") is ColumnDefinition navigation&&navigation.Width.Value==60,$"annotation rail width at {width}×{height}");
                    Check(window.FindName("SidebarColumn") is ColumnDefinition sidebar&&sidebar.Width.Value==(width<1200?0:280),$"annotation sidebar adapts at {width}×{height}");
                    Check(window.FindName("NavAnnotationLabel") is TextBlock railLabel&&railLabel.Visibility==Visibility.Collapsed,$"annotation rail hides labels at {width}×{height}");
                    if(width==1280&&window.Content is FrameworkElement shell)Render(shell,width,height,1,Path.Combine(output,$"{theme}-MainWindow-annotation.png"));
                }
                var toggleSidebar=typeof(MainWindow).GetMethod("ToggleSidebar",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                    ??throw new MissingMethodException(nameof(MainWindow),"ToggleSidebar");
                applyLayout.Invoke(window,[1280d,720d]);
                toggleSidebar.Invoke(window,[null,new RoutedEventArgs()]);
                Check(window.FindName("SidebarColumn") is ColumnDefinition collapsed&&collapsed.Width.Value==0,"sidebar toggle collapses on annotation");
                toggleSidebar.Invoke(window,[null,new RoutedEventArgs()]);
                Check(window.FindName("SidebarColumn") is ColumnDefinition restored&&restored.Width.Value==280,"sidebar toggle restores on annotation");
                coordinator.Go(StudioViewModel.PageHome);
                // Bottom status island: hidden when idle, visible for busy progress and persistent errors.
                coordinator.Status="就绪 · 打开或新建项目";
                Check(window.FindName("StatusIsland") is Border { Visibility:Visibility.Collapsed },"idle status island is hidden");
                coordinator.Status="正在导入图片…";coordinator.Busy=true;coordinator.Progress=.42;
                Check(window.FindName("StatusIsland") is Border { Visibility:Visibility.Visible }&&window.FindName("IslandProgress") is ProgressBar { Visibility:Visibility.Visible },"busy status island shows progress");
                coordinator.Busy=false;coordinator.Status="保存失败，编辑已保留";
                Check(window.FindName("StatusIsland") is Border { Visibility:Visibility.Visible }&&window.FindName("IslandStop") is Button { Visibility:Visibility.Collapsed },"error status island stays visible without busy controls");
                coordinator.Status="设置已保存";
                Check(window.FindName("StatusIsland") is Border { Visibility:Visibility.Visible }&&window.FindName("IslandLogs") is Button { Visibility:Visibility.Collapsed },"transient status island is visible");
                coordinator.Status="就绪 · 打开或新建项目";
                Check(window.FindName("StatusIsland") is Border { Visibility:Visibility.Collapsed },"status island hides again when idle");
                Check(!window.IsVisible,"no visible window or backend used");
                var windowVm=(StudioViewModel)window.DataContext;windowVm.Dispose();vm.Dispose();
                results.Add(new { theme,checks });
            }
            Check(bindingErrors.Count==0,string.Join(Environment.NewLine,bindingErrors));
            File.WriteAllText(Path.Combine(output,"results.json"),JsonSerializer.Serialize(new { checks,results,bindingErrors },new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine($"PASS: {checks} layout assertions; snapshots: {output}");return 0;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
    static void Check(bool condition,string description){checks++;if(!condition)throw new InvalidOperationException(description);}
    static double Contrast(Brush foreground,Brush background)
    {
        static double Luminance(Brush brush)
        {
            if(brush is not SolidColorBrush solid)throw new InvalidOperationException("Expected solid theme brush");
            static double Channel(byte value){double c=value/255d;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}
            return .2126*Channel(solid.Color.R)+.7152*Channel(solid.Color.G)+.0722*Channel(solid.Color.B);
        }
        var a=Luminance(foreground);var b=Luminance(background);return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
    }
    static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var child=VisualTreeHelper.GetChild(node,i);yield return child;foreach(var nested in Descendants(child))yield return nested;}
    }
    static void Render(FrameworkElement element,double width,double height,double scale,string file)
    {
        element.Measure(new Size(width,height>0?height:double.PositiveInfinity));
        if(height<=0)height=element.DesiredSize.Height;
        element.Arrange(new Rect(0,0,width,height));element.UpdateLayout();
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        bitmap.Render(element);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(file);encoder.Save(stream);
    }
}
