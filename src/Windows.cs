using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IconPath=System.Windows.Shapes.Path;

namespace Into {
    internal abstract class View {
        public Window Window;
        public T Get<T>(string id) where T:class {return (T)Window.FindName(id);}
        protected TextBlock Label(string id){return Get<TextBlock>(id);}
        protected Button Btn(string id){return Get<Button>(id);}
        protected void Visible(string name,bool on){Get<UIElement>(name).Visibility=on?Visibility.Visible:Visibility.Collapsed;}
        protected void Ink(string name,string token){Label(name).SetResourceReference(TextBlock.ForegroundProperty,token);}
        static string Resource(string name){
            using(var r=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name)))return r.ReadToEnd();
        }
        protected View(string resource) {
            Window=(Window)XamlReader.Parse(Resource(resource).Replace("<!--THEME-->",Resource("Theme.xaml")));
            if(Appearance.Snapshot)Window.AllowsTransparency=true;
            Appearance.Attach(Window,resource!="Settings.xaml");
            using(var stream=IconFile())
            using(var ico=new System.Drawing.Icon(stream,64,64)){
                Window.Icon=Imaging.CreateBitmapSourceFromHIcon(ico.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                if(Get<Image>("Logo")!=null)Get<Image>("Logo").Source=Window.Icon;
            }
        }
        static Stream IconFile(){return Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.ico");}
        public static System.Drawing.Icon TrayIcon(){
            var size=System.Windows.Forms.SystemInformation.SmallIconSize;
            using(var stream=IconFile())
            using(var icon=new System.Drawing.Icon(stream,size)){
                return (System.Drawing.Icon)icon.Clone();
            }
        }
    }

    internal sealed class Settings : View {
        readonly Vault store; readonly Outbox box; readonly Api api;
        readonly PasswordBox key,auth;
        readonly ComboBox books,mode,source,target;
        readonly string[] modes={"System","Light","Dark"};
        readonly CheckBox auto;
        readonly TextBox model;
        bool loading,changingDirection;
        CancellationTokenSource refresh;
        public Action Preview=delegate{};
        public Action Saved=delegate{};
        public Action Hidden=delegate{};
        public bool Closing;
        public Settings(Vault db,Outbox q,Api service):base("Settings.xaml"){
            store=db;box=q;api=service;
            key=Get<PasswordBox>("ApiKey");auth=Get<PasswordBox>("Auth");books=Get<ComboBox>("Books");
            auto=Get<CheckBox>("Auto");model=Get<TextBox>("Model");
            mode=Get<ComboBox>("Mode");
            mode.ItemsSource=new[]{"跟随系统","浅色","深色"};
            GlyphTypeface glyph;
            if(!new Typeface("Segoe Fluent Icons").TryGetGlyphTypeface(out glyph)||!glyph.CharacterToGlyphMap.ContainsKey(0xF1D4))
                Label("LanguageGlyph").Text="\uE774";
            source=Get<ComboBox>("SourceLanguage");target=Get<ComboBox>("TargetLanguage");
            source.ItemsSource=Language.Choices(Language.Auto);
            target.ItemsSource=Language.Choices(Language.Smart);
            source.SelectionChanged+=(s,e)=>LanguageChanged(true);
            target.SelectionChanged+=(s,e)=>LanguageChanged(false);
            Btn("SwapLanguages").Click+=(s,e)=>{
                var pair=SelectedDirection;
                if(pair.Source!=Language.Auto && pair.Target!=Language.Smart)
                    SetDirection(new Direction(pair.Target,pair.Source));
            };
            mode.SelectionChanged+=(s,e)=>{if(!loading&&mode.SelectedIndex>=0)Appearance.Apply(modes[mode.SelectedIndex]);};
            Window.MaxHeight=Math.Max(320,SystemParameters.WorkArea.Height-24);
            Window.MaxWidth=Math.Max(390,SystemParameters.WorkArea.Width-24);
            Window.Height=Math.Min(Window.Height,Window.MaxHeight);
            Window.Width=Math.Min(Window.Width,Window.MaxWidth);
            if(Window.Width<555){
                var pickers=Get<StackPanel>("LanguagePickers");
                DockPanel.SetDock(pickers,Dock.Bottom);pickers.Margin=new Thickness(0,0,0,12);
            }
            Window.Closing+=(s,e)=>{if(!Closing){e.Cancel=true;Window.Hide();}};
            Window.IsVisibleChanged+=(s,e)=>{if(!Window.IsVisible&&!Closing){CancelRefresh();Appearance.Apply(store.Data.Theme);Hidden();}};
            Window.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=System.Windows.Input.Key.Escape||books.IsDropDownOpen||mode.IsDropDownOpen||
                   source.IsDropDownOpen||target.IsDropDownOpen)return;
                e.Handled=true;
                Window.Hide();
            };
            Get<Grid>("TitleArea").MouseLeftButtonDown+=(s,e)=>{if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed)Window.DragMove();};
            Btn("Dismiss").Click+=(s,e)=>Window.Hide();
            Btn("Cancel").Click+=(s,e)=>Window.Hide();
            Btn("Minimize").Click+=(s,e)=>Window.WindowState=WindowState.Minimized;
            Btn("AIToggle").Click+=(s,e)=>Expand("AI",!Expanded("AI"),true);
            Btn("EUToggle").Click+=(s,e)=>Expand("EU",!Expanded("EU"),true);
            Btn("KeyPage").Click+=(s,e)=>Open("https://platform.openai.com/api-keys");
            Btn("AuthPage").Click+=(s,e)=>Open("https://my.eudic.net/OpenAPI/Authorization");
            Btn("Preview").Click+=(s,e)=>{if(CheckDirection())Preview();};
            Btn("Save").Click+=(s,e)=>Apply();
            Btn("Fetch").Click+=async (s,e)=>await Fetch();
            Btn("Retry").Click+=(s,e)=>{if(!box.Busy){box.Retry();UpdateQueue();}};
            key.PasswordChanged+=(s,e)=>{Visible("KeyHint",key.Password.Length==0);Summarize();};
            auth.PasswordChanged+=(s,e)=>{
                Visible("AuthHint",auth.Password.Length==0);
                if(!loading){CancelRefresh();SetBooks(new List<Book>{new Book()},0);}
                Summarize();
            };
            books.SelectionChanged+=(s,e)=>Summarize();
            model.TextChanged+=(s,e)=>Summarize();
            auto.Checked+= (s,e)=>SwitchLabel();
            auto.Unchecked+= (s,e)=>SwitchLabel();
            box.Changed+=UpdateQueue;
        }
        public Direction SelectedDirection {
            get{return new Direction(source.SelectedItem as Language??Language.Auto,target.SelectedItem as Language??Language.Smart);}
        }
        void SetDirection(Direction pair){
            changingDirection=true;
            try{source.SelectedItem=pair.Source;target.SelectedItem=pair.Target;}
            finally{changingDirection=false;}
            bool smart=pair.Target==Language.Smart, automatic=pair.Source==Language.Auto;
            bool invalid=pair.Source==pair.Target;
            Visible("DirectionArrow",automatic);Visible("SwapLanguages",!automatic);
            Btn("SwapLanguages").IsEnabled=!invalid;
            Label("LanguageHint").Text=invalid?"请选择不同的源语言和目标语言。":
                smart?"中文译成英语，其他语言译成简体中文。":
                automatic?"自动识别原文，译成"+pair.Target.Name+"。":
                "将"+pair.Source.Name+"译成"+pair.Target.Name+"。";
            Ink("LanguageHint",invalid?"Error":"Sub");
        }
        void LanguageChanged(bool changedSource){
            if(loading||changingDirection)return;
            var pair=SelectedDirection;
            if(pair.Target==Language.Smart&&pair.Source!=Language.Auto)
                pair=changedSource?new Direction(pair.Source,Direction.DefaultFor(pair.Source)):new Direction(Language.Auto,Language.Smart);
            SetDirection(pair);
        }
        bool CheckDirection(){
            var pair=SelectedDirection;
            if(pair.Source!=pair.Target)return true;
            Get<DockPanel>("LanguageRow").BringIntoView();target.Focus();return false;
        }
        void SwitchLabel(){
            bool enabled=auto.IsChecked==true;
            Label("SwitchState").Text=enabled?"开":"关";
            Label("AutoHint").Text=enabled?"每次划词都会将选区发送给 OpenAI 并产生费用。":"点击翻译或使用翻译快捷键时才发送选区。";
        }
        bool Expanded(string group){return Get<Border>(group+"Options").Visibility==Visibility.Visible;}
        public void Expand(string group,bool open,bool scroll=false){
            Visible(group+"Options",open);
            Label(group+"Chevron").Text=open?"\uE70E":"\uE70D";
            System.Windows.Automation.AutomationProperties.SetHelpText(Btn(group+"Toggle"),open?"已展开，单击收起":"已收起，单击展开");
            if(open&&scroll)Window.Dispatcher.BeginInvoke(new Action(()=>Get<Border>(group+"Group").BringIntoView()),DispatcherPriority.Loaded);
        }
        void Badge(string group,bool configured,bool dirty) {
            Visible(group+"BadgeIcon",configured&&!dirty);
            Label(group+"Badge").Text=dirty?"未保存":configured?"已配置":"待配置";
            Ink(group+"Badge",dirty?"LinkInk":"Sub");
        }
        void Summarize(){
            if(loading)return;
            var p=store.Data;
            bool hasKey=key.Password.Length>0||!String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
            var book=(books.SelectedItem as Book)??new Book();
            Label("AISummary").Text=hasKey?model.Text.Trim():"添加 API Key 并选择模型";
            Label("EUSummary").Text=auth.Password.Length==0?"连接欧路账号，收藏英文单词和短语":book.Name;
            Badge("AI",hasKey,key.Password!=p.Key||model.Text!=p.Model);
            Badge("EU",auth.Password.Length>0,auth.Password!=p.Auth||book.Id!=p.BookId);
        }
        public void Shortcuts(bool selection,bool clipboard) {
            Visible("TranslateKeys",selection);Visible("TranslateConflict",!selection);
            Visible("ClipKeys",clipboard);Visible("ClipConflict",!clipboard);
        }
        void Open(string url){
            try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
            catch{Notice("无法打开默认浏览器，请检查系统设置。",true);}
        }
        void CancelRefresh(){
            if(refresh!=null){refresh.Cancel();refresh=null;}
            Btn("Fetch").IsEnabled=true; Btn("Fetch").Content="读取分组";
        }
        void SetBooks(List<Book> rows,int selected){books.ItemsSource=rows; books.SelectedIndex=selected;}
        public void UpdateQueue(){
            int count=store.Data.Queue.Count;
            string detail=box.LastError;
            if(String.IsNullOrEmpty(detail) && count>0)detail=store.Data.Queue[0].Error;
            Label("Queue").Text=count==0?"只收藏英文单词和短语，通过欧路账号同步到各设备。":
              count+" 个词待同步"+(box.Busy?" · 正在同步…":String.IsNullOrEmpty(detail)?"": " · "+detail);
            Visible("QueueRow",count>0);Visible("Retry",count>0);
            Btn("Retry").IsEnabled=!box.Busy;
        }
        public void Notice(string msg,bool error){
            Label("Notice").Text=msg; Ink("Notice",error?"Error":"Sub");Ink("NoticeIcon",error?"Error":"Sub");
            Label("NoticeIcon").Text=error?"\uEA39":msg.Contains("加密")?"\uE72E":"\uE946";
        }
        internal void Load(){
            loading=true;
            var p=store.Data;key.Password=p.Key;auth.Password=p.Auth;
            Label("KeyHint").Text=String.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENAI_API_KEY"))?
                "粘贴 OpenAI API Key":"当前使用系统环境变量 OPENAI_API_KEY";
            model.Text=p.Model;auto.IsChecked=p.Auto;
            var items=new List<Book>{new Book()};
            if(p.BookId!="") items.Add(new Book{Id=p.BookId,Name=p.BookName});
            SetBooks(items,items.Count-1);
            mode.SelectedIndex=Array.IndexOf(modes,Appearance.Normalize(p.Theme));
            SetDirection(Direction.From(p));
            Appearance.Apply(p.Theme);
            Expand("AI",String.IsNullOrEmpty(p.EffectiveKey));Expand("EU",String.IsNullOrEmpty(p.Auth));
            Btn("Save").Content=store.IsNew?"保存并启用":"保存";
            Notice("凭据和待同步的单词在本机加密保存。",false);
            Get<ScrollViewer>("SettingsScroll").ScrollToTop();
            UpdateQueue();loading=false;SwitchLabel();Summarize();
        }
        public void Show(string reason){
            if(!Window.IsVisible){Load();Window.Show();}
            if(Window.WindowState==WindowState.Minimized) Window.WindowState=WindowState.Normal;
            Window.Activate();
            if(reason=="queue")Get<Border>("QueueRow").BringIntoView();
            if(reason=="openai"){Expand("AI",true,true);Notice("填写 OpenAI 密钥并保存，再划词翻译。",false); key.Focus();}
            if(reason=="eudic"){Expand("EU",true,true);Notice("填写欧路授权并保存，再点星标收藏。",false);auth.Focus();}
        }
        internal async Task Fetch(){
            CancelRefresh();
            var cts=refresh=new CancellationTokenSource();
            try{
                var value=TextRules.Auth(auth.Password);
                if(value.Length==0)throw new Problem("请先粘贴欧路个人授权");
                string chosen=(books.SelectedItem as Book??new Book()).Id;
                Btn("Fetch").IsEnabled=false; Btn("Fetch").Content="读取中…";
                var data=await api.Books(value,cts.Token);
                if(cts.IsCancellationRequested)return;
                SetBooks(data,Math.Max(0,data.FindIndex(x=>x.Id==chosen)));
                Notice("欧路授权有效，可以选择收藏分组。",false);
                books.IsDropDownOpen=data.Count>1;
            }catch(Exception e){if(!cts.IsCancellationRequested)Notice(Problem.Describe(e),true);}
            finally{if(refresh==cts){refresh=null; Btn("Fetch").IsEnabled=true;Btn("Fetch").Content="读取分组";}cts.Dispose();}
        }
        internal void Apply(){
            try{
                if(!CheckDirection())return;
                var pair=SelectedDirection;
                var old=store.Data;
                var value=key.Password.Trim();
                if(value!="" && (!Regex.IsMatch(value,@"\A[!-~]+\z")||value.StartsWith("NIS ")))throw new Problem("请检查 OpenAI 密钥，不能含空格或换行。");
                if(!Regex.IsMatch(model.Text.Trim(),@"\A[A-Za-z0-9._:-]+\z"))throw new Problem("请填写正确的 OpenAI 模型名称。");
                var token=TextRules.Auth(auth.Password);
                var selected=books.SelectedItem as Book??new Book();
                if(box.Busy)throw new Problem("正在提交生词，请完成后再保存。");
                bool changed=token!=old.Auth;
                if(changed && old.Queue.Count>0){
                    if(MessageBox.Show(Window,"还有 "+old.Queue.Count+" 个待同步词条。更换授权后它们将保留并改用新授权发送。请确认属于同一账号。","切换欧路授权",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                    selected=new Book();
                }
                var p=new Preferences {Key=value,Model=model.Text.Trim(),Auth=token,Auto=auto.IsChecked==true,Theme=modes[mode.SelectedIndex],
                    SourceLanguage=pair.Source.Code,TargetLanguage=pair.Target.Code,
                    BookId=selected.Id,BookName=selected.Name,Queue=old.Queue,Calls=old.Calls,PauseUntil=changed?0:old.PauseUntil};
                if(p.Auto&&String.IsNullOrEmpty(p.EffectiveKey))throw new Problem("启用自动翻译前，请先填写 OpenAI 密钥。");
                if(changed)foreach(var pending in p.Queue){pending.Blocked=false;pending.Due=0;pending.Error=null;pending.Tries=0;}
                store.Write(p);
                if(changed||old.BookId!=p.BookId)box.Reconfigured();
                Window.Hide(); Saved();box.Pump();
            }catch(Problem issue){Notice(issue.Message,true);}
            catch{Notice("保存失败，请检查本机用户目录的写入权限。",true);}
        }
    }
}
