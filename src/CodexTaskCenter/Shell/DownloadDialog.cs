using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;

namespace TaskCenter
{
    static class DownloadDialog
    {
        internal static SaveFileDialog Create(string name,string title)
        {
            name=String.Join("_",name.Split(Path.GetInvalidFileNameChars())).Trim(' ','.');
            if(String.IsNullOrEmpty(name))name="attachment";
            if(Regex.IsMatch(name,@"(?i)^(con|prn|aux|nul|com\d|lpt\d)(\.|$)"))name="_"+name;
            string ext=Path.GetExtension(name);
            return new SaveFileDialog{Title=title,FileName=name,DefaultExt=ext,AddExtension=true,CheckPathExists=true,
                Filter=Regex.IsMatch(ext,@"^\.[a-zA-Z0-9_-]+$")?"原始文件 (*"+ext+")|*"+ext+"|所有文件|*.*":"所有文件|*.*",
                OverwritePrompt=true,RestoreDirectory=true};
        }
        internal static string Choose(Window owner,string name,string title)
        {
            var picker=Create(name,title);
            return picker.ShowDialog(owner)==true?picker.FileName:null;
        }
    }
}
