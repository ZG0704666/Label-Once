using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace LabelOnce.Desktop.Services;

public static class UserDialogs
{
    static TextBlock Text(string text) => new() { Text=text, TextWrapping=TextWrapping.Wrap };
    static TextBlock Error()
    {
        var text=Text(""); text.Margin=new Thickness(0,8,0,0); text.SetResourceReference(TextBlock.ForegroundProperty,"Danger"); return text;
    }
    static void Label(Panel panel,string text) => panel.Children.Add(new TextBlock { Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,4) });

    public static string? AnnotationCategory(IEnumerable<string> names,string selected)
    {
        var dialog=new DialogShell("确认类别",440);
        var panel=new StackPanel();panel.Children.Add(Text("选择已有类别，或输入新类别"));
        var input=new ComboBox { IsEditable=true,IsTextSearchEnabled=true,ItemsSource=names.ToArray(),Text=selected,Margin=new Thickness(0,12,0,0) };
        var error=Error();panel.Children.Add(input);panel.Children.Add(error);dialog.Body.Content=panel;
        dialog.AddAction("确认类别",()=>{
            if(string.IsNullOrWhiteSpace(input.Text)||input.Text.Contains('\n')||input.Text.Contains('\r')){error.Text="请输入有效类别名称";return;}
            dialog.DialogResult=true;
        },primary:true,defaultAction:true);
        dialog.AddAction("取消",()=>dialog.DialogResult=false,cancel:true);
        dialog.Loaded+=(_,_)=>input.Focus();
        return dialog.ShowDialog()==true?input.Text.Trim():null;
    }
    public static int ResolveCandidate()
    {
        var dialog=new DialogShell("尚未确认的标注",560);
        dialog.Body.Content=Text("当前有未确认的轮廓或矩形。请选择如何处理。");
        int result=0;
        dialog.AddAction("确认类别并继续",()=>{result=1;dialog.DialogResult=true;},primary:true);
        dialog.AddAction("放弃预览",()=>{result=2;dialog.DialogResult=true;});
        dialog.AddAction("留在当前图片",()=>dialog.DialogResult=false,cancel:true,defaultAction:true);
        dialog.ShowDialog();return result;
    }
    public static string? AnnotationMethod(string selected)
    {
        var dialog=new DialogShell("选择标注方式",520);
        var panel=new StackPanel();panel.Children.Add(Text("为这个批次选择起步方式，之后可随时切换。"));
        string? result=null;
        foreach(var item in new[]{("手工标注","直接绘制框或多边形"),("SAM 辅助","人工点选或框选，Q/E 连续修正轮廓")})
        {
            var content=new StackPanel();content.Children.Add(new TextBlock{Text=item.Item1,FontWeight=FontWeights.SemiBold});
            content.Children.Add(new TextBlock{Text=item.Item2,TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,4,0,0)});
            var button=new Button{Content=content,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(16,12,16,12),Margin=new Thickness(0,12,0,0)};
            button.SetResourceReference(Control.StyleProperty,item.Item1==selected?"Primary":"HomeAction");
            button.Click+=(_,_)=>{result=item.Item1;dialog.DialogResult=true;};panel.Children.Add(button);
        }
        dialog.Body.Content=panel;dialog.AddAction("稍后选择",()=>dialog.DialogResult=false,cancel:true);
        return dialog.ShowDialog()==true?result:null;
    }
    public static string? Folder(string title)
    {
        var dialog=new OpenFolderDialog{Title=title};return dialog.ShowDialog()==true?dialog.FolderName:null;
    }
    public static string[] Files(string title,string filter="所有文件|*.*",bool multiple=false)
    {
        var dialog=new OpenFileDialog{Title=title,Filter=filter,Multiselect=multiple};return dialog.ShowDialog()==true?dialog.FileNames:[];
    }
    public static Dictionary<string,string>? Form(string title,Dictionary<string,string> values,bool multiline=false,string? explanation=null)
    {
        var dialog=new DialogShell(title,620);var panel=new StackPanel();dialog.Body.Content=panel;
        if(explanation is not null)panel.Children.Add(Text(explanation));
        var editors=new Dictionary<string,TextBox>();
        foreach(var pair in values)
        {
            Label(panel,pair.Key);
            var box=new TextBox{Text=pair.Value,AcceptsReturn=multiline,MinHeight=multiline?200:32,VerticalScrollBarVisibility=multiline?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled,TextWrapping=multiline?TextWrapping.Wrap:TextWrapping.NoWrap};
            panel.Children.Add(box);editors[pair.Key]=box;
        }
        dialog.AddAction("保存",()=>dialog.DialogResult=true,primary:true,defaultAction:!multiline);
        dialog.AddAction("取消",()=>dialog.DialogResult=false,cancel:true);
        return dialog.ShowDialog()==true?editors.ToDictionary(x=>x.Key,x=>x.Value.Text):null;
    }
    public static bool Confirm(string text) => Confirm(new ConfirmationOptions("确认操作",text));
    public static bool Confirm(ConfirmationOptions options) => DialogShell.Confirmation(options).ShowDialog()==true;
    public static void Notice(string text,string title="提示")
    {
        var dialog=new DialogShell(title,520);dialog.Body.Content=Text(text);
        dialog.AddAction("关闭",()=>dialog.DialogResult=true,primary:true,cancel:true,defaultAction:true);dialog.ShowDialog();
    }
    public static bool? AiInstallIncludesWeights()
    {
        var dialog=new DialogShell("安装 AI 组件",460);var panel=new StackPanel();
        var weights=new CheckBox{Content="同时下载 SAM / YOLO 模型权重",IsChecked=true};panel.Children.Add(weights);
        var hint=Text("取消勾选可稍后选择本地权重。");hint.Margin=new Thickness(0,8,0,0);hint.SetResourceReference(TextBlock.ForegroundProperty,"TextSecondary");panel.Children.Add(hint);
        dialog.Body.Content=panel;dialog.AddAction("开始安装",()=>dialog.DialogResult=true,primary:true,defaultAction:true);dialog.AddAction("取消",()=>dialog.DialogResult=false,cancel:true);
        return dialog.ShowDialog()==true?weights.IsChecked==true:null;
    }
    public static Dictionary<string,string>? Gate()
    {
        var dialog=new DialogShell("运行门禁检查",680);var panel=new StackPanel();dialog.Body.Content=panel;
        panel.Children.Add(Text("候选权重与冻结基准集为必填；基线与量化留空则跳过对应校验。"));
        var editors=new Dictionary<string,TextBox>();
        foreach(var item in new[]{("候选模型权重","文件","模型|*.pt;*.onnx;*.engine;*.torchscript"),("冻结基准集 golden 目录","目录",""),("基线模型权重（留空跳过）","文件","模型|*.pt;*.onnx;*.engine"),("量化模型权重（留空跳过）","文件","量化模型|*.onnx;*.engine")})
        {
            string key=item.Item1,mode=item.Item2,filter=item.Item3;Label(panel,key);
            var box=new TextBox();var pick=new Button{Content="浏览",Margin=new Thickness(8,0,0,0)};
            var row=new DockPanel();DockPanel.SetDock(pick,Dock.Right);row.Children.Add(pick);row.Children.Add(box);
            pick.Click+=(_,_)=>{var chosen=mode=="目录"?new[]{Folder("选择目录")??""}:Files("选择文件",filter);if(chosen.Length>0)box.Text=chosen[0];};
            panel.Children.Add(row);editors[key]=box;
        }
        foreach(var pair in new[]{("mAP50 下限","0.50"),("逐类 AP50 最大跌幅","0.03"),("量化最大掉点","0.02")})
        {
            Label(panel,pair.Item1);var box=new TextBox{Text=pair.Item2};panel.Children.Add(box);editors[pair.Item1]=box;
        }
        var error=Error();panel.Children.Add(error);
        dialog.AddAction("开始检查",()=>{
            if(editors["候选模型权重"].Text.Trim().Length==0||editors["冻结基准集 golden 目录"].Text.Trim().Length==0){error.Text="候选模型权重与冻结基准集为必填";return;}
            if(!double.TryParse(editors["mAP50 下限"].Text,out _)||!double.TryParse(editors["逐类 AP50 最大跌幅"].Text,out _)||!double.TryParse(editors["量化最大掉点"].Text,out _)){error.Text="三个阈值必须是数字";return;}
            dialog.DialogResult=true;
        },primary:true,defaultAction:true);
        dialog.AddAction("取消",()=>dialog.DialogResult=false,cancel:true);
        return dialog.ShowDialog()==true?editors.ToDictionary(x=>x.Key,x=>x.Value.Text):null;
    }
    public static Dictionary<string,object>? Parameters(string title,Dictionary<string,object> values)
    {
        var result=Form(title,values.ToDictionary(p=>p.Key,p=>JsonSerializer.Serialize(p.Value)),explanation:"数值直接填写；开关使用 true / false；字符串保留双引号。");
        return result?.ToDictionary(p=>p.Key,p=>(object)JsonSerializer.Deserialize<JsonElement>(p.Value));
    }
}
