using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TaskCenter
{
    // WPF 弹层与实际接收输入的窗口可能不同。先取得屏幕像素，再换算成输入法所用的客户区坐标。
    static class ImePlacement
    {
        [StructLayout(LayoutKind.Sequential)] struct Pixel {internal int X,Y;}
        [StructLayout(LayoutKind.Sequential)] struct Area {internal int Left,Top,Right,Bottom;}
        [StructLayout(LayoutKind.Sequential)] struct Composition {internal int Style;internal Pixel Position;internal Area Rect;}
        [StructLayout(LayoutKind.Sequential)] struct Candidate {internal int Index,Style;internal Pixel Position;internal Area Rect;}
        [DllImport("user32.dll")] static extern IntPtr GetFocus();
        [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr window,ref Pixel point);
        [DllImport("user32.dll")] static extern bool SetCaretPos(int x,int y);
        [DllImport("imm32.dll")] static extern IntPtr ImmGetContext(IntPtr window);
        [DllImport("imm32.dll")] static extern bool ImmReleaseContext(IntPtr window,IntPtr context);
        [DllImport("imm32.dll")] static extern bool ImmSetCompositionWindow(IntPtr context,ref Composition form);
        [DllImport("imm32.dll")] static extern bool ImmSetCandidateWindow(IntPtr context,ref Candidate form);
        const int CfsPoint=2,CfsExclude=0x80,StartComposition=0x10d,UpdateComposition=0x10f,Notify=0x282,OpenCandidate=5;
        static HwndSource hooked;
        static bool installed,scheduled,applying;

        internal static void Install()
        {
            if(installed)return;
            installed=true;
            var type=typeof(TextBoxBase);
            EventManager.RegisterClassHandler(type,Keyboard.GotKeyboardFocusEvent,new KeyboardFocusChangedEventHandler(Focus),true);
            EventManager.RegisterClassHandler(type,Keyboard.LostKeyboardFocusEvent,new KeyboardFocusChangedEventHandler(Blur),true);
            EventManager.RegisterClassHandler(type,Keyboard.PreviewKeyDownEvent,new KeyEventHandler((s,e)=>Position()),true);
            EventManager.RegisterClassHandler(type,TextCompositionManager.PreviewTextInputStartEvent,new TextCompositionEventHandler((s,e)=>Position()),true);
            EventManager.RegisterClassHandler(type,TextBoxBase.SelectionChangedEvent,new RoutedEventHandler((s,e)=>Schedule((TextBoxBase)s)),true);
        }
        static void Focus(object sender,KeyboardFocusChangedEventArgs e)
        {
            Schedule((TextBoxBase)sender);
        }
        static void Blur(object sender,KeyboardFocusChangedEventArgs e)
        {
            if(hooked!=null && !hooked.IsDisposed)hooked.RemoveHook(Message);
            hooked=null;
        }
        static void Schedule(TextBoxBase field)
        {
            if(scheduled || field.IsReadOnly || !field.IsKeyboardFocused)return;
            scheduled=true;
            field.Dispatcher.BeginInvoke(new Action(()=>{scheduled=false;Position();}),DispatcherPriority.Input);
        }
        static IntPtr Message(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled)
        {
            if(!applying && (msg==StartComposition || msg==UpdateComposition || (msg==Notify && w.ToInt64()==OpenCandidate)))
            {
                Position();
                var field=Keyboard.FocusedElement as TextBoxBase;
                if(field!=null)Schedule(field);
            }
            return IntPtr.Zero;
        }

        internal static Rect Anchor(TextBoxBase field,IntPtr window)
        {
            if(window==IntPtr.Zero || !field.IsVisible || PresentationSource.FromVisual(field)==null)return Rect.Empty;
            var plain=field as TextBox;
            var rich=field as RichTextBox;
            var rect=plain!=null?plain.GetRectFromCharacterIndex(plain.CaretIndex):
                rich!=null?rich.CaretPosition.GetCharacterRect(LogicalDirection.Forward):Rect.Empty;
            if(rect.IsEmpty || rect.Height<=0)return Rect.Empty;
            var a=field.PointToScreen(rect.TopLeft);
            var b=field.PointToScreen(rect.BottomLeft);
            var pixel=new Pixel{X=(int)Math.Round(a.X),Y=(int)Math.Round(a.Y)};
            if(!ScreenToClient(window,ref pixel))return Rect.Empty;
            return new Rect(pixel.X,pixel.Y,1,Math.Max(1,Math.Round(b.Y-a.Y)));
        }
        static void Position()
        {
            var field=Keyboard.FocusedElement as TextBoxBase;
            if(applying || field==null || field.IsReadOnly || !InputMethod.GetIsInputMethodEnabled(field))return;
            var handle=GetFocus();
            if(handle==IntPtr.Zero)return;
            var source=HwndSource.FromHwnd(handle);
            if(source==null || source.IsDisposed || source.Dispatcher!=field.Dispatcher)return;
            applying=true;
            try
            {
                if(hooked!=source)
                {
                    if(hooked!=null && !hooked.IsDisposed)hooked.RemoveHook(Message);
                    hooked=source;
                    hooked.AddHook(Message);
                }
                var rect=Anchor(field,handle);
                if(rect.IsEmpty || !field.IsKeyboardFocused || GetFocus()!=handle)return;
                int x=(int)rect.X,y=(int)rect.Y,bottom=(int)rect.Bottom+2;
                // 同时照顾读取系统光标的输入法和使用 IMM 候选窗的输入法，不改变输入法状态。
                SetCaretPos(x,y);
                var context=ImmGetContext(handle);
                if(context==IntPtr.Zero)return;
                try
                {
                    var point=new Pixel{X=x,Y=bottom};
                    var comp=new Composition{Style=CfsPoint,Position=point};
                    var candidate=new Candidate{Style=CfsExclude,Position=point,Rect=new Area{Left=x,Top=y,Right=x+1,Bottom=bottom}};
                    ImmSetCompositionWindow(context,ref comp);
                    ImmSetCandidateWindow(context,ref candidate);
                }
                finally{ImmReleaseContext(handle,context);}
            }
            catch(InvalidOperationException){/* 弹层已关闭或输入控件已从视觉树移除。 */}
            finally{applying=false;}
        }
    }
}
