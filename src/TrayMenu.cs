using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
namespace Into {
    internal sealed class TrayMenu:View {
        public Action<string> Chosen=delegate{};
        public TrayMenu():base("Tray.xaml") {
            foreach(string id in new[]{"Settings","Clipboard","Pause","Sync","Quit"}){
                Btn(id).Click+=(s,e)=>{ Window.Hide();Chosen(id); };
            }
            Window.Deactivated+=(s,e)=>{if(Window.IsVisible)Window.Hide();};
            Window.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){Window.Hide();e.Handled=true;}
                else if(e.Key==Key.Up||e.Key==Key.Down){
                    var current=Keyboard.FocusedElement as UIElement;
                    if(current!=null)current.MoveFocus(new TraversalRequest(e.Key==Key.Up?FocusNavigationDirection.Previous:FocusNavigationDirection.Next));
                    e.Handled=true;
                }
            };
        }
        public void SetState(bool paused,bool shortcut,int pending){
            Label("PauseIcon").Text=paused?"\uE768":"\uE769";
            Label("PauseCaption").Text=paused?"恢复自动取词":"暂停自动取词";
            Label("SyncCaption").Text=pending>0?pending+" 个生词待同步":"没有待同步的生词";
            AutomationProperties.SetName(Btn("Pause"),Label("PauseCaption").Text);
            AutomationProperties.SetName(Btn("Sync"),Label("SyncCaption").Text);
            Btn("Sync").IsEnabled=pending>0;
            Visible("Hint",shortcut);
        }
        public void Show(Pixel p) {
            var h=new WindowInteropHelper(Window).EnsureHandle();
            var work=System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(p.X,p.Y)).WorkingArea;
            Win.SetWindowPos(h,IntPtr.Zero,p.X,p.Y,0,0,0x0015);
            Window.Show();Window.UpdateLayout();
            Bounds b;Win.GetWindowRect(h,out b);
            int width=b.Right-b.Left, height=b.Bottom-b.Top;
            int x=Math.Max(work.Left+4,Math.Min(work.Right-width-4,p.X-width/2));
            int y=p.Y-height-6>=work.Top?p.Y-height-6:p.Y+6;
            y=Math.Max(work.Top+4,Math.Min(work.Bottom-height-4,y));
            Win.SetWindowPos(h,IntPtr.Zero,x,y,0,0,0x0015);
            Window.Activate();Btn("Settings").Focus();
        }
    }
}
