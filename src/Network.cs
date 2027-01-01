using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Into {
    internal static class Json {
        public static string Encode(object data) { return new JavaScriptSerializer().Serialize(data); }
        public static T Decode<T>(string data) { return new JavaScriptSerializer().Deserialize<T>(data); }
        public static object Field(object item,string key) {
            var obj=item as Map; object val;
            return obj!=null && obj.TryGetValue(key,out val) ? val : null;
        }
        public static string Str(object item,string key) {
            return Convert.ToString(Field(item,key),CultureInfo.InvariantCulture) ?? "";
        }
        public static IEnumerable<object> Rows(object data) {
            var list=data as IList;
            if(list!=null) foreach(object v in list) yield return v;
            else if(data is Map) yield return data;
        }
    }
    internal sealed class Problem : Exception {
        public readonly int Status;
        public Problem(string message,int status=0):base(message) {Status=status;}
        public static string Describe(Exception error) {
            if(error is Problem) return error.Message;
            if(error is OperationCanceledException || error is TimeoutException) return "请求超时，请检查网络后重试";
            if(error is HttpRequestException || error is IOException || error is WebException) return "连接失败，请检查网络或系统代理";
            return "服务响应异常，请稍后重试";
        }
    }
    internal static class TextRules {
        public const int MaxLength=6000;
        public static string Clean(string s) {
            return (s??"").Replace("\0","").Replace("\u200b","").Replace("\u00ad","").Trim();
        }
        public static bool Private(string s) {
            return Regex.IsMatch(s,@"(?i)(?:\bsk-(?:proj-|svcacct-)?[a-z0-9_-]{14,}|\b(?:NIS|Bearer)\s+[\w.+/=-]{9,}|-----BEGIN [A-Z ]*PRIVATE KEY-----)");
        }
        public static string Term(string source) {
            if(String.IsNullOrWhiteSpace(source) || source.Length>100) return null;
            string s=source.Trim(' ','.',',','!','?',':',';','"','“','”','‘','’','(',')','[',']','。','，','！','？','（','）');
            s=Regex.Replace(s,@"[\t \u00a0]+"," ").Replace('’','\'');
            return s.Length<=80 && Regex.IsMatch(s,@"\A[A-Za-z][A-Za-z0-9]*(?:['-][A-Za-z0-9]+)*(?: [A-Za-z0-9]+(?:['-][A-Za-z0-9]+)*){0,4}\z") && !Private(s) ? s : null;
        }
        public static bool ToEnglish(string s) {
            if(Regex.IsMatch(s,@"[\u3040-\u30ff\u31f0-\u31ff\uff66-\uff9f\uac00-\ud7af]"))return false;
            return Regex.Matches(s,@"[\u3400-\u9fff]").Count*2 > Regex.Matches(s,@"[A-Za-z]").Count;
        }
        public static string Auth(string s) {
            s=(s??"").Trim();
            if(s.Length==0) return "";
            if(s.StartsWith("NIS ",StringComparison.OrdinalIgnoreCase)) s=s.Substring(4).Trim();
            if(!Regex.IsMatch(s,@"\A[!-~]{3,8192}\z") || s.StartsWith("sk-",StringComparison.OrdinalIgnoreCase))
                throw new Problem("请粘贴欧路个人授权页提供的 NIS 授权信息");
            return "NIS "+s;
        }
    }
    internal sealed class Book {
        public string Id="", Name="使用欧路默认分组";
        public override string ToString(){return Name;}
    }
    internal sealed class Api : IDisposable {
        readonly HttpClient http;
        const string Root="https://api.frdic.com/api/open/v1/studylist/";
        public Api(HttpMessageHandler handler=null) {
            http=new HttpClient(handler??new HttpClientHandler {
                AllowAutoRedirect=false, UseCookies=false,
                AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
            });
            http.Timeout=Timeout.InfiniteTimeSpan;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("IntoTranslate/1.3 (Windows)");
        }
        public void Dispose(){ http.Dispose(); }
        static HttpRequestMessage Request(string url,string authorization,object payload) {
            var req=new HttpRequestMessage(payload==null?HttpMethod.Get:HttpMethod.Post,url);
            req.Headers.TryAddWithoutValidation("Authorization",authorization);
            if(payload!=null) req.Content=new StringContent(Json.Encode(payload),Encoding.UTF8,"application/json");
            return req;
        }
        static void Ensure(HttpResponseMessage response,bool eu) {
            if(response.IsSuccessStatusCode) return;
            int status=(int)response.StatusCode;
            string message;
            if(status==401) message=eu?"欧路授权无效或过期，请更新授权":"OpenAI 密钥无效，请检查设置";
            else if(status==403) message=eu?"欧路暂时拒绝访问，请检查授权或稍后重试":"OpenAI 拒绝访问，请检查项目权限和网络";
            else if(status==429) message=eu?"欧路请求过多，已暂停自动重试":"OpenAI 限流或额度不足，请稍后重试或检查账单";
            else if(status==404 && !eu) message="找不到该模型，请检查名称和账号权限";
            else if(status==400 || status==422) message=eu?"欧路未接受请求，请检查生词本分组和单词":"请检查模型名称和请求参数";
            else message=(eu?"欧路":"OpenAI")+" 请求失败，请稍后重试";
            throw new Problem(message+" ("+status+")",status);
        }

        public async Task Translate(string text, string key,string model,Direction direction,Action<string> append,CancellationToken cancel) {
            if(String.IsNullOrWhiteSpace(key)) throw new Problem("请在设置中填写 OpenAI API Key");
            if(text.Length>TextRules.MaxLength || TextRules.Private(text)) throw new Problem("选区过长或可能含有密钥");
            string instruction=direction.Instruction(text);
            var payload=new Map{{"model",model},{"instructions",instruction},{"input",text},{"stream",true},{"store",false}};
            if(model=="gpt-6-luna") payload["reasoning"]=new {effort="none"};
            using(var timer=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using(var req=Request("https://api.openai.com/v1/responses","Bearer "+key,payload)) {
                timer.CancelAfter(TimeSpan.FromSeconds(90));
                var ct=timer.Token;
                using(var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                    Ensure(res,false);
                    using(var stream=await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using(ct.Register(delegate {stream.Dispose();}))
                    using(var reader=new StreamReader(stream,Encoding.UTF8)) {
                        string line; bool done=false; int chars=0;
                        while((line=await reader.ReadLineAsync().ConfigureAwait(false))!=null){
                            ct.ThrowIfCancellationRequested();
                            if(!line.StartsWith("data:",StringComparison.Ordinal))continue;
                            string body=line.Substring(5).Trim();
                            if(body=="[DONE]"){done=true;break;}
                            if(body.Length==0) continue;
                            var e=Json.Decode<Map>(body);
                            string kind=Json.Str(e,"type");
                            if(kind=="response.output_text.delta"){
                                string delta=Json.Str(e,"delta");
                                chars+=delta.Length;
                                if(chars>48000) throw new Problem("译文过长，请缩短选区");
                                append(delta);
                            } else if(kind=="response.completed"){done=true;break;}
                            else if(kind=="response.incomplete")throw new Problem("翻译未完成，请缩短选区再试");
                            else if(kind=="response.refusal.delta") throw new Problem("模型未能翻译此选区");
                            else if(kind=="error"||kind=="response.failed")throw new Problem("OpenAI 未能完成翻译，请检查模型和额度");
                        }
                        ct.ThrowIfCancellationRequested();
                        if(!done || chars==0)throw new Problem(chars==0?"没有收到译文，请重试":"翻译连接中断，请重试");
                    }
                }
            }
        }

        // All dictionary calls are made on the dispatcher so one limiter covers
        // book refreshes, preflight lookups, writes and retry reconciliation.
        public Action BeforeEudic=delegate{};
        async Task<Map> DictionaryCall(string path,string auth,object payload,CancellationToken ct,bool lookup=false) {
            BeforeEudic();
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
            using(var request=Request(Root+path, TextRules.Auth(auth),payload)){
                timeout.CancelAfter(18000);
                using(var res=await http.SendAsync(request,timeout.Token)){
                    if(lookup && res.StatusCode==HttpStatusCode.NotFound)return null;
                    string raw=await res.Content.ReadAsStringAsync();
                    if(lookup && (int)res.StatusCode==400 && Regex.IsMatch(raw,"未找到该单词|未收藏|单词不存在|生词本中不存在"))return null;
                    Ensure(res,true);
                    if(payload!=null && res.StatusCode!=HttpStatusCode.Created) throw new Problem("欧路回执待确认，将回查生词本");
                    if(payload!=null) return null;
                    if(lookup && (res.StatusCode==HttpStatusCode.NoContent || raw.Trim()=="null"))return null;
                    var value=Json.Decode<Map>(raw);
                    if(value==null || value.ContainsKey("error")) throw new Problem("欧路返回了无法识别的结果");
                    return value;
                }
            }
        }
        public async Task<List<Book>> Books(string auth,CancellationToken ct) {
            var response=await DictionaryCall("category?language=en",auth,null,ct);
            var books=new List<Book>{new Book()};
            if(!(Json.Field(response,"data") is IList)) throw new Problem("无法读取欧路分组");
            foreach(var row in Json.Rows(Json.Field(response,"data"))){
                string id=Json.Str(row,"id"), name=Json.Str(row,"name");
                if(id.Length==0)id=Json.Str(row,"category_id");
                if(name.Length>0 && Regex.IsMatch(id,@"^\d+$")) books.Add(new Book{Id=id,Name=name});
            }
            return books;
        }
        public async Task<bool> SaveTerm(string term,string bookId,string auth,CancellationToken ct) {
            if(term!=TextRules.Term(term) || String.IsNullOrEmpty(term)) throw new Problem("只支持英文单词或短语",400);
            var lookup=await DictionaryCall("word?language=en&word="+Uri.EscapeDataString(term),auth,null,ct,true);
            object existing=null;
            if(lookup!=null){
                object rows=lookup.ContainsKey("data") ? lookup["data"] : lookup;
                foreach(var row in Json.Rows(rows)){
                    if(String.Equals(Json.Str(row,"word"),term,StringComparison.OrdinalIgnoreCase))existing=row;
                }
                if(existing==null && !lookup.ContainsKey("data") && lookup.Count>0 &&
                    !Regex.IsMatch(Json.Str(lookup,"message"),"未找到|未收藏|不存在")) throw new Problem("欧路查词结果不明确，请检查授权",422);
            }
            ct.ThrowIfCancellationRequested();
            int star=0;
            if(existing!=null && !Int32.TryParse(Json.Str(existing,"star"),out star))
                throw new Problem("无法确认原星级，已保留原记录",422);
            if(star>0){
                if(bookId=="") return false;
                var groups=Json.Field(existing,"category_ids");
                foreach(object id in Json.Rows(groups)) if(Convert.ToString(id)==bookId) return false;
                if(groups is string && Array.IndexOf(((string)groups).Split(','),bookId)>=0)return false;
                // The bulk endpoint appends a group to an existing favorite.
                // Passing its existing spelling and star avoids resetting either.
                if(star>5)throw new Problem("欧路星级异常，已保留原记录",422);
                await DictionaryCall("words",auth,new {language="en",category_id=bookId,
                    items=new[]{new {word=Json.Str(existing,"word"),star=star}}},ct);
            } else {
                var data=new Map{{"language","en"},{"word",term},{"star",1}};
                if(!String.IsNullOrEmpty(bookId)) data["category_ids"]=new long[]{Int64.Parse(bookId,CultureInfo.InvariantCulture)};
                await DictionaryCall("word",auth,data,ct);
            }
            return true;
        }
    }
}
