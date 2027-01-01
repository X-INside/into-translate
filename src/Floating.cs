using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Into {
    internal sealed class Floating : View {
        readonly Vault store; readonly Outbox box; readonly Api api;
        readonly IntPtr hwnd;
        CancellationTokenSource active;
        string text="",word;
        Direction direction;
        bool demo,previewStar,details;
        Pixel anchor;
        DateTime since;
        IntPtr owner;
        readonly TextBlock result;
        public IntPtr Handle {get{return hwnd;}}
        public Action<string> Configure=delegate{};
        public Floating(Vault db,Outbox q,Api service):base("Popup.xaml"){
            store=db;box=q;api=service;
            result=Label("Result");
            GlyphTypeface font;
            if(!new Typeface("Segoe Fluent Icons").TryGetGlyphTypeface(out font)||!font.CharacterToGlyphMap.ContainsKey(0xF1D4))
                Label("TranslateGlyph").Text="\uE774";
            hwnd=new WindowInteropHelper(Window).EnsureHandle();
            long style=Win.GetStyle(hwnd,-20).ToInt64();
            Win.SetStyle(hwnd,-20,new IntPtr(style|0x08000080L)); // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            HwndSource.FromHwnd(hwnd).AddHook(NoActivate);
            Window.SizeChanged+=(s,e)=>Place();
            Btn("Translate").Click+=async (s,e)=>await Translate();
            Btn("Retry").Click+=async (s,e)=>await Translate();
            Btn("QuickMark").Click+= (s,e)=>Mark();
            Btn("Mark").Click+= (s,e)=>Mark();
            Btn("QuickClose").Click+=(s,e)=>Hide();
            Btn("Close").Click+=(s,e)=>Hide();
            Btn("QuickConfig").Click+=(s,e)=>Settings("");
            Btn("Configure").Click+=(s,e)=>Settings("");
            Btn("Fix").Click+=(s,e)=>Settings("eudic");
            Btn("Copy").Click+=async (s,e)=>{
                string copy=result.Text;
                if(!String.IsNullOrEmpty(copy)){
                    try{Clipboard.SetText(copy);Label("CopyLabel").Text="已复制";Label("CopyIcon").Text="\uE73E";}
                    catch{Label("CopyLabel").Text="复制失败";}
                    await Task.Delay(1400);Label("CopyLabel").Text="复制译文";Label("CopyIcon").Text="\uE8C8";
                }
            };
            box.Changed+=UpdateStar;
        }
        IntPtr NoActivate(IntPtr h,int msg,IntPtr wp,IntPtr lp,ref bool handled){
            if(msg==0x0021){handled=true;return new IntPtr(3);}
            return IntPtr.Zero;
        }
        void Settings(string where){Hide();Configure(where);}
        void Place(){
            if(!Window.IsVisible)return;
            Bounds r;
            if(!Win.GetWindowRect(hwnd,out r))return;
            var a=System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(anchor.X,anchor.Y)).WorkingArea;
            var scale=PresentationSource.FromVisual(Window).CompositionTarget.TransformToDevice.M11;
            int width=r.Right-r.Left, height=r.Bottom-r.Top, gap=(int)(16*scale);
            int x=anchor.X-(details?(int)(36*scale):width/2);
            x=Math.Max(a.Left,Math.Min(x,a.Right-width));
            int y=anchor.Y+gap;
            if(!details&&anchor.Y-height-gap>=a.Top)y=anchor.Y-height-gap;
            else if(y+height>a.Bottom && anchor.Y-height-gap>=a.Top)y=anchor.Y-height-gap;
            y=Math.Max(a.Top,Math.Min(y,a.Bottom-height));
            if(x!=r.Left||y!=r.Top)Win.SetWindowPos(hwnd,IntPtr.Zero,x,y,0,0,0x0015);
        }
        public bool Inside(Pixel p){
            Bounds b;
            return Window.IsVisible&&Win.GetWindowRect(hwnd,out b)&&b.Contains(p);
        }
        public void Tick(){
            if(!Window.IsVisible)return;
            if(Win.Down(0x1B)||(!demo && owner!=Win.GetForegroundWindow()&&Win.GetForegroundWindow()!=hwnd)){
                Hide();return;
            }
            if(!details && !Inside(Win.Cursor) && (DateTime.UtcNow-since).TotalSeconds>12)Hide();
        }
        public void Hide(){
            Cancel();
            if(!Window.IsVisible)return;
            Window.Hide();
            text="";word=null;demo=false;
            result.Text=Label("Original").Text="";
            Btn("Mark").ToolTip=Btn("QuickMark").ToolTip=null;
        }
        void Cancel(){
            Progress(false);
            if(active!=null){var old=active;active=null;old.Cancel();}
        }
        void Progress(bool on){
            var bar=Get<Border>("Bar");
            var transform=bar.RenderTransform as TranslateTransform;
            if(transform==null||transform.IsFrozen)bar.RenderTransform=transform=new TranslateTransform();
            transform.BeginAnimation(TranslateTransform.XProperty,null);
            Visible("ProgressTrack",on);
            if(on&&SystemParameters.ClientAreaAnimation&&!Appearance.Contrast){
                var motion=new DoubleAnimation(-128,410,TimeSpan.FromSeconds(1.25)){RepeatBehavior=RepeatBehavior.Forever};
                transform.BeginAnimation(TranslateTransform.XProperty,motion);
            }
        }
        void RetryHint(string action){
            Btn("Retry").ToolTip=action;
            AutomationProperties.SetName(Btn("Retry"),action);
        }
        void Expand(){
            details=true;
            Visible("Tools",false);Visible("Details",true);
            Get<ScrollViewer>("ContentScroll").ScrollToTop();
            Window.UpdateLayout();Place();
        }
        public async void Show(string selected,Pixel position,bool translate,bool example=false,Direction previewDirection=null){
            Cancel();
            demo=example;previewStar=false;
            since=DateTime.UtcNow;owner=Win.GetForegroundWindow();
            text=selected;anchor=position;
            var pair=example&&previewDirection!=null?previewDirection:Direction.From(store.Data);
            direction=pair.Resolve(text);
            word=direction.CanBookmark?TextRules.Term(text):null;
            string action=pair.Target==Language.Smart?"翻译":"译为"+direction.Target.Name;
            Label("TranslateLabel").Text=action;
            Btn("Translate").ToolTip=direction.Caption;
            AutomationProperties.SetName(Btn("Translate"),action);
            details=false;
            Visible("Tools",true);Visible("Details",false);Visible("Status",false);Visible("SyncStrip",false);
            Visible("QuickMark",word!=null);Visible("Mark",word!=null);
            Label("Original").Text=text;
            Label("Original").FontSize=word==null?14:22;
            Label("Original").FontWeight=word==null?FontWeights.Normal:FontWeights.SemiBold;
            Ink("Original",word==null?"Sub":"Ink");
            Label("Original").LineHeight=word==null?20:30;
            Visible("Demo",demo);
            Label("Language").Text=direction.Caption;
            Label("Original").FlowDirection=direction.Source.Code=="ar"?FlowDirection.RightToLeft:FlowDirection.LeftToRight;
            result.FlowDirection=direction.Target.Code=="ar"?FlowDirection.RightToLeft:FlowDirection.LeftToRight;
            Label("CopyLabel").Text="复制译文";Label("CopyIcon").Text="\uE8C8";
            RetryHint("重新翻译");
            result.Text="";Btn("Copy").IsEnabled=false; Btn("Retry").IsEnabled=true;
            Btn("QuickMark").ToolTip=Btn("Mark").ToolTip=demo?"预览操作，不会写入欧路":word==null?"":"收藏「"+word+"」到欧路";
            UpdateStar();
            if(!Window.IsVisible){
                Win.SetWindowPos(hwnd,IntPtr.Zero,anchor.X,anchor.Y,0,0,0x0015);
                Window.Show();
            }
            Window.UpdateLayout(); Place();
            if(translate)await Translate();
        }
        public async Task Translate(){
            if(!demo&&String.IsNullOrEmpty(store.Data.EffectiveKey)){Settings("openai");return;}
            Cancel();Expand();
            result.Text="";
            Btn("Copy").IsEnabled=false; Btn("Retry").IsEnabled=false;RetryHint("重新翻译");Progress(!demo);
            Status("正在翻译…",false);
            var request=active=new CancellationTokenSource();
            try{
                if(demo){
                    result.Text=direction.PreviewText;
                    Visible("Status",false);
                }else{
                    var ui=Window.Dispatcher;
                    await api.Translate(text,store.Data.EffectiveKey,store.Data.Model,direction,delta=>{
                        ui.BeginInvoke(new Action(delegate{
                            if(request!=active)return;
                            result.Text+=delta; Visible("Status",false);
                        }),DispatcherPriority.Normal);
                    },request.Token);
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
                if(request==active) Btn("Copy").IsEnabled=true;
            }catch(Exception e){
                if(request==active){
                    Status(Problem.Describe(e),true); RetryHint("重试");
                    Btn("Copy").IsEnabled=result.Text.Length>0;
                }
            }finally{
                if(request==active){active=null;Btn("Retry").IsEnabled=true;Progress(false);}
                request.Dispose();
            }
        }
        void Status(string message,bool error){
            Label("Status").Text=message;
            Ink("Status",error?"Error":"Sub"); Visible("Status",true);
        }
        public void Mark(){
            if(word==null)return;
            if(demo){previewStar=!previewStar; UpdateStar();return;}
            if(store.Data.Auth.Length==0){Settings("eudic");return;}
            since=DateTime.UtcNow;
            try{box.Mark(word);UpdateStar();}
            catch(Exception e){Expand();Status(Problem.Describe(e),true);}
        }
        internal void UpdateStar(){
            if(word==null)return;
            var pending=demo?null:box.Entry(word);
            bool ok=demo?previewStar:box.Confirmed(word);
            string caption=ok?(demo?"已收藏 · 示例":"欧路已收词"):pending==null?"收藏到欧路":box.Busy&&pending.Error==null?"正在收藏…":"待同步";
            Label("QuickLabel").Text=Label("MarkLabel").Text=caption;
            AutomationProperties.SetName(Btn("QuickMark"),caption);
            AutomationProperties.SetName(Btn("Mark"),caption);
            foreach(string id in new[]{"Star","SmallStar"}){
                Label(id).Text=ok?"\uE735":pending!=null?"\uE895":"\uE734";
                Ink(id,ok?"Starred":pending!=null?"LinkInk":"Ink");
            }
            if(pending!=null&&!String.IsNullOrEmpty(pending.Error)){
                Label("SyncText").Text=pending.Error+(pending.Blocked?"":"，稍后自动重试");
                Visible("SyncStrip",true);
                if(Window.IsVisible&&!details) {Expand();RetryHint("翻译");}
            }else Visible("SyncStrip",false);
        }
    }
}
