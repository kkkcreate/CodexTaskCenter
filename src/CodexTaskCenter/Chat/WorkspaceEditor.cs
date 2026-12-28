using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace TaskCenter
{
    sealed partial class ChatView
    {
        // 查看工作区以当前工单或文件树为准，外部文件和嵌套文件都不改变编辑器打开的目录。
        string EditorFolder()
        {
            if(workspace!=null)return workspace.Removed?null:workspace.Folder;
            var folder=selectedTab==null?dir:selectedTab.TreeRoot??dir;
            return String.IsNullOrWhiteSpace(folder) || String.Equals(folder,Path.Combine(Store.SettingsDir,"Chats"),StringComparison.OrdinalIgnoreCase)?null:folder;
        }
        static FileApp preferredWorkspaceEditor;
        static FileApp WorkspaceEditor
        {
            get{return preferredWorkspaceEditor??fileApps.Value.FirstOrDefault(a=>a.Name!="Terminal" && a.Name!="Git Bash");}
        }
        void LaunchTreeEditor(bool choose)
        {
            var folder=EditorFolder();
            if(folder==null)return;
            var app=WorkspaceEditor;
            if(choose || app==null)
                ShowEditors(Btn("TreeEditorMenu"),folder,()=>!closed && EditorFolder()==folder,ex=>ChatError(ex));
            else
            {
                try{using(var child=Process.Start(EditorStart(app.Exe,folder))){}}
                catch(Exception ex){ChatError(ex,"无法打开工作区，请从箭头菜单选择编辑器");}
            }
        }
        internal static ProcessStartInfo EditorStart(string exe,string folder)
        {
            if(String.IsNullOrEmpty(exe) || !Path.IsPathRooted(exe) || !File.Exists(exe) ||
                !String.Equals(Path.GetExtension(exe),".exe",StringComparison.OrdinalIgnoreCase))
                throw new IOException("找不到编辑器，请重新选择。");
            if(String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder) || !Directory.Exists(folder))
                throw new IOException("工作区目录不存在，请核对工作区。");
            var path=Path.GetFullPath(folder);
            if(path.Length>Path.GetPathRoot(path).Length)path=path.TrimEnd('\\');
            var argument="\""+path+(path.EndsWith("\\")?"\\":"")+"\"";
            return new ProcessStartInfo(exe,argument){UseShellExecute=false,WorkingDirectory=path};
        }
        static void EditorItems(ItemsControl menu,FrameworkElement owner,string folder,Func<bool> valid,Action<Exception> error)
        {
            Action<string> open=exe=>{
                try
                {
                    if(exe==null)
                    {
                        var picker=new Microsoft.Win32.OpenFileDialog{Title="选择用于打开工作区的编辑器",Filter="编辑器程序 (*.exe)|*.exe",CheckFileExists=true};
                        if(picker.ShowDialog(Window.GetWindow(owner))!=true)return;
                        exe=picker.FileName;
                    }
                    if(!valid())throw new IOException("当前工作区已变化，请重新选择。");
                    using(var child=Process.Start(EditorStart(exe,folder))){}
                    preferredWorkspaceEditor=fileApps.Value.FirstOrDefault(a=>a.Exe==exe)??new FileApp{Exe=exe,Name=Path.GetFileNameWithoutExtension(exe)};
                }
                catch(Exception ex){error(ex);}
            };
            foreach(var app in fileApps.Value.Where(a=>a.Name!="Terminal" && a.Name!="Git Bash"))
            {
                var row=new StackPanel{Orientation=Orientation.Horizontal};
                row.Children.Add(app.Icon());
                row.Children.Add(new TextBlock{Text=app.Name,Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center});
                var item=new MenuItem{Header=row,ToolTip=folder};
                System.Windows.Automation.AutomationProperties.SetName(item,"使用 "+app.Name+" 打开工作区");
                item.Click+=(s,e)=>open(app.Exe);
                menu.Items.Add(item);
            }
            if(menu.Items.Count>0)menu.Items.Add(new Separator());
            var other=new MenuItem{Header="选择其他编辑器…",ToolTip=folder};
            other.Click+=(s,e)=>open(null);
            menu.Items.Add(other);
        }
        internal static void ShowEditors(Button target,string folder,Func<bool> valid,Action<Exception> error)
        {
            var menu=new ContextMenu{PlacementTarget=target,Placement=PlacementMode.Bottom,MinWidth=180,FontSize=12};
            var style=target.TryFindResource("Flyout") as Style;
            if(style!=null)menu.Style=style;
            EditorItems(menu,target,folder,valid,error);
            DropMenu.Toggle(menu);
        }
    }
}
