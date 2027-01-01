using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Into {
    internal sealed class Pending {
        public string Word {get;set;}
        public string BookId {get;set;}
        public int Tries {get;set;}
        public long Due {get;set;}
        public string Error {get;set;}
        public bool Blocked {get;set;}
    }
    internal sealed class Preferences {
        public string Key {get;set;}
        public string Auth {get;set;}
        public string Model {get;set;}
        public string BookId {get;set;}
        public string BookName {get;set;}
        public bool Auto {get;set;}
        public string Theme {get;set;}
        public string SourceLanguage {get;set;}
        public string TargetLanguage {get;set;}
        public List<Pending> Queue {get;set;}
        public List<long> Calls {get;set;}
        public long PauseUntil {get;set;}
        public Preferences(){
            Key=Auth=BookId=""; Model="gpt-6-luna"; BookName=new Book().Name;Theme="System";
            SourceLanguage=Language.Auto.Code;TargetLanguage=Language.Smart.Code;
            Queue=new List<Pending>(); Calls=new List<long>();
        }
        [System.Web.Script.Serialization.ScriptIgnore]
        public string EffectiveKey {get {return String.IsNullOrWhiteSpace(Key)?(Environment.GetEnvironmentVariable("OPENAI_API_KEY")??"").Trim():Key;}}
    }
    internal sealed class Vault {
        readonly string file;
        public Preferences Data {get; private set;}
        public bool IsNew {get;private set;}
        // Kept solely for upgrading the pre-1.3 Windows client.
        internal const string LegacyFolder="ShiyiTranslate";
        public static Vault OpenProfile(string root,string previousLock=@"Local\Shiyi.Translator.Desktop.100") {
            if(String.IsNullOrEmpty(root))throw new DirectoryNotFoundException();
            string folder=Path.Combine(root,"IntoTranslate");
            string current=Path.Combine(folder,"profile.dat");
            string legacy=Path.Combine(root,LegacyFolder,"profile.dat");
            if(File.Exists(current)||!File.Exists(legacy))return new Vault(current);
            // Prevent the old app from saving while its profile is moving.
            bool available;
            using(var gate=new Mutex(false,previousLock,out available)){
                if(!available)throw new Problem("请先从系统托盘退出旧版划词程序，再启动 Into。");
                // Validate DPAPI and the profile structure before moving any bytes.
                var checkedVault=new Vault(legacy);
                if(checkedVault.IsNew)throw new FileNotFoundException();
                Directory.CreateDirectory(Path.GetDirectoryName(current));
                File.Move(legacy,current);
                return new Vault(current);
            }
        }
        public Vault(string path){
            file=path; IsNew=!File.Exists(path);
            if(IsNew) Data=new Preferences();
            else {
                byte[] plain=ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
                try {Data=Json.Decode<Preferences>(Encoding.UTF8.GetString(plain));}
                finally {Array.Clear(plain,0,plain.Length);}
                if(Data==null || Data.Queue==null || Data.Calls==null)throw new InvalidDataException();
            }
        }
        public void Write(Preferences p) {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var plain=Encoding.UTF8.GetBytes(Json.Encode(p));
            string tmp=file+".new";
            try{
                byte[] bytes=ProtectedData.Protect(plain,null,DataProtectionScope.CurrentUser);
                using(var stream=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)){
                    stream.Write(bytes,0,bytes.Length);
                    stream.Flush(true);
                }
                if(File.Exists(file)) File.Replace(tmp,file,null);
                else File.Move(tmp,file);
                Data=p; IsNew=false;
            } finally {Array.Clear(plain,0,plain.Length);}
        }
    }

    internal sealed class Outbox : IDisposable {
        readonly Vault vault;
        readonly Api api;
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        readonly HashSet<string> confirmed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Preferences P {get{return vault.Data;}}
        public bool Busy {get;private set;}
        public event Action Changed=delegate{};
        public string LastError="";
        public static long Now {get{return DateTime.UtcNow.Ticks/TimeSpan.TicksPerSecond;}}
        public Outbox(Vault vault,Api api){this.vault=vault; this.api=api; api.BeforeEudic=Reserve;}
        public void Dispose(){stop.Cancel();stop.Dispose();}
        void Reserve(){
            long t=Now;
            P.Calls.RemoveAll(n=>n<t-1802);
            if(P.PauseUntil>t)throw new Problem("欧路访问暂时受限，稍后再试",429);
            if(P.Calls.Count>=460 || P.Calls.Count(n=>n>=t-62)>=26)
                throw new Problem("正在控制欧路请求频率，稍后自动同步",425);
            P.Calls.Add(t);
            vault.Write(P);
        }
        public void Reconfigured(){confirmed.Clear();LastError=""; Changed();}
        public Pending Entry(string word){
            return P.Queue.FirstOrDefault(x=>x.BookId==P.BookId&&String.Equals(x.Word,word,StringComparison.OrdinalIgnoreCase));
        }
        public bool Confirmed(string word){return word!=null && confirmed.Contains(P.BookId+"\n"+word);}
        public void Mark(string word) {
            if(String.IsNullOrEmpty(P.Auth)) throw new Problem("请先填写欧路授权");
            if(word==null || word!=TextRules.Term(word)) throw new Problem("请选择英文单词或短语");
            if(Confirmed(word)) return;
            Pending existing=Entry(word);
            if(existing==null){
                var item=new Pending{Word=word,BookId=P.BookId};
                P.Queue.Add(item);
                try{vault.Write(P);}catch{P.Queue.Remove(item);throw new Problem("保存待同步记录失败，请检查磁盘");}
            }
            Changed(); Pump();
        }
        public void Retry(){
            if(P.PauseUntil>Now){LastError="欧路访问暂停中，请稍后重试";Changed();return;}
            foreach(var x in P.Queue) {x.Blocked=false;x.Due=0;x.Error=null;x.Tries=0;}
            LastError=""; Changed(); Pump();
        }
        public async void Pump(){
            if(Busy || stop.IsCancellationRequested || String.IsNullOrEmpty(P.Auth) || P.PauseUntil>Now) return;
            var item=P.Queue.FirstOrDefault(x=>!x.Blocked&&x.Due<=Now);
            if(item==null) return;
            Busy=true;
            try {
                await Send(item);
            }catch{LastError="无法保存同步状态，请检查本机存储";}
            finally{Busy=false;if(!stop.IsCancellationRequested)Changed();}
        }
        internal async Task Send(Pending item){
            var cancel=stop.Token;
            try{
                await api.SaveTerm(item.Word,item.BookId,P.Auth,cancel);
                if(cancel.IsCancellationRequested)return;
                confirmed.Add(item.BookId+"\n"+item.Word);
                P.Queue.Remove(item);
                LastError="";
            }catch(Exception e){
                if(cancel.IsCancellationRequested)return;
                var error=e as Problem;
                int code=error==null?0:error.Status;
                item.Error=LastError=Problem.Describe(e);
                item.Tries++;
                item.Due=Now+Math.Min(900,5L<<Math.Min(8,item.Tries));
                if(code==401||code==403||code==429){
                    if(code!=401) P.PauseUntil=Now+3600;
                    foreach(var x in P.Queue){
                        x.Blocked=code==401;x.Error=item.Error;
                        if(code!=401)x.Due=P.PauseUntil;
                    }
                }else if(code==425) item.Due=Now+65;
                else if((code>=400&&code<500&&code!=408) || item.Tries>=12) item.Blocked=true;
            }
            vault.Write(P);
        }
    }
}
