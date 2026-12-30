using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace TaskCenter
{
    // 每个标签独占一套伪控制台、输入输出管道和进程作业。终端输入直接送入控制台。
    sealed class LocalPty : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Size
        {
            public short X,Y;
            public Size(int cols,int rows){X=(short)Math.Max(2,Math.Min(1000,cols));Y=(short)Math.Max(1,Math.Min(500,rows));}
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Startup
        {
            public int Length;
            public IntPtr Reserved,Desktop,Title;
            public int X,Y,Width,Height,Columns,Rows,Fill,Flags;
            public short Show,ReservedSize;
            public IntPtr ReservedPtr,StdIn,StdOut,StdErr,Attributes;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo {public IntPtr Process,Thread;public int ProcessId,ThreadId;}
        // 本项目仅构建 x64。只需设置扩展限制结构中的 LimitFlags。
        [StructLayout(LayoutKind.Explicit,Size=144)]
        struct JobLimits {[FieldOffset(16)] public uint Flags;}

        const string Kernel="kernel32.dll";
        [DllImport(Kernel,SetLastError=true)] static extern bool CreatePipe(out SafeFileHandle read,out SafeFileHandle write,IntPtr security,int length);
        [DllImport(Kernel)] static extern int CreatePseudoConsole(Size size,SafeFileHandle input,SafeFileHandle output,int flags,out IntPtr handle);
        [DllImport(Kernel)] static extern int ResizePseudoConsole(IntPtr handle,Size size);
        [DllImport(Kernel)] static extern void ClosePseudoConsole(IntPtr handle);
        [DllImport(Kernel,SetLastError=true)] static extern bool InitializeProcThreadAttributeList(IntPtr list,int count,int flags,ref IntPtr size);
        [DllImport(Kernel,SetLastError=true)] static extern bool UpdateProcThreadAttribute(IntPtr list,uint flags,IntPtr key,IntPtr value,IntPtr size,IntPtr old,IntPtr ret);
        [DllImport(Kernel)] static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport(Kernel,SetLastError=true,CharSet=CharSet.Unicode)] static extern bool CreateProcessW(string app,StringBuilder args,IntPtr processSecurity,IntPtr threadSecurity,bool inherit,int flags,IntPtr environment,string folder,ref Startup info,out ProcessInfo result);
        [DllImport(Kernel,SetLastError=true)] static extern IntPtr CreateJobObjectW(IntPtr security,IntPtr name);
        [DllImport(Kernel,SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job,int type,ref JobLimits data,int size);
        [DllImport(Kernel,SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        [DllImport(Kernel,SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
        [DllImport(Kernel)] static extern bool TerminateProcess(IntPtr process,uint exitCode);
        [DllImport(Kernel)] static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
        [DllImport(Kernel)] static extern bool CloseHandle(IntPtr handle);

        readonly BlockingCollection<Action> writes=new BlockingCollection<Action>();
        readonly Action<string> output;
        readonly Action exited;
        readonly TaskCompletionSource<bool> finished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        IntPtr console,job,process;
        int stopped;
        FileStream input,reader;
        public int ProcessId {get;private set;}
        internal Task Completion {get{return finished.Task;}}
        static void Require(bool ok){if(!ok)throw new Win32Exception(Marshal.GetLastWin32Error());}

        public LocalPty(string directory,int columns,int rows,Action<string> receive,Action exit)
        {
            if(!Directory.Exists(directory))throw new DirectoryNotFoundException("当前工作目录不可用，请重新选择项目或工作区。");
            output=receive;exited=exit;
            SafeFileHandle readIn=null,writeIn=null,readOut=null,writeOut=null;
            try
            {
                Require(CreatePipe(out readIn,out writeIn,IntPtr.Zero,0));
                Require(CreatePipe(out readOut,out writeOut,IntPtr.Zero,0));
                Marshal.ThrowExceptionForHR(CreatePseudoConsole(new Size(columns,rows),readIn,writeOut,0,out console));
                input=new FileStream(writeIn,FileAccess.Write,4096,false);writeIn=null;
                reader=new FileStream(readOut,FileAccess.Read,16384,false);readOut=null;
                // 持续排空输出，关闭伪控制台时也保持读取，防止控制台等待管道而阻塞。
                Task.Factory.StartNew(ReadLoop,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                StartProcess(directory);
                Task.Factory.StartNew(WriteLoop,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                Task.Factory.StartNew(WaitForExit,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            }
            catch
            {
                if(job!=IntPtr.Zero)CloseHandle(job);
                if(process!=IntPtr.Zero)CloseHandle(process);
                if(input!=null)input.Dispose();
                if(console!=IntPtr.Zero)ClosePseudoConsole(console);
                throw;
            }
            finally
            {
                if(readIn!=null)readIn.Dispose();if(writeIn!=null)writeIn.Dispose();
                if(readOut!=null)readOut.Dispose();if(writeOut!=null)writeOut.Dispose();
            }
        }
        static string ShellPath()
        {
            string shell=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"PowerShell\7\pwsh.exe");
            if(File.Exists(shell))return shell;
            string store=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Microsoft\WindowsApps\Microsoft.PowerShell_8wekyb3d8bbwe\pwsh.exe");
            if(File.Exists(store))return store;
            return Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
        }
        // 只设置当前进程的交互环境。沿用用户的启动配置和提示符，不修改配置文件。
        const string ShellSetup=
            "$versionLabel='PowerShell '+$PSVersionTable.PSVersion;Write-Host $versionLabel;"+
            "[Console]::Write(([char]27).ToString()+']633;P;ShellVersion='+$versionLabel+[char]7);"+
            // 由 PowerShell 根据实际控制台宽度排版，沿用用户设置的进度宽度上限。
            "if($PSVersionTable.PSVersion -ge [version]'7.2'){$PSStyle.Progress.View='Minimal';$PSStyle.Progress.Style=$PSStyle.Foreground.BrightYellow;"+
            "if($PSStyle.Progress.PSObject.Properties['UseOSCIndicator']){$PSStyle.Progress.UseOSCIndicator=$true}};"+
            "if(Get-Module -ListAvailable PSReadLine){try{Import-Module PSReadLine -ErrorAction Stop;"+
            "Set-PSReadLineOption -Colors @{Command='Yellow';Parameter='DarkBlue';String='DarkCyan';Variable='DarkGreen';Operator='DarkGray';Default='Black'} -ErrorAction Stop}catch{}};"+
            "$global:TaskCenterPrompt=$function:prompt;function global:prompt{"+
            "[Console]::Write(([char]27).ToString()+']9;9;'+$pwd.Path+[char]7);$text=& $global:TaskCenterPrompt;"+
            // 默认提示符按路径分段明确换行。否则拉宽终端时自动折行被合并，行编辑器仍在原列输入。
            "if($text -is [string] -and $text -eq ('PS '+$pwd.Path+'> ')){"+
            "$limit=[Math]::Max(15,[Console]::WindowWidth-3);$row='';$prefix='';"+
            "foreach($part in ($text -split '(?<=\\\\)')){"+
            "if($row -and $host.UI.RawUI.LengthInBufferCells($row+$part) -gt $limit){$prefix+=$row+[Environment]::NewLine;$row=''};"+
            "$row+=$part};$text=$prefix+$row};$text}";
        // PowerShell 启动时已检测终端能力，必须在创建子进程前指定，不改宿主环境。
        static string TerminalEnvironment()
        {
            var vars=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(System.Collections.DictionaryEntry pair in Environment.GetEnvironmentVariables())
                vars[(string)pair.Key]=(string)pair.Value;
            // 非交互启动器会给子进程附带禁色标志。仅还原当前伪终端，不覆盖用户或系统明确配置的偏好。
            foreach(string key in new[]{"NO_COLOR","NODE_DISABLE_COLORS","FORCE_COLOR"})
            {
                if(!vars.ContainsKey(key) || key=="FORCE_COLOR" && vars[key]!="0" && vars[key]!="false")continue;
                string preference=Environment.GetEnvironmentVariable(key,EnvironmentVariableTarget.User)??
                    Environment.GetEnvironmentVariable(key,EnvironmentVariableTarget.Machine);
                if(preference==null)vars.Remove(key);else vars[key]=preference;
            }
            vars["TERM"]="xterm-256color";
            vars["COLORTERM"]="truecolor";
            var block=new StringBuilder();
            foreach(var pair in vars)block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            return block.ToString();
        }
        void StartProcess(string directory)
        {
            string shell=ShellPath();
            var args=new StringBuilder("\""+shell+"\" -NoLogo");
#if TEST
            args.Append(" -NoProfile");
#endif
            args.Append(" -NoExit -Command \"").Append(ShellSetup).Append("\"");
            job=CreateJobObjectW(IntPtr.Zero,IntPtr.Zero);
            Require(job!=IntPtr.Zero);
            var limits=new JobLimits{Flags=0x2000}; // 关闭最后一个作业句柄时终止该终端的进程树。
            Require(SetInformationJobObject(job,9,ref limits,Marshal.SizeOf(typeof(JobLimits))));
            IntPtr bytes=IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref bytes);
            Require(bytes!=IntPtr.Zero);
            // STARTF_USESTDHANDLES 配合空句柄让伪控制台直接分配标准流，避免继承宿主的重定向。
            var info=new Startup{Flags=0x100,Length=Marshal.SizeOf(typeof(Startup)),Attributes=Marshal.AllocHGlobal(bytes)};
            bool initialized=false;
            try
            {
                initialized=InitializeProcThreadAttributeList(info.Attributes,1,0,ref bytes);
                Require(initialized);
                Require(UpdateProcThreadAttribute(info.Attributes,0,new IntPtr(0x20016),console,new IntPtr(IntPtr.Size),IntPtr.Zero,IntPtr.Zero));
                ProcessInfo child;
                // 先挂起，再加入作业，保证最先启动的子进程也属于当前标签。
                var environment=Marshal.StringToHGlobalUni(TerminalEnvironment());
                try{Require(CreateProcessW(shell,args,IntPtr.Zero,IntPtr.Zero,false,0x80000|0x400|4,environment,directory,ref info,out child));}
                finally{Marshal.FreeHGlobal(environment);}
                process=child.Process;ProcessId=child.ProcessId;
                try
                {
                    Require(AssignProcessToJobObject(job,process));
                    Require(ResumeThread(child.Thread)!=uint.MaxValue);
                }
                catch{TerminateProcess(process,1);throw;}
                finally{CloseHandle(child.Thread);}
            }
            finally
            {
                if(initialized)DeleteProcThreadAttributeList(info.Attributes);
                Marshal.FreeHGlobal(info.Attributes);
            }
        }
        void ReadLoop()
        {
            try
            {
                using(var text=new StreamReader(reader,new UTF8Encoding(false),false,16384))
                {
                    var buffer=new char[16384];int n;
                    while((n=text.Read(buffer,0,buffer.Length))>0)
                        if(Volatile.Read(ref stopped)==0)output(new string(buffer,0,n));
                }
            }
            catch(IOException){}
            catch(ObjectDisposedException){}
        }
        void WaitForExit()
        {
            WaitForSingleObject(process,uint.MaxValue);
            Dispose();
            CloseHandle(process);
            exited();
        }
        void WriteLoop()
        {
            try
            {
                foreach(var action in writes.GetConsumingEnumerable())
                {
                    if(Volatile.Read(ref stopped)!=0)break;
                    action();
                }
            }
            catch(IOException){Dispose();}
            finally
            {
                try{input.Dispose();}catch(IOException){}
                ClosePseudoConsole(console);
                finished.TrySetResult(true);
            }
        }
        void Enqueue(Action action)
        {
            if(Volatile.Read(ref stopped)!=0)return;
            try{writes.Add(action);}catch(InvalidOperationException){}
        }
        public void Send(string data)
        {
            if(String.IsNullOrEmpty(data))return;
            Enqueue(()=>{var bytes=Encoding.UTF8.GetBytes(data);input.Write(bytes,0,bytes.Length);input.Flush();});
        }
        public void Resize(int cols,int rows){Enqueue(()=>ResizePseudoConsole(console,new Size(cols,rows)));}
        public void Dispose()
        {
            if(Interlocked.Exchange(ref stopped,1)!=0)return;
            CloseHandle(job);
            writes.CompleteAdding();
        }
    }
}
