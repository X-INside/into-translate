using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Into {
    [StructLayout(LayoutKind.Sequential)]
    internal struct Pixel {
        public int X,Y;
        public Pixel(int x,int y){X=x;Y=y;}
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Bounds {
        public int Left,Top,Right,Bottom;
        public bool Contains(Pixel p){return p.X>=Left&&p.X<Right&&p.Y>=Top&&p.Y<Bottom;}
    }
    internal static class Win {
        public delegate IntPtr MouseProc(int code,IntPtr message,IntPtr data);
        [DllImport("user32.dll",SetLastError=true)] public static extern IntPtr SetWindowsHookEx(int id,MouseProc fn,IntPtr module,uint tid);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr message,IntPtr data);
        [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out Pixel p);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h,out Bounds area);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Pixel p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h,uint kind);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int len);
        public static bool Chromium(IntPtr h){
            var name=new StringBuilder(100);
            return GetClassName(h,name,name.Capacity)>0 && name.ToString().StartsWith("Chrome_WidgetWin",StringComparison.Ordinal);
        }
        [DllImport("user32.dll")] public static extern uint GetDoubleClickTime();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out int process);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int code);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
        [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] public static extern IntPtr GetStyle(IntPtr h,int index);
        [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] public static extern IntPtr SetStyle(IntPtr h,int index,IntPtr value);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h,int id);
        public static bool Down(int code){return GetAsyncKeyState(code)<0;}
        public static Pixel Cursor {get{Pixel p;GetCursorPos(out p);return p;}}
        public static int Pid(IntPtr h){int id; GetWindowThreadProcessId(h,out id); return id;}
        public static bool Allowed(IntPtr h){
            int id=Pid(h);
            if(id<=0||id==Process.GetCurrentProcess().Id)return false;
            try{
                using(var p=Process.GetProcessById(id)){
                    switch(p.ProcessName.ToLowerInvariant()){
                        case "keepass":case "keepassxc":case "1password":case "bitwarden":
                        case "credentialuibroker":case "logonui":case "lockapp":return false;
                    }
                }
            }catch{return false;}
            return true;
        }
    }

    // UI Automation is queried on a bounded number of MTA workers, never inside the mouse hook.
    internal static class Selection {
        static readonly SemaphoreSlim slots=new SemaphoreSlim(2);
        static bool Password(AutomationElement element){
            if(element==null)return false;
            try{return element.Current.IsPassword;}catch{return true;}
        }
        internal static string ReadControl(AutomationElement element,Pixel mouse,bool near) {
            if(element==null||Password(element))return null;
            object value;
            if(!element.TryGetCurrentPattern(TextPattern.Pattern,out value))return null;
            var ranges=((TextPattern)value).GetSelection();
            if(ranges==null||ranges.Length!=1)return null;
            var range=ranges[0];
            var raw=range.GetText(TextRules.MaxLength+1);
            if(String.IsNullOrEmpty(raw)||raw.Length>TextRules.MaxLength)return null;
            string clean=TextRules.Clean(raw);
            if(clean.Length==0||TextRules.Private(clean))return null;
            if(near){
                try{
                    var rects=range.GetBoundingRectangles();
                    bool ok=rects.Length==0;
                    foreach(Rect r in rects){
                        if(mouse.X>=r.Left-64&&mouse.X<=r.Right+64&&mouse.Y>=r.Top-36&&mouse.Y<=r.Bottom+36){ok=true;break;}
                    }
                    if(!ok)return null;
                }catch(NotSupportedException){}
            }
            return clean;
        }
        static string Walk(AutomationElement el,Pixel p,bool near,int pid){
            for(int i=0;el!=null&&i<10;i++){
                try{
                    if(el.Current.ProcessId!=pid || Password(el)) return null;
                    string text=ReadControl(el,p,near);
                    if(text!=null)return text;
                    if(el.Current.ControlType==ControlType.Window)break;
                    el=TreeWalker.RawViewWalker.GetParent(el);
                }catch{break;}
            }
            return null;
        }
        internal static string Document(IntPtr target,Pixel point,bool keyboard) {
            var root=AutomationElement.FromHandle(target);
            var doc=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document));
            if(doc==null||doc.Current.ProcessId!=Win.Pid(target))return null;
            return ReadControl(doc,point,!keyboard);
        }
        internal static string Probe(IntPtr target,Pixel point,bool keyboard) {
            if(!Win.Allowed(target)||target!=Win.GetForegroundWindow())return null;
            AutomationElement focused=null,at=null;
            try{focused=AutomationElement.FocusedElement;}catch{}
            if(Password(focused))return null;
            if(!keyboard){
                var root=Win.GetAncestor(Win.WindowFromPoint(point),2);
                if(root!=target && Win.Pid(root)!=Win.Pid(target))return null;
                try{at=AutomationElement.FromPoint(new Point(point.X,point.Y));}catch{}
                if(Password(at))return null;
                if(at!=null){
                    string picked=Walk(at,point,true,at.Current.ProcessId);
                    if(picked!=null)return picked;
                }
            }
            if(focused!=null && target==Win.GetForegroundWindow()){
                int id=focused.Current.ProcessId;
                if(id==Win.Pid(target)||keyboard||(at!=null && id==at.Current.ProcessId)){
                    string picked=Walk(focused,point,!keyboard,id);
                    if(picked!=null)return picked;
                }
            }
            if(target==Win.GetForegroundWindow()&&Win.Chromium(target))return Document(target,point,keyboard);
            return null;
        }
        public static async Task<string> Read(IntPtr h,Pixel p,bool keyboard){
            if(!slots.Wait(0))return null;
            var task=Task.Run(delegate{
                try{return Probe(h,p,keyboard);}
                catch{return null;}
                finally{slots.Release();}
            });
            return await Task.WhenAny(task,Task.Delay(1550))==task?await task:null;
        }
    }

    internal sealed class Gestures : IDisposable {
        readonly Dispatcher ui;
        readonly IntPtr hwnd,hook;
        readonly HwndSource src;
        readonly Win.MouseProc callback;
        Pixel start,last;
        bool held,twice;
        long lastDown;
        int epoch;
        public bool Paused, Hotkey,ClipboardHotkey;
        public bool FromClipboard {get;private set;}
        public bool Watching { get{return hook!=IntPtr.Zero;} }
        public Func<Pixel,bool> OnPopup=delegate{return false;};
        public Action Hide=delegate{};
        public Action<string,Pixel,bool> Picked=delegate{};
        public Action<string> Warn=delegate{};
        public Gestures(IntPtr handle){
            ui=Dispatcher.CurrentDispatcher;
            hwnd=handle;src=HwndSource.FromHwnd(hwnd);src.AddHook(WindowMessage);
            callback=Listener;
            hook=Win.SetWindowsHookEx(14,callback,Win.GetModuleHandle(null),0);
            Hotkey=Win.RegisterHotKey(hwnd,71,0x4003,0x54);
            ClipboardHotkey=Win.RegisterHotKey(hwnd,72,0x4003,0x51);
        }
        IntPtr WindowMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp,ref bool handled){
            if(msg==0x312){
                if(wp.ToInt32()==71)Capture(Win.Cursor,true);
                if(wp.ToInt32()==72)ClipboardOnly();
                handled=true;
            }
            return IntPtr.Zero;
        }
        public void ClipboardOnly(){
            epoch++; Hide();
            try{
                string s=TextRules.Clean(Clipboard.GetText());
                if(s.Length==0||s.Length>TextRules.MaxLength||TextRules.Private(s)){
                    Warn("请先复制 1–6000 个字符的普通文本。含密钥的内容已跳过。");return;
                }
                FromClipboard=true; Picked(s,Win.Cursor,false);
            }catch{Warn("剪贴板暂时不可用，请重新复制后再试。");}
            finally{FromClipboard=false;}
        }
        IntPtr Listener(int code,IntPtr message,IntPtr data){
            try{
                int m=message.ToInt32();
                if(code>=0 && (m==0x201||m==0x202||m==0x204||m==0x207||m==0x20a||m==0x20e)){
                    var p=(Pixel)Marshal.PtrToStructure(data,typeof(Pixel));
                    ui.BeginInvoke(new Action(delegate{ProcessMouse(m,p);}),DispatcherPriority.Input);
                }
            }catch{}
            return Win.CallNextHookEx(hook,code,message,data);
        }
        void ProcessMouse(int m,Pixel p){
            if(OnPopup(p)){held=false;return;}
            if(m!=0x202){
                epoch++; Hide(); held=false;
                if(m!=0x201||Paused)return;
                long time=Stopwatch.GetTimestamp()*1000/Stopwatch.Frequency;
                twice=(time-lastDown<=Win.GetDoubleClickTime() && Math.Abs(last.X-p.X)<9&&Math.Abs(last.Y-p.Y)<9);
                lastDown=time; last=start=p; held=true;
            }else if(held){
                held=false;
                if(!Paused && (twice||Math.Abs(p.X-start.X)>=4||Math.Abs(p.Y-start.Y)>=4||Win.Down(0x10)))
                    Capture(p,false);
            }
        }
        public void Invalidate(){epoch++;held=false;}
        async void Capture(Pixel p,bool keyboard){
            int request=++epoch;
            IntPtr target=Win.GetForegroundWindow();
            if(!keyboard)await Task.Delay(105);
            if(epoch!=request||target!=Win.GetForegroundWindow())return;
            string text=await Selection.Read(target,p,keyboard);
            // Chromium may populate its accessibility tree just after the first query.
            if(text==null && request==epoch && Win.Chromium(target) && Win.GetForegroundWindow()==target){
                await Task.Delay(350);
                if(request!=epoch || Win.GetForegroundWindow()!=target)return;
                text=await Selection.Read(target,p,keyboard);
            }
            if(epoch!=request||target!=Win.GetForegroundWindow()||Win.Down(0x1B))return;
            if(text!=null)Picked(text,p,keyboard);
            else if(keyboard)Warn("没读到选区。请先复制文字，再按 Ctrl + Alt + Q 打开浮窗。");
        }
        public void Dispose(){
            Invalidate();
            if(hook!=IntPtr.Zero)Win.UnhookWindowsHookEx(hook);
            if(Hotkey)Win.UnregisterHotKey(hwnd,71);
            if(ClipboardHotkey)Win.UnregisterHotKey(hwnd,72);
            if(!src.IsDisposed)src.RemoveHook(WindowMessage);
        }
    }
}
