using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Into {
    internal sealed class Fake : HttpMessageHandler {
        public int get,post,open;
        public bool drop,fail,offline,slow,invalid;
        public readonly Dictionary<string,object> words=new Dictionary<string,object>();
        public string lastPayload="",instructions="",input="";
        static HttpResponseMessage Reply(int status,string data) {
            return new HttpResponseMessage((HttpStatusCode)status){Content=new StringContent(data,Encoding.UTF8,"application/json")};
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
            string body=r.Content==null?"":await r.Content.ReadAsStringAsync();
            string auth=r.Headers.GetValues("Authorization").Single();
            if(r.RequestUri.Host=="api.openai.com"){
                open++;
                var request=Json.Decode<Map>(body);
                instructions=Json.Str(request,"instructions");
                input=Json.Str(request,"input");
                if(auth!="Bearer sk-test-token"||r.RequestUri.AbsolutePath!="/v1/responses"||!(bool)request["stream"]||(bool)request["store"]||body.Contains("NIS "))throw new Exception("Bad request");
                if(slow)await Task.Delay(5000,ct);
                if(fail)return Reply(401,"{\"error\":\"redacted\"}");
                string data="data: {\"type\":\"response.created\"}\n\n"+
                  "data: {\"type\":\"response.output_text.delta\",\"delta\":\"消\"}\n\n"+
                  "data: {\"type\":\"response.output_text.delta\",\"delta\":\"融实验\"}\n\n"+
                  "data: {\"type\":\"response.completed\"}\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(data,Encoding.UTF8,"text/event-stream")};
            }
            if(r.RequestUri.Host!="api.frdic.com"||auth!="NIS exampleToken"||body.Contains("sk-"))throw new Exception("wrong authorization");
            if(invalid)return Reply(401,"{}");
            if(offline)throw new HttpRequestException();
            if(r.RequestUri.AbsolutePath.EndsWith("/category"))return Reply(200,"{\"data\":[{\"id\":19,\"name\":\"Papers\"}]}");
            if(r.Method==HttpMethod.Get) {
                get++;
                var name=Uri.UnescapeDataString(r.RequestUri.Query.Split('=').Last());
                return words.ContainsKey(name)?Reply(200,Json.Encode(words[name])):Reply(200,"{\"data\":[]}");
            }
            lastPayload=body;post++;
            var json=Json.Decode<Map>(body);
            var term=Json.Str(json,"word");
            if(term!="")words[term]=new{word=term,star=1,category_ids=new[]{19}};
            if(drop)throw new HttpRequestException();
            return Reply(201,"{\"message\":\"ok\"}");
        }
    }
    internal class Checks {
        static int count;
        static string dir;
        static void Check(bool ok,string name){
            if(!ok)throw new Exception(name);
            Console.WriteLine("PASS "+name);count++;
        }
        static async Task Idle(Outbox box){
            for(int i=0;i<120 && box.Busy;i++)await Task.Delay(15);
            if(box.Busy)throw new Exception("Outbox timeout");
        }
        static void Snapshot(Window window,string name,double scale=1){
            window.UpdateLayout();
            var view=(FrameworkElement)window.Content;
            var target=new RenderTargetBitmap((int)Math.Ceiling(view.RenderSize.Width*scale),(int)Math.Ceiling(view.RenderSize.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            target.Render(view);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(target));
            using(var stream=File.Create(Path.Combine(dir,name+".png")))png.Save(stream);
        }
        static void CheckUpgrade(){
            string root=Path.Combine(dir,"user");
            string legacy=Path.Combine(root,Vault.LegacyFolder,"profile.dat");
            string current=Path.Combine(root,"IntoTranslate","profile.dat");
            string oldLock=@"Local\Into.Tests."+Guid.NewGuid().ToString("N");
            Check(Vault.OpenProfile(root,oldLock).IsNew&&!File.Exists(current),"clean installation");
            var prefs=new Preferences{Key="test-only",Auth="NIS mock",Model="sample-model",Auto=true,
                Theme="Dark",SourceLanguage="de",TargetLanguage="ja",BookId="42",BookName="Test",PauseUntil=123L};
            prefs.Queue.Add(new Pending{Word="sample",BookId="42",Tries=1,Blocked=true});
            prefs.Calls.Add(456L);
            new Vault(legacy).Write(prefs);
            byte[] before=File.ReadAllBytes(legacy);
            bool blocked=false;
            using(var busy=new Mutex(false,oldLock)){
                try{Vault.OpenProfile(root,oldLock);}catch(Problem){blocked=true;}
            }
            Check(blocked&&File.Exists(legacy)&&!File.Exists(current),"old client blocks profile transfer");
            var v=Vault.OpenProfile(root,oldLock);
            var p=v.Data;
            Check(!v.IsNew&&!File.Exists(legacy)&&File.ReadAllBytes(current).SequenceEqual(before),
                "encrypted upgrade is byte-for-byte identical");
            Check(p.Key==prefs.Key&&p.Auth==prefs.Auth&&p.Model==prefs.Model&&p.Theme=="Dark"&&p.Auto&&p.BookId=="42"&&
                  p.SourceLanguage=="de"&&p.TargetLanguage=="ja"&&p.Queue.Single().Blocked&&p.Queue.Single().Word=="sample"&&
                  p.Calls.Single()==456L&&p.PauseUntil==123L,"upgrade retains credentials, languages, pending words and counters");
            p.Model="new-setting";v.Write(p);new Vault(legacy).Write(prefs);
            Check(Vault.OpenProfile(root,oldLock).Data.Model=="new-setting","current profile takes precedence and is writable");
            var broken=Path.Combine(dir,"bad");
            string corrupt=Path.Combine(broken,Vault.LegacyFolder,"profile.dat");
            Directory.CreateDirectory(Path.GetDirectoryName(corrupt));File.WriteAllText(corrupt,"invalid");
            bool refused=false;
            try{Vault.OpenProfile(broken,oldLock);}catch(System.Security.Cryptography.CryptographicException){refused=true;}
            Check(refused&&File.ReadAllText(corrupt)=="invalid"&&!File.Exists(Path.Combine(broken,"IntoTranslate","profile.dat")),
                "unreadable legacy profile stays in place");
        }
        static async Task Test(){
            Appearance.Snapshot=true;
            CheckUpgrade();
            using(var icon=View.TrayIcon())Check(icon.Handle!=IntPtr.Zero&&icon.Width>=16,"Into tray icon embedded and loadable");
            Check(TextRules.Term(" '") == null && TextRules.Term(" ablation. ")=="ablation" && TextRules.Term("in-context learning")=="in-context learning" && TextRules.Term("第一章")==null && TextRules.Term("This selection contains many more than five words.")==null,"word / phrase validation");
            Check(TextRules.Private("sk-proj-test-test-not-a-real-secret") && TextRules.Private("NIS sample_token_123") && !TextRules.Private("classification"), "sensitive-looking tokens");
            Check(TextRules.ToEnglish("数据集")&&!TextRules.ToEnglish("dataset"),"language direction");
            var legacy=Direction.From(Json.Decode<Preferences>("{\"BookId\":\"19\",\"Theme\":\"Dark\"}"));
            Check(legacy.Source==Language.Auto&&legacy.Target==Language.Smart&&
                legacy.Resolve("数据集").Target==Language.English&&legacy.Resolve("dataset").Target==Language.Chinese&&
                legacy.Resolve("研究の結果").Target==Language.Chinese,"older profiles keep smart translation and handle kana");
            Check(Language.All.Length==20 && Language.All.Select(l=>l.Code).Distinct().Count()==Language.All.Length &&
                Language.All.All(l=>l.Sample.Length>0&&new Direction(Language.Auto,l).Resolve("示例").Target==l),
                "all twenty explicit output choices override smart mode");
            var unknown=Direction.From(new Preferences {SourceLanguage="unknown",TargetLanguage="unsupported"});
            Check(unknown.Source==Language.Auto&&unknown.Target==Language.Smart,"invalid codes fall back safely");
            var path=Path.Combine(dir,"test.dat");
            var db=new Vault(path);
            var service=new Fake();
            using(var api=new Api(service))
            using(var q=new Outbox(db,api)){
                var settings=new Settings(db,q,api);
                var floating=new Floating(db,q,api);
                var mark=settings.Get<TextBlock>("Wordmark");
                Check(settings.Window.Title=="Into Translate · 设置","Into settings title");
                Check(floating.Window.Title=="Into"&&floating.Get<Image>("Logo").Source!=null,"Into popup title and icon");
                settings.Window.Opacity=0; settings.Window.ShowActivated=false; settings.Window.ShowInTaskbar=false;
                settings.Window.IsHitTestVisible=false;
                floating.Window.Opacity=0;
                floating.Window.IsHitTestVisible=false;
                settings.Load();settings.Window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Snapshot(settings.Window,"settings");
                Check(String.Concat(mark.Inlines.OfType<System.Windows.Documents.Run>().Select(run=>run.Text))=="Into Translate","Into title bar wordmark");
                settings.Get<PasswordBox>("Auth").Password="NIS exampleToken";
                settings.Get<PasswordBox>("ApiKey").Password="sk-test-token";
                await settings.Fetch();
                var selection=settings.Get<ComboBox>("Books");
                selection.IsDropDownOpen=false;
                Check(selection.Items.Count==2,"read books");
                selection.SelectedIndex=1;
                Snapshot(settings.Window,"filled");
                Check(settings.Get<TextBlock>("AuthHint").Visibility==Visibility.Collapsed,"masked fields");
                settings.Apply();
                var saved=new Vault(path).Data;
                settings.Load();settings.Window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var mode=settings.Get<ComboBox>("Mode");
                var src=settings.Get<ComboBox>("SourceLanguage");
                var dst=settings.Get<ComboBox>("TargetLanguage");
                mode.SelectedIndex=1;
                Snapshot(settings.Window,"light");
                mode.SelectedIndex=2;
                Snapshot(settings.Window,"dark");
                Snapshot(settings.Window,"dark150",1.5);
                Check(Appearance.Dark||Appearance.Contrast,"dark mode applies immediately");
                Check(src.Items.Count==21 && dst.Items.Count==21 && src.SelectedItem==Language.Auto &&
                      dst.SelectedItem==Language.Smart,"language choices and defaults");
                src.SelectedItem=Language.English;
                Check(dst.SelectedItem==Language.Chinese&&settings.Get<Button>("SwapLanguages").IsVisible,
                      "fixed source resolves smart target");
                dst.SelectedItem=Language.Find("ja",null);
                Snapshot(settings.Window,"pair");
                settings.Get<Button>("SwapLanguages").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(settings.SelectedDirection.Source.Code=="ja"&&settings.SelectedDirection.Target.Code=="en","swap source and target");
                dst.SelectedItem=Language.Smart;
                Check(src.SelectedItem==Language.Auto,"smart mode restores auto source");
                dst.SelectedItem=Language.Find("fr",null);
                settings.Window.Hide();
                Check(Appearance.Mode=="System","cancel restores saved theme");
                settings.Load();settings.Window.Show();
                Check(dst.SelectedItem==Language.Smart&&src.SelectedItem==Language.Auto,"cancel discards unsaved language");
                Check(settings.Get<Border>("AIOptions").Visibility==Visibility.Collapsed&&
                      settings.Get<Border>("EUOptions").Visibility==Visibility.Collapsed,"configured secrets collapsed");
                mode.SelectedIndex=1;
                src.SelectedItem=Language.Chinese;dst.SelectedItem=Language.Chinese;
                settings.Apply();
                Check(settings.Window.IsVisible&&settings.Get<TextBlock>("LanguageHint").Text.Contains("不同")&&
                      new Vault(path).Data.TargetLanguage=="smart","invalid pair stays editable and leaves profile unchanged");
                dst.SelectedItem=Language.Find("ja",null);
                settings.Apply();settings.Load();
                var savedLanguages=new Vault(path).Data;
                Check(savedLanguages.SourceLanguage=="zh-Hans"&&savedLanguages.TargetLanguage=="ja"&&
                      settings.SelectedDirection.Target.Code=="ja"&&savedLanguages.BookId=="19"&&
                      savedLanguages.Key==saved.Key&&savedLanguages.Auth==saved.Auth,"language round trip retains credentials and book");
                settings.Window.Show();dst.SelectedItem=Language.Smart;settings.Apply();settings.Load();
                Check(new Vault(path).Data.Theme=="Light"&&mode.SelectedIndex==1,"saved theme round trip");
                settings.Window.Show();
                settings.Expand("EU",true,true);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(settings.Get<ComboBox>("Books").IsVisible&&settings.Get<PasswordBox>("Auth").IsVisible,"expand service settings");
                settings.Window.Height=460;
                settings.Get<ScrollViewer>("SettingsScroll").ScrollToEnd();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Snapshot(settings.Window,"compact");
                Check(settings.Get<ScrollViewer>("SettingsScroll").ScrollableHeight>0&&settings.Get<Button>("Save").IsVisible,"short work area keeps footer");
                settings.Window.Hide();
                var menu=new TrayMenu();
                Check(menu.Get<TextBlock>("SettingsCaption").Text=="Into 设置"&&menu.Get<TextBlock>("QuitCaption").Text=="退出 Into",
                      "Into tray menu labels");
                menu.Window.Opacity=0;menu.Window.IsHitTestVisible=false;menu.Window.ShowActivated=false;
                menu.SetState(false,true,2);
                menu.Window.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Appearance.Apply("Light");Snapshot(menu.Window,"tray");
                Check(menu.Get<Button>("Sync").IsEnabled&&menu.Get<TextBlock>("SyncCaption").Text.Contains("2")&&
                      menu.Get<TextBlock>("PauseCaption").Text=="暂停自动取词","tray menu shows pending count and active state");
                menu.SetState(true,true,0);
                Appearance.Apply("Dark");Snapshot(menu.Window,"trayDark");
                Check(!menu.Get<Button>("Sync").IsEnabled&&menu.Get<TextBlock>("PauseCaption").Text=="恢复自动取词","tray menu reflects paused state and empty queue");
                string command="";
                menu.Chosen+=action=>command=action;
                menu.Get<Button>("Settings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(command=="Settings"&&!menu.Window.IsVisible,"tray command closes menu and opens settings");
                menu.Window.Close();Appearance.Apply("Light");
                Check(saved.Key=="sk-test-token"&&saved.BookId=="19"&&saved.Auth=="NIS exampleToken"&&!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("exampleToken"),"DPAPI vault round trip and settings");
                IntPtr initial=Win.GetForegroundWindow();
                var p=new Pixel(450,400);
                floating.Show(legacy.Example,p,false,true);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Snapshot(floating.Window,"tools");
                Appearance.Apply("Dark");Snapshot(floating.Window,"toolsDark");
                Check(((SolidColorBrush)floating.Get<TextBlock>("SmallStar").Foreground).Color==
                    ((SolidColorBrush)Application.Current.Resources["Ink"]).Color,"open toolbar follows theme changes");
                Appearance.Apply("Light");
                Check(Win.GetForegroundWindow()==initial && (Win.GetStyle(floating.Handle,-20).ToInt64()&0x08000000)!=0,"show without activating");
                using(var gestures=new Gestures(floating.Handle)){
                    gestures.Paused=true;
                    Check(gestures.Watching,"register and release mouse listener");
                    Console.WriteLine("Hotkeys available: selection="+gestures.Hotkey+" clipboard="+gestures.ClipboardHotkey);
                }
                await floating.Translate();floating.Mark();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Snapshot(floating.Window,"example");
                Appearance.Apply("Dark");Snapshot(floating.Window,"exampleDark");
                Snapshot(floating.Window,"example200",2);
                Appearance.Apply("Light");
                var sample=new Direction(Language.English,Language.Find("ja",null));
                floating.Show(sample.Example,p,false,true,sample);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Snapshot(floating.Window,"toolsJa");
                await floating.Translate();
                Check(floating.Get<TextBlock>("TranslateLabel").Text=="译为日语"&&
                      floating.Get<TextBlock>("Language").Text==sample.Caption&&
                      floating.Get<TextBlock>("Result").Text=="機械学習","preview uses unsaved pair and local sample");
                Snapshot(floating.Window,"exampleJa");
                Check(service.post+service.get+service.open==0,"offline preview sends nothing");
                floating.Show("ablation",p,false);
                Check(service.open==0,"manual mode does not send");
                await floating.Translate();
                Check(floating.Get<TextBlock>("Result").Text=="消融实验"&&service.open==1,"OpenAI SSE text deltas");
                Check(service.instructions.Contains("目标语言为简体中文")&&service.instructions.Contains("词性")&&
                      service.input=="ablation","default English term request retains dictionary format");
                floating.Mark();floating.Mark();await Idle(q);
                Check(service.post==1 && q.Confirmed("ablation") && service.lastPayload.Contains("\"category_ids\":[19]"),"one click / duplicate and correct group");
                Snapshot(floating.Window,"result");
                service.words["residual"]=new {data=new[]{new {word="residual",star=4,category_ids=new[]{19}}}};
                q.Mark("residual");await Idle(q); Check(service.post==1&&q.Confirmed("residual"),"existing word left unchanged");
                service.words["decoder"]=new{word="decoder",star=5,category_ids=new[]{20}};
                q.Mark("decoder");await Idle(q);Check(service.post==2 && service.lastPayload.Contains("\"star\":5")&&service.lastPayload.Contains("\"category_id\":\"19\""),"append group and preserve old star");
                service.drop=true;
                q.Mark("gradient");await Idle(q);int before=service.post;
                Check(new Vault(path).Data.Queue.Single().Word=="gradient","lost acknowledgement persisted");
                service.drop=false;
                q.Retry();await Idle(q);
                Check(q.Confirmed("gradient") && db.Data.Queue.Count==0 && service.post==before,"reconciliation without second POST");
                service.offline=true;
                q.Mark("layer");q.Mark("layer");await Idle(q);
                Check(new Vault(path).Data.Queue.Count==1&&q.Entry("layer").Due>Outbox.Now,"offline queue survives restart");
                service.offline=false; q.Retry();await Idle(q);
                Check(q.Confirmed("layer")&&db.Data.Queue.Count==0,"queue retry");
                service.invalid=true;q.Mark("logit");await Idle(q);
                Check(q.Entry("logit").Blocked,"invalid authorization stops retry");
                service.invalid=false;q.Retry();await Idle(q);
                db.Data.BookId="";
                q.Mark("entropy");await Idle(q);
                Check(q.Confirmed("entropy") && !service.lastPayload.Contains("category_ids"),"default Eudic group");
                floating.Show("A very long selection spanning several different words",p,false);
                Check(floating.Get<Button>("QuickMark").Visibility==Visibility.Collapsed,"no whole sentence bookmark");
                floating.Show("ablation",p,false);
                service.slow=true;
                var earlier=floating.Translate();
                floating.Show("gradient",p,false);
                service.slow=false;
                await earlier;await floating.Translate();
                Check(floating.Get<TextBlock>("Original").Text=="gradient"&&floating.Get<TextBlock>("Result").Text=="消融实验","reselect cancels stale request");
                floating.Show("研究方法",p,false);await floating.Translate();
                Check(service.instructions.Contains("目标语言为英语")&&service.input=="研究方法","Chinese to English request");
                db.Data.SourceLanguage="fr";db.Data.TargetLanguage="ja";
                floating.Show("bonjour",p,false);await floating.Translate();
                Check(service.instructions.Contains("原文语言为法语")&&service.instructions.Contains("目标语言为日语")&&
                    !service.instructions.Contains("英文单词")&&floating.Get<TextBlock>("Language").Text.Contains("法语")&&
                    floating.Get<Button>("QuickMark").Visibility==Visibility.Collapsed&&
                    floating.Get<Button>("Mark").Visibility==Visibility.Collapsed,"French to Japanese request and English book guard");
                db.Data.SourceLanguage="auto";db.Data.TargetLanguage="zh-Hant";
                floating.Show("机器学习",p,false);await floating.Translate();await floating.Translate();
                Check(service.instructions.Contains("自动识别原文语言")&&service.instructions.Contains("目标语言为繁体中文")&&
                      service.input=="机器学习","fixed target overrides smart mode on retry");
                db.Data.TargetLanguage="ar";
                floating.Show("hello",p,true);
                for(int i=0;i<70&&floating.Get<Button>("Retry").IsEnabled==false;i++)await Task.Delay(15);
                Check(service.instructions.Contains("目标语言为阿拉伯语")&&
                      floating.Get<TextBlock>("Result").FlowDirection==FlowDirection.RightToLeft,
                      "immediate translation uses saved language and RTL direction");
                db.Data.TargetLanguage="smart";
                floating.Show("gradient",p,false);
                service.fail=true;
                await floating.Translate();
                Snapshot(floating.Window,"error");
                Check(floating.Get<TextBlock>("Status").Text.Contains("401"),"API error in card");
                db.Data.Calls=Enumerable.Repeat(Outbox.Now,26).ToList();
                q.Mark("softmax");await Idle(q);Check(q.Entry("softmax")!=null&&q.Entry("softmax").Due>Outbox.Now,"rate budget");
                floating.Hide();settings.Closing=true;settings.Window.Close();floating.Window.Close();
            }
            await FixtureTest();
        }
        static async Task FixtureTest(){
            var opts=new ProcessStartInfo(AssemblyPath(),"test-window"){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardInput=true};
            using(var child=Process.Start(opts)){
                var line=await child.StandardOutput.ReadLineAsync();
                var hwnd=new IntPtr(long.Parse(line));
                try{
                    bool ok=await Task.Run(delegate{
                        var root=AutomationElement.FromHandle(hwnd);
                        if(root.Current.ProcessId!=child.Id)return false;
                        var elt=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"term"));
                        var password=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"protected"));
                        var blank=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"blank"));
                        return Selection.ReadControl(elt,new Pixel(),false)=="ablation" &&
                            Selection.ReadControl(password,new Pixel(),false)==null&&Selection.ReadControl(blank,new Pixel(),false)==null;
                    });
                    Check(ok,"cross-process UIA, password and empty guard");
                }finally{if(!child.HasExited){child.StandardInput.WriteLine("stop");child.WaitForExit(2000);}}
            }
        }
        static string AssemblyPath(){return typeof(Checks).Assembly.Location;}
        static void Fixture(){
            var win=new Window {Width=350,Height=150,ShowInTaskbar=false,ShowActivated=false,Opacity=0,AllowsTransparency=true,WindowStyle=WindowStyle.None,IsHitTestVisible=false};
            var children=new StackPanel();win.Content=children;
            var box=new TextBox {Text="An ablation study."};
            var blank=new TextBox {Text="unselected"};
            var secret=new PasswordBox();
            AutomationProperties.SetAutomationId(box,"term");AutomationProperties.SetAutomationId(secret,"protected");AutomationProperties.SetAutomationId(blank,"blank");
            children.Children.Add(box);children.Children.Add(secret);children.Children.Add(blank);
            var app=new Application();
            win.ContentRendered+=(s,e)=>{
                box.Select(3,8);
                Console.WriteLine(new WindowInteropHelper(win).Handle.ToInt64());Console.Out.Flush();
                Task.Run(delegate{Console.ReadLine();app.Dispatcher.BeginInvoke(new Action(win.Close));});
            };
            var timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(10)};
            timer.Tick+=(s,e)=>win.Close();timer.Start();
            app.Run(win);
        }
        [STAThread]
        static int Main(string[] args){
            if(args.Length>0 && args[0]=="test-window"){Fixture();return 0;}
            dir=Path.Combine(Path.GetDirectoryName(AssemblyPath()),"verify-"+DateTime.Now.ToString("HHmmssfff"));
            Directory.CreateDirectory(dir);Console.WriteLine(dir);
            int code=1;
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.Startup+=async (s,e)=>{
                try{await Test(); Console.WriteLine(count+" checks passed");code=0;}
                catch(Exception ex){Console.Error.WriteLine(ex);}
                app.Shutdown();
            };
            app.Run();return code;
        }
    }
}
