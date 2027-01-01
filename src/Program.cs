using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("Into")]
[assembly: AssemblyProduct("Into Translate")]
[assembly: AssemblyDescription("Any language. One selection.")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

namespace Into {
    internal static class Program {
        [STAThread]
        public static int Main(){
            bool owns;
            using(var one=new Mutex(true,@"Local\Into.Translator.Desktop.100",out owns))
            using(var open=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\Into.Translator.Open.100")){
                if(!owns){open.Set();return 0;}
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                ServicePointManager.SecurityProtocol=SecurityProtocolType.SystemDefault;
                string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                Vault store;
                try{store=Vault.OpenProfile(root);}
                catch(Problem p){MessageBox.Show(p.Message,"Into",MessageBoxButton.OK,MessageBoxImage.Warning);return 1;}
                catch{MessageBox.Show("无法读取或迁移加密设置。请检查当前用户的本地应用数据目录及权限。\n"+root,"Into",MessageBoxButton.OK,MessageBoxImage.Warning);return 1;}
                try{
                    using(var desktop=new Desktop(app,store,open)){
                        if(Array.IndexOf(Environment.GetCommandLineArgs(),"--settings")>=0)open.Set();
                        return app.Run();
                    }
                }catch(Exception ex){
                    MessageBox.Show("Into 无法继续运行。请重新启动。\n"+ex.GetType().Name,"Into",MessageBoxButton.OK,MessageBoxImage.Error);
                    return 2;
                }
            }
        }
    }
    internal sealed class Desktop : IDisposable {
        readonly Application app;
        readonly Vault store;
        readonly Api api=new Api();
        readonly Outbox box;
        readonly Settings settings;
        readonly Floating popup;
        readonly Gestures gestures;
        readonly Forms.NotifyIcon tray;
        readonly DispatcherTimer timer;
        readonly EventWaitHandle open;
        readonly TrayMenu menu;
        bool exiting,informed;
        int ticks;
        public Desktop(Application a,Vault db,EventWaitHandle signal){
            app=a; store=db;open=signal;
            Appearance.Apply(store.Data.Theme);
            box=new Outbox(store,api);
            settings=new Settings(store,box,api);
            popup=new Floating(store,box,api);
            gestures=new Gestures(popup.Handle);
            menu=new TrayMenu();
            menu.Chosen+=id=>{
                if(id=="Settings")ShowSettings("");
                if(id=="Sync")ShowSettings("queue");
                if(id=="Clipboard")gestures.ClipboardOnly();
                if(id=="Pause"){popup.Hide();gestures.Invalidate();gestures.Paused=!gestures.Paused;UpdateTray();}
                if(id=="Quit"){exiting=true;settings.Closing=true;app.Shutdown();}
            };
            tray=new Forms.NotifyIcon{Text="Into Translate",Icon=View.TrayIcon(),Visible=true};
            tray.MouseClick+=(s,e)=>{
                if(e.Button==Forms.MouseButtons.Left)ShowSettings("");
                if(e.Button==Forms.MouseButtons.Right){popup.Hide();menu.Show(Win.Cursor);}
            };
            tray.BalloonTipClicked+=(s,e)=>ShowSettings("");
            // Leave automatic selection reading paused until the first settings save.
            gestures.Paused=store.IsNew;
            settings.Preview=delegate {
                Point p=settings.Get<System.Windows.Controls.Button>("Preview").PointToScreen(new Point(-75,70));
                var pair=settings.SelectedDirection;
                popup.Show(pair.Example,new Pixel((int)p.X,(int)p.Y),false,true,pair);
            };
            settings.Saved=delegate{
                gestures.Paused=false;UpdateTray();
                Tip("设置已保存。双击英文单词或拖选文字即可使用。");informed=true;
            };
            settings.Hidden=delegate{
                popup.Hide();
                if(!informed&&!exiting){
                    informed=true;
                    app.Dispatcher.BeginInvoke(new Action(delegate{
                        if(!exiting&&store.IsNew)Tip("Into 已收起到托盘。单击托盘图标或再次打开程序可进入设置。");
                    }));
                }
            };
            box.Changed+=UpdateTray;
            popup.Configure=ShowSettings;
            gestures.Hide=popup.Hide;
            gestures.OnPopup=popup.Inside;
            gestures.Picked=(text,p,translate)=>{
                // An explicit clipboard read is local even when selection auto-translate is enabled.
                popup.Show(text,p,translate || (store.Data.Auto && !gestures.FromClipboard));
            };
            gestures.Warn=Tip;
            timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(120)};
            timer.Tick+=Tick;timer.Start();
            UpdateTray();
            if(store.IsNew||(store.Data.EffectiveKey.Length==0 && store.Data.Auth.Length==0)||
               !gestures.Watching||(!gestures.ClipboardHotkey&&!gestures.Hotkey))ShowSettings("");
            else Tip("Into 已启动，点击托盘图标可更改设置。");
        }
        void Tick(object sender,EventArgs e){
            popup.Tick();
            if(open.WaitOne(0)) ShowSettings("");
            if(++ticks%15==0)box.Pump();
            if(ticks%25==0)Appearance.Apply(Appearance.Mode,Appearance.Contrast);
        }
        void ShowSettings(string where){
            if(exiting)return;
            gestures.Invalidate(); popup.Hide();settings.Show(where);
            settings.Shortcuts(gestures.Hotkey,gestures.ClipboardHotkey);
            if(!gestures.Watching)settings.Notice("未能启动鼠标监听，请先用快捷键取词。",true);
        }
        void UpdateTray(){
            int n=store.Data.Queue.Count;
            menu.SetState(gestures.Paused,gestures.ClipboardHotkey,n);
            tray.Text="Into Translate"+(gestures.Paused?" · 自动取词已暂停":" · 划词翻译")+(n==0?"":" · "+n+" 个待同步");
        }
        void Tip(string message){if(!exiting)tray.ShowBalloonTip(2500,"Into",message,Forms.ToolTipIcon.Info);}
        public void Dispose(){
            exiting=true;settings.Closing=true;timer.Stop();gestures.Dispose();
            tray.Visible=false;tray.Icon.Dispose();tray.Dispose();
            box.Dispose();api.Dispose();
        }
    }
}
