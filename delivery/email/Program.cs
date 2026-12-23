using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using XLedger.Output;

namespace XLedger.Mail {
    // A draft is a local, portable message with attachment bytes frozen at creation.
    public sealed class FrozenAttachment {
        public string name { get; set; }
        public string bytes_base64 { get; set; }
        public string sha256 { get; set; }
    }
    public sealed class Draft {
        public int schema_version { get; set; }
        public string subject { get; set; }
        public string body { get; set; }
        public string html_body { get; set; }
        public string dataset_id { get; set; }
        public string from_date { get; set; }
        public string to_date { get; set; }
        public bool? complete { get; set; }
        public FrozenAttachment[] attachments { get; set; }
        public string eml_sha256 { get; set; }
    }
    public sealed class Profile {
        public string mode { get; set; }
        public string from { get; set; }
        public string[] to { get; set; }
        public string pickup_directory { get; set; }
        public string state_directory { get; set; }
        public string host { get; set; }
        public int port { get; set; }
        public string username { get; set; }
        public string password_env { get; set; }
        public string tls { get; set; }
        public string auth { get; set; }
        [ScriptIgnore] public MailAccount account { get; set; }
    }
    internal static partial class Program {
        const int Schema=1, MaxAttachment=8*1024*1024, MaxDraft=16*1024*1024, MaxBody=1024*1024;
        static UTF8Encoding Utf8=new UTF8Encoding(false,true);
        static JavaScriptSerializer JsonSerializer() {
            return new JavaScriptSerializer{MaxJsonLength=MaxDraft,RecursionLimit=40};
        }
        static string Sha(byte[] bytes) {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        static string ReadSmall(string path,int limit) {
            using(var f=new FileStream(Path.GetFullPath(path),FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(f.Length>limit)throw new ArgumentException("Input exceeds size limit.");
                using(var r=new StreamReader(f,Utf8,true))return r.ReadToEnd();
            }
        }
        static byte[] BytesSmall(string path,int limit) {
            using(var f=new FileStream(Path.GetFullPath(path),FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(f.Length>limit)throw new ArgumentException("Attachment exceeds size limit.");
                byte[] bytes=new byte[(int)f.Length];int offset=0;
                while(offset<bytes.Length){int n=f.Read(bytes,offset,bytes.Length-offset);if(n==0)throw new EndOfStreamException();offset+=n;}
                return bytes;
            }
        }
        static void WriteText(string path,string text) {
            OutputData.WriteAtomic(path,s=>{byte[] b=Utf8.GetBytes(text);s.Write(b,0,b.Length);});
        }
        static string SingleLine(string s,string field,int max) {
            if(String.IsNullOrWhiteSpace(s)||s.Length>max||s.Any(Char.IsControl))throw new ArgumentException("Invalid "+field+".");
            return s;
        }
        static string SafeName(string s) {
            SingleLine(s,"attachment filename",180);
            if(s=="."||s==".."||s.IndexOfAny(new[]{'/','\\',':','"','<','>','|','?','*'})>=0)throw new ArgumentException("Invalid attachment filename.");
            return s;
        }
        static string Address(string s) {
            SingleLine(s,"mail address",254);
            var a=new MailAddress(s);
            if(!String.Equals(a.Address,s,StringComparison.OrdinalIgnoreCase)||!String.IsNullOrEmpty(a.DisplayName))throw new ArgumentException("Use a bare mailbox address.");
            return a.Address;
        }
        sealed class Args {
            readonly Dictionary<string,List<string>> map=new Dictionary<string,List<string>>(StringComparer.Ordinal);
            public Args(string[] argv,int skip) {
                for(int i=skip;i<argv.Length;i++){
                    string k=argv[i];if(!k.StartsWith("--",StringComparison.Ordinal))throw new ArgumentException("Unexpected argument.");
                    string v="true";if(k!="--confirm"&&k!="--allow-partial"&&k!="--save-unverified"&&k!="--default"){
                        if(i+1>=argv.Length||argv[i+1].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException("Missing option value: "+k);
                        v=argv[++i];
                    }
                    List<string> x;
                    if(!map.TryGetValue(k,out x)){x=new List<string>();map.Add(k,x);}
                    else if(k!="--attach"&&k!="--to")throw new ArgumentException("Repeated option: "+k);
                    x.Add(v);
                }
            }
            public void Only(params string[] keys){foreach(string k in map.Keys)if(!keys.Contains(k))throw new ArgumentException("Unexpected option: "+k);}
            public string Get(string k){List<string> a;return map.TryGetValue(k,out a)?a[0]:null;}
            public string Required(string k){string v=Get(k);if(String.IsNullOrWhiteSpace(v))throw new ArgumentException("Required: "+k);return v;}
            public bool Has(string k){return map.ContainsKey(k);}
            public List<string> Many(string k){List<string> a;return map.TryGetValue(k,out a)?a:new List<string>();}
        }
        static void ValidateDraft(Draft d) {
            if(d==null||d.schema_version!=Schema||d.attachments==null)throw new ArgumentException("Unsupported draft format.");
            SingleLine(d.subject,"subject",500);
            if(d.body==null||Utf8.GetByteCount(d.body)>MaxBody)throw new ArgumentException("Invalid or oversized body.");
            ValidateText(d.body);
            if(d.html_body!=null){if(Utf8.GetByteCount(d.html_body)>MaxBody)throw new ArgumentException("HTML exceeds size limit."); SafeHtml(d.html_body); }
            if(d.attachments.Length>20)throw new ArgumentException("Too many attachments.");
            long sum=0;var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var a in d.attachments){
                if(a==null||!names.Add(SafeName(a.name))||a.bytes_base64==null||a.bytes_base64.Length>(MaxAttachment*4/3+8))throw new ArgumentException("Invalid attachment.");
                byte[] bytes=Convert.FromBase64String(a.bytes_base64);
                sum+=bytes.Length;if(sum>MaxAttachment||Sha(bytes)!=a.sha256)throw new ArgumentException("Attachment size or checksum mismatch.");
            }
        }
        static string DraftDigest(Draft d) {
            var canonical=new{d.schema_version,d.subject,d.body,d.dataset_id,d.from_date,d.to_date,d.complete,attachments=d.attachments.Select(x=>new{x.name,x.sha256}).ToArray()};
            return Sha(Utf8.GetBytes(JsonSerializer().Serialize(canonical)+(d.html_body==null?"":"\nHTML\n"+d.html_body)));
        }
        static string DraftPath(string requested) {
            return requested.EndsWith(".eml",StringComparison.OrdinalIgnoreCase)?requested+".draft.json":requested;
        }
        static Draft LoadDraft(string path) {
            var d=JsonSerializer().Deserialize<Draft>(ReadSmall(DraftPath(path),MaxDraft));
            ValidateDraft(d);
            if(path.EndsWith(".eml",StringComparison.OrdinalIgnoreCase)&&
                (!File.Exists(path)||String.IsNullOrEmpty(d.eml_sha256)||!String.Equals(OutputData.HashFile(path),d.eml_sha256,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("EML and its draft metadata differ. Regenerate the draft.");
            if(path.EndsWith(".eml",StringComparison.OrdinalIgnoreCase)) {
                string mime=ReadSmall(path,MaxDraft),header=mime.Split(new[]{"\r\n\r\n","\n\n"},2,StringSplitOptions.None)[0];
                if(!System.Text.RegularExpressions.Regex.IsMatch(header,@"(?im)^X-XLedger:[ \t]*"+DraftDigest(d)+@"[ \t]*\r?$"))throw new ArgumentException("Draft metadata no longer matches the EML.");
            }
            return d;
        }
        static string ResolveLocal(string path,string relativeTo) {
            if(String.IsNullOrWhiteSpace(path))throw new ArgumentException("Missing local directory.");
            return Path.GetFullPath(Path.IsPathRooted(path)?path:Path.Combine(relativeTo,path));
        }
        static Profile LoadProfile(string path) {
            string full=Path.GetFullPath(path),folder=Path.GetDirectoryName(full);
            var p=JsonSerializer().Deserialize<Profile>(ReadSmall(full,65536));
            if(p==null)throw new ArgumentException("Invalid mail profile.");
            p.from=Address(p.from);
            if(p.to==null||p.to.Length==0||p.to.Length>20)throw new ArgumentException("Profile requires explicit recipients.");
            p.to=p.to.Select(Address).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
            p.state_directory=ResolveLocal(p.state_directory??".xledger-mail-state",folder);
            if(p.mode=="pickup")p.pickup_directory=ResolveLocal(p.pickup_directory,folder);
            else if(p.mode=="smtp"){
                SingleLine(p.host,"SMTP host",253);
                if(Uri.CheckHostName(p.host)==UriHostNameType.Unknown||p.port<1||p.port>65535)throw new ArgumentException("Invalid SMTP endpoint.");
                p.tls="starttls";p.auth=p.username==null?"none":"password";
                if(String.IsNullOrWhiteSpace(p.username)!=String.IsNullOrWhiteSpace(p.password_env))throw new ArgumentException("SMTP username and password_env must be set together.");
                if(p.password_env!=null&&!System.Text.RegularExpressions.Regex.IsMatch(p.password_env,@"^[A-Za-z_][A-Za-z0-9_]*$"))throw new ArgumentException("Invalid password_env variable name.");
            }else throw new ArgumentException("Mail profile mode must be pickup or smtp.");
            return p;
        }
        static MailMessage Message(Draft d,Profile p) {
            var m=new MailMessage();
            try{
                m.From=new MailAddress(p.from);
                foreach(string to in p.to)m.To.Add(to);
                m.Subject=d.subject;m.SubjectEncoding=Utf8;m.Body=d.body;m.BodyEncoding=Utf8;m.IsBodyHtml=false; m.Headers.Add("X-XLedger",DraftDigest(d));
                if(d.html_body!=null){m.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(d.body,Utf8,MediaTypeNames.Text.Plain));m.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(d.html_body,Utf8,MediaTypeNames.Text.Html));}
                foreach(var a in d.attachments){
                    var bytes=Convert.FromBase64String(a.bytes_base64);
                    var attachment=new Attachment(new MemoryStream(bytes,false),a.name,ContentTypeFor(a.name));
                    attachment.NameEncoding=Utf8;m.Attachments.Add(attachment);
                }
                return m;
            }catch{m.Dispose();throw;}
        }
        static byte[] Mime(Draft d,Profile p) {
            string folder=Path.Combine(Path.GetTempPath(),"xledger-mime-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try{
                using(var m=Message(d,p))
                using(var client=new SmtpClient()){
                    client.DeliveryMethod=SmtpDeliveryMethod.SpecifiedPickupDirectory;
                    client.PickupDirectoryLocation=folder;client.Send(m);
                }
                string[] files=Directory.GetFiles(folder,"*.eml");
                if(files.Length!=1)throw new IOException("MIME creation did not yield one message.");
                return BytesSmall(files[0],MaxDraft);
            } finally {
                foreach(string file in Directory.GetFiles(folder))File.Delete(file);
                Directory.Delete(folder,false);
            }
        }
        static Profile Dummy() {return new Profile{from="draft@xledger.invalid",to=new[]{"recipient@xledger.invalid"}};}
        static Draft CreateDraft(Args a) {
            string input=a.Get("--input"),text=a.Get("--text"),file=a.Get("--text-file"),htmlFile=a.Get("--html-file");
            if(new[]{input,text,file,htmlFile}.Count(x=>x!=null)!=1)throw new ArgumentException("Choose exactly one --input, --text, --text-file or --html-file.");
            bool rich=htmlFile!=null||input!=null&&a.Get("--body")=="html"; if(a.Has("--body")&&a.Get("--body")!=(rich?"html":"text"))throw new ArgumentException("Body mode does not match the input.");
            if(a.Has("--fallback-text-file")&&!rich)throw new ArgumentException("Fallback text requires HTML input.");
            Dataset data=input==null?null:OutputData.Load(input);
            string subject=a.Get("--subject")??(data==null?"XLedger message":"XLedger "+data.range.from+" to "+data.range.to);
            string html=null; string body;
            if(rich){html=htmlFile==null?DatasetHtml(data):ReadBody(htmlFile);string derived=SafeHtml(html);body=a.Has("--fallback-text-file")?ReadBody(a.Required("--fallback-text-file")):derived;}
            else body=data==null?(file==null?text:ReadBody(file)):OutputData.Summary(data);
            if(data!=null&&!data.complete)body="Coverage: PARTIAL / INCOMPLETE\r\n"+body;
            var list=new List<FrozenAttachment>();long sum=0;
            foreach(string path in a.Many("--attach")){
                string name=SafeName(Path.GetFileName(path));byte[] bytes=BytesSmall(path,MaxAttachment);
                sum+=bytes.Length;if(sum>MaxAttachment)throw new ArgumentException("Attachments exceed 8 MiB total.");
                list.Add(new FrozenAttachment{name=name,bytes_base64=Convert.ToBase64String(bytes),sha256=Sha(bytes)});
            }
            var d=new Draft{schema_version=Schema,subject=subject,body=body,html_body=html,dataset_id=data==null?null:data.dataset_id,from_date=data==null?null:data.range.from,to_date=data==null?null:data.range.to,complete=data==null?(bool?)null:data.complete,attachments=list.ToArray()};
            ValidateDraft(d);return d;
        }
        static int DraftCommand(Args a){
            a.Only("--input","--text","--text-file","--html-file","--fallback-text-file","--subject","--body","--attach","--out");
            string path=Path.GetFullPath(a.Required("--out"));
            Draft d=CreateDraft(a);
            if(path.EndsWith(".eml",StringComparison.OrdinalIgnoreCase)){
                if(File.Exists(path)||File.Exists(DraftPath(path)))throw new IOException("Draft output already exists.");
                byte[] mime=Mime(d,Dummy());d.eml_sha256=Sha(mime);
                WriteText(DraftPath(path),JsonSerializer().Serialize(d));
                try{OutputData.WriteAtomic(path,s=>s.Write(mime,0,mime.Length));}
                catch{File.Delete(DraftPath(path));throw;}
            } else {
                if(!path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Use .eml or .json output.");
                if(File.Exists(path))throw new IOException("Draft output already exists.");
                WriteText(path,JsonSerializer().Serialize(d));
            }
            Console.WriteLine(OutputData.Json(new{status="draft",path=Path.GetFileName(path),dataset_id=d.dataset_id,attachments=d.attachments.Length,complete=d.complete}));
            return 0;
        }
        static int Preview(Args a){
            a.Only("--draft","--profile","--account","--to","--out");
            Draft d=LoadDraft(a.Required("--draft"));
            Profile p=ResolveProfile(a,false);
            if(a.Has("--out")){
                string path=a.Required("--out");if(File.Exists(path))throw new IOException("Preview output already exists.");
                byte[] mime=Mime(d,p??Dummy());OutputData.WriteAtomic(path,s=>s.Write(mime,0,mime.Length));
            }
            Console.WriteLine(OutputData.Json(new{status="preview",subject=d.subject,body=d.body,html_body=d.html_body,complete=d.complete,dataset_id=d.dataset_id,from=p==null?null:p.from,to=p==null?null:p.to,attachments=d.attachments.Select(x=>new{name=x.name,sha256=x.sha256,bytes=Convert.FromBase64String(x.bytes_base64).Length}).ToArray()}));
            return 0;
        }
        static string Key(Draft d,Profile p){
            // No random message ID or timestamp: regeneration with identical data/content is idempotent.
            var canonical=new{mode=p.mode,endpoint=p.mode=="pickup"?p.pickup_directory:p.host.ToLowerInvariant()+":"+p.port.ToString(CultureInfo.InvariantCulture),from=p.from.ToLowerInvariant(),to=p.to.Select(x=>x.ToLowerInvariant()).ToArray(),subject=d.subject,body=d.body,html_body=d.html_body,from_date=d.from_date,to_date=d.to_date,complete=d.complete,attachments=d.attachments.Select(x=>new{x.name,x.sha256}).ToArray()};
            return Sha(Utf8.GetBytes(JsonSerializer().Serialize(canonical)));
        }
        static int Send(Args a){
            a.Only("--draft","--profile","--account","--to","--confirm","--allow-partial","--input","--text","--text-file","--html-file","--fallback-text-file","--subject","--body","--attach");
            if(a.Has("--draft")&&new[]{"--input","--text","--text-file","--html-file","--fallback-text-file","--subject","--body","--attach"}.Any(a.Has))throw new ArgumentException("Draft and direct content options cannot be combined.");
            Draft d=a.Has("--draft")?LoadDraft(a.Required("--draft")):CreateDraft(a);
            Profile p=ResolveProfile(a,true);
            if(d.complete==false&&!a.Has("--allow-partial"))throw new ArgumentException("Incomplete dataset: explicitly select --allow-partial to send.");
            if(!a.Has("--confirm")){
                if(Console.IsInputRedirected||Console.IsOutputRedirected)throw new ArgumentException("Noninteractive send requires --confirm after reviewing recipients and content.");
                Console.WriteLine("From: "+p.from+"\nTo: "+String.Join(", ",p.to)+"\nSubject: "+d.subject+"\n\n"+d.body);
                if(d.html_body!=null)Console.WriteLine("\nHTML body:\n"+d.html_body);
                foreach(var attachment in d.attachments)Console.WriteLine("Attachment: "+attachment.name+" (SHA-256 "+attachment.sha256+")");
                Console.Write("Type SEND to authorize this message: ");
                if(Console.ReadLine()!="SEND")throw new ArgumentException("Send cancelled.");
            }
            string key=Key(d,p);
            // Definite configuration/auth/TLS failure occurs before pending is created.
            IMailProvider provider=Provider(p);
            Directory.CreateDirectory(p.state_directory);
            string marker=Path.Combine(p.state_directory,key+".pending"),done=Path.Combine(p.state_directory,key+".sent");
            if(File.Exists(done)){Console.WriteLine(OutputData.Json(new{status="duplicate",delivery_id=key}));return 0;}
            if(File.Exists(marker)){Console.Error.WriteLine(OutputData.Json(new{status="uncertain_or_in_progress",delivery_id=key}));return 3;}
            try {
                provider.Authenticate(p);
                try {
                    using(var f=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        byte[] b=Utf8.GetBytes(DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture));f.Write(b,0,b.Length);f.Flush(true);
                    }
                } catch(IOException) {
                    if(File.Exists(done)){Console.WriteLine(OutputData.Json(new{status="duplicate",delivery_id=key}));return 0;}
                    if(File.Exists(marker)){Console.Error.WriteLine(OutputData.Json(new{status="uncertain_or_in_progress",delivery_id=key}));return 3;}
                    throw;
                }
                if(File.Exists(done)){File.Delete(marker);Console.WriteLine(OutputData.Json(new{status="duplicate",delivery_id=key}));return 0;}
                try {
                    provider.Send(d,p,key);
                    File.Move(marker,done);
                    Console.WriteLine(OutputData.Json(new{status=p.mode=="pickup"?"picked_up":"sent",delivery_id=key}));return 0;
                }catch{
                    Console.Error.WriteLine(OutputData.Json(new{status="uncertain",delivery_id=key,reason="Delivery did not return a confirmed result; inspect transport and receipt before manual recovery."}));return 3;
                }
            }finally{provider.Dispose();}
        }
        static int Main(string[] argv){
            Console.OutputEncoding=Utf8;
            try{
                if(argv.Length==0||argv[0]=="help"||argv[0]=="--help"){
                    Console.WriteLine("setup [--provider NAME] | accounts list|test|default|remove|reauthorize [ALIAS]");
                    Console.WriteLine("draft --input dataset.json | --text TEXT | --text-file PATH | --html-file PATH [--subject TEXT] [--attach PATH ...] --out DRAFT.json|DRAFT.eml");
                    Console.WriteLine("preview --draft DRAFT [--account NAME | --profile PROFILE.json] [--to EMAIL] [--out PREVIEW.eml]");
                    Console.WriteLine("send --text-file PATH | --html-file PATH | --draft DRAFT [--account NAME | --profile PROFILE.json] [--to EMAIL] [--confirm] [--allow-partial]");
                    return 0;
                }
                if(argv[0]=="accounts")return AccountCommand(argv);
                var a=new Args(argv,1);
                if(argv[0]=="setup")return Setup(a);
                switch(argv[0]){case "draft":return DraftCommand(a);case "preview":return Preview(a);case "send":return Send(a);default:throw new ArgumentException("Unknown command.");}
            }catch(Exception ex){
                // Avoid echoing private address/credential/message content from mail or I/O exceptions.
                string message=ex is ArgumentException?ex.Message:"Mail operation failed: "+ex.GetType().Name;
                Console.Error.WriteLine(OutputData.Json(new{status="failed",error=message}));return 2;
            }
        }
    }
}
