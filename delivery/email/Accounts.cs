using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using XLedger.Output;

namespace XLedger.Mail {
    public sealed class MailAccount {
        public string alias {get;set;} public string provider {get;set;} public string email {get;set;}
        public string username {get;set;} public string host {get;set;} public int port {get;set;}
        public string tls {get;set;} public string auth {get;set;} public string tenant {get;set;}
        public string protected_secret {get;set;} public string[] default_to {get;set;}
        public string pickup_directory {get;set;} public string status {get;set;} public string tested_at {get;set;}
    }
    public sealed class AccountStore {
        public int schema_version {get;set;} public string default_alias {get;set;}
        public List<MailAccount> accounts {get;set;}
    }
    public sealed class SecretBox {
        public string password {get;set;} public string client_id {get;set;} public string client_secret {get;set;}
        public string access_token {get;set;} public string refresh_token {get;set;} public string expires_at {get;set;}
    }
    internal static partial class Program {
        static string MailHome(){
            string path=Environment.GetEnvironmentVariable("XLEDGER_MAIL_HOME");
            return Path.GetFullPath(String.IsNullOrEmpty(path)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"XayaLedger","mail"):path);
        }
        static string StorePath(){return Path.Combine(MailHome(),"accounts.json");}
        static bool Interactive(){return !Console.IsInputRedirected&&!Console.IsOutputRedirected;}
        static string Ask(string label,string fallback=null){
            if(!Interactive()){if(fallback!=null)return fallback;throw new ArgumentException("Interactive input required: "+label);}
            Console.Write(label+(fallback==null?"":" ["+fallback+"]")+": ");
            string result=Console.ReadLine();if(result==null)throw new ArgumentException("Input cancelled.");
            return result.Length==0?fallback??"":result;
        }
        static string Secret(string label){
            if(!Interactive())throw new ArgumentException("Interactive hidden input required for credentials.");
            Console.Write(label+": ");var b=new StringBuilder();
            while(true){
                ConsoleKeyInfo k=Console.ReadKey(true);
                if(k.Key==ConsoleKey.Enter){Console.WriteLine();break;}
                if(k.Key==ConsoleKey.Escape)throw new ArgumentException("Input cancelled.");
                if(k.Key==ConsoleKey.Backspace){if(b.Length>0)b.Length--;continue;}
                if(!Char.IsControl(k.KeyChar))b.Append(k.KeyChar);
                if(b.Length>4096)throw new ArgumentException("Credential exceeds length limit.");
            }
            return b.ToString();
        }
        static string NormalAlias(string s){
            if(s==null||!Regex.IsMatch(s,@"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$"))throw new ArgumentException("Alias must contain 1–64 letters, digits, dash or underscore.");
            return s.ToLowerInvariant();
        }
        static string DomainProvider(string email){
            var domain=email.Substring(email.LastIndexOf('@')+1).ToLowerInvariant();
            if(domain=="gmail.com"||domain=="googlemail.com")return "gmail";
            if(domain=="outlook.com"||domain=="hotmail.com"||domain=="live.com"||domain=="msn.com")return "outlook";
            if(domain=="qq.com"||domain=="foxmail.com")return "qq";
            if(domain=="163.com")return "163";
            return "custom";
        }
        static AccountStore ReadAccounts(){
            string path=StorePath();
            if(!File.Exists(path))return new AccountStore{schema_version=1,accounts=new List<MailAccount>()};
            var s=JsonSerializer().Deserialize<AccountStore>(ReadSmall(path,1024*1024));
            if(s==null||s.schema_version!=1||s.accounts==null)throw new ArgumentException("Unsupported local account store.");
            var aliases=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var a in s.accounts){ValidateAccount(a);if(!aliases.Add(a.alias))throw new ArgumentException("Duplicate aliases in account store.");}
            if(s.default_alias!=null&&!aliases.Contains(s.default_alias))throw new ArgumentException("Invalid default account setting.");
            return s;
        }
        static void ValidateAccount(MailAccount a){
            if(a==null)throw new ArgumentException("Invalid account.");
            a.alias=NormalAlias(a.alias);a.email=Address(a.email);a.default_to=Recipients(a.default_to??new string[0]);
            if(!new[]{"gmail","outlook","qq","163","custom","pickup"}.Contains(a.provider))throw new ArgumentException("Unsupported provider.");
            if(a.provider=="pickup"){a.pickup_directory=Path.GetFullPath(a.pickup_directory??"");if(String.IsNullOrWhiteSpace(a.pickup_directory))throw new ArgumentException("Missing pickup location.");return;}
            if(!new[]{"implicit","starttls"}.Contains(a.tls)||Uri.CheckHostName(a.host??"")==UriHostNameType.Unknown||a.port<1||a.port>65535)throw new ArgumentException("Invalid TLS SMTP configuration.");
            if(!new[]{"password","oauth2","none"}.Contains(a.auth))throw new ArgumentException("Unsupported SMTP authentication.");
            if(a.auth!="none")SingleLine(a.username,"SMTP account",254);
            if(a.auth=="oauth2"&&a.provider!="gmail"&&a.provider!="outlook")throw new ArgumentException("OAuth2 browser registration is supported for Gmail and Outlook presets.");
            if(a.auth=="oauth2"&&((a.provider=="gmail"&&!String.Equals(a.host,"smtp.gmail.com",StringComparison.OrdinalIgnoreCase))||(a.provider=="outlook"&&!new[]{"smtp-mail.outlook.com","smtp.office365.com"}.Contains(a.host,StringComparer.OrdinalIgnoreCase))))throw new ArgumentException("OAuth tokens may only be used with the selected provider SMTP hosts.");
            if(a.provider=="outlook"&&a.auth!="oauth2")throw new ArgumentException("Outlook.com requires OAuth2.");
            if((a.provider=="qq"||a.provider=="163")&&a.auth!="password")throw new ArgumentException("Use the provider-issued SMTP authorization code.");
            if(a.provider=="gmail"&&a.auth!="oauth2"&&a.auth!="password")throw new ArgumentException("Gmail requires OAuth2 or an app password.");
            if(a.auth=="oauth2"&&!Regex.IsMatch(a.tenant??"consumers",@"^(consumers|common|organizations|[0-9a-fA-F-]{36})$"))throw new ArgumentException("Invalid OAuth tenant.");
        }
        static string[] Recipients(IEnumerable<string> items){
            var list=items.Where(x=>!String.IsNullOrWhiteSpace(x)).SelectMany(x=>x.Split(';',',')).Select(x=>Address(x.Trim())).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
            if(list.Length>20)throw new ArgumentException("At most 20 explicit recipients are supported.");return list;
        }
        static void ChangeAccounts(Action<AccountStore> change){
            string home=MailHome(),path=StorePath();Directory.CreateDirectory(home);
            using(var gate=new FileStream(Path.Combine(home,"accounts.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
                var s=ReadAccounts();change(s);
                string temp=Path.Combine(home,Guid.NewGuid().ToString("N")+".tmp");
                try{
                    using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){byte[] b=Utf8.GetBytes(JsonSerializer().Serialize(s));f.Write(b,0,b.Length);f.Flush(true);}
                    if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
        }
        static MailAccount FindAccount(AccountStore s,string alias){
            var a=s.accounts.SingleOrDefault(x=>x.alias==NormalAlias(alias));
            if(a==null)throw new ArgumentException("Unknown mail account alias.");return a;
        }
        static void RecordStatus(MailAccount a,string status){
            a.status=status;a.tested_at=DateTime.UtcNow.ToString("o");
            ChangeAccounts(s=>{var previous=s.accounts.SingleOrDefault(x=>x.alias==a.alias);
                if(previous!=null&&previous.email==a.email&&previous.host==a.host){previous.status=a.status;previous.tested_at=a.tested_at;}
            });
        }
        static byte[] Entropy(MailAccount a){return Encoding.UTF8.GetBytes("XayaLedger/Mail/v2/"+JsonSerializer().Serialize(new{alias=a.alias,email=a.email.ToLowerInvariant(),a.provider,a.username,a.auth,host=a.host==null?null:a.host.ToLowerInvariant(),a.port,a.tls,a.tenant}));}
        static void Protect(MailAccount a,SecretBox value){
            byte[] clear=Utf8.GetBytes(JsonSerializer().Serialize(value));
            try{a.protected_secret=Convert.ToBase64String(ProtectedData.Protect(clear,Entropy(a),DataProtectionScope.CurrentUser));}
            finally{Array.Clear(clear,0,clear.Length);}
        }
        static SecretBox Unprotect(MailAccount a){
            if(a==null||String.IsNullOrWhiteSpace(a.protected_secret))throw new ArgumentException("Account credential unavailable. Run setup or accounts reauthorize.");
            byte[] clear=null;
            try{clear=ProtectedData.Unprotect(Convert.FromBase64String(a.protected_secret),Entropy(a),DataProtectionScope.CurrentUser);return JsonSerializer().Deserialize<SecretBox>(Utf8.GetString(clear));}
            catch{throw new ArgumentException("The stored credential could not be decrypted for this Windows user. Reauthorize the account.");}
            finally{if(clear!=null)Array.Clear(clear,0,clear.Length);}
        }
        static void UpdateSecret(MailAccount a,SecretBox value){
            string previous=a.protected_secret;Protect(a,value);ChangeAccounts(s=>{
                var old=s.accounts.SingleOrDefault(x=>x.alias==a.alias);
                if(old==null||!Entropy(a).SequenceEqual(Entropy(old))||old.protected_secret!=previous)throw new ArgumentException("Account reauthorized or changed concurrently; retry.");old.protected_secret=a.protected_secret;
            });
        }
        static Profile ProfileFrom(MailAccount a,string[] to){
            return new Profile{mode=a.provider=="pickup"?"pickup":"smtp",from=a.email,to=to,state_directory=Path.Combine(MailHome(),"delivery-state"),pickup_directory=a.pickup_directory,host=a.host,port=a.port,tls=a.tls,auth=a.auth,username=a.username,account=a};
        }
        static Profile ResolveProfile(Args a,bool required){
            if(a.Has("--profile")){
                if(a.Has("--account")||a.Has("--to"))throw new ArgumentException("Legacy profile recipients cannot be overridden; use account configuration instead.");
                return LoadProfile(a.Required("--profile"));
            }
            AccountStore store=ReadAccounts();string alias=a.Get("--account")??store.default_alias;
            if(alias==null){
                if(required||a.Has("--to"))throw new ArgumentException("No mail account selected; run xledger-mail setup or choose --account.");
                return null;
            }
            var acct=FindAccount(store,alias);
            string[] to=a.Has("--to")?Recipients(a.Many("--to")):acct.default_to;
            if(required&&to.Length==0){
                if(!Interactive())throw new ArgumentException("No recipient configured: supply --to.");
                to=Recipients(new[]{Ask("Recipient email")});
                if(to.Length==0)throw new ArgumentException("Recipient required.");
            }
            if(!required&&a.Has("--out")&&to.Length==0)throw new ArgumentException("Provide --to for a recipient-addressed EML preview.");
            return ProfileFrom(acct,to);
        }
        static string ChooseAlias(string provider,string email,AccountStore s){
            string local=Regex.Replace(email.Split('@')[0].ToLowerInvariant(),@"[^a-z0-9_-]","-");
            string prefix=provider+"-"+local;if(prefix.Length>50)prefix=prefix.Substring(0,50);
            string alias=prefix;for(int n=2;s.accounts.Any(x=>x.alias==alias);n++)alias=prefix+"-"+n;return alias;
        }
        static string Opt(Args a,string flag,string prompt,string fallback){return a.Get(flag)??Ask(prompt,fallback);}
        static int Setup(Args a){
            a.Only("--provider","--email","--alias","--host","--port","--tls","--auth","--username","--to","--pickup-directory","--default","--save-unverified","--tenant");
            string email=Address(a.Get("--email")??Ask("Sender email"));
            string provider=(a.Get("--provider")??Ask("Provider (gmail/outlook/qq/163/custom/pickup)",DomainProvider(email))).ToLowerInvariant();
            var store=ReadAccounts();
            var acct=new MailAccount{provider=provider,email=email,alias=NormalAlias(a.Get("--alias")??Ask("Account alias",ChooseAlias(provider,email,store))),status="configured",default_to=a.Has("--to")?Recipients(a.Many("--to")):Recipients(new[]{Ask("Default recipient (optional)","")})};
            if(store.accounts.Any(x=>x.alias==acct.alias))throw new ArgumentException("Alias already exists; choose another or remove it first.");
            SecretBox secrets=null;
            if(provider=="pickup"){
                acct.pickup_directory=Path.GetFullPath(a.Get("--pickup-directory")??Ask("Local pickup output directory",Path.Combine(MailHome(),"pickup")));
                ProbePickup(acct.pickup_directory);acct.status="verified_local";
            }else{
                switch(provider){
                    case "gmail":acct.host="smtp.gmail.com";acct.port=587;acct.tls="starttls";acct.auth="oauth2";break;
                    case "outlook":acct.host="smtp-mail.outlook.com";acct.port=587;acct.tls="starttls";acct.auth="oauth2";break;
                    case "qq":acct.host="smtp.qq.com";acct.port=465;acct.tls="implicit";acct.auth="password";break;
                    case "163":acct.host="smtp.163.com";acct.port=465;acct.tls="implicit";acct.auth="password";break;
                    case "custom":acct.port=587;acct.tls="starttls";acct.auth="password";break;
                    default:throw new ArgumentException("Unknown provider.");
                }
                // In the common path do not prompt for every SMTP parameter; explicit options can override presets.
                acct.host=a.Get("--host")??acct.host??Ask("SMTP host");
                acct.tls=(a.Get("--tls")??acct.tls).ToLowerInvariant();
                string port=a.Get("--port");
                if(port==null&&a.Has("--tls"))port=acct.tls=="implicit"?"465":"587";
                int parsedPort; if(port!=null){if(!Int32.TryParse(port,out parsedPort))throw new ArgumentException("Invalid port.");acct.port=parsedPort;}
                acct.auth=(a.Get("--auth")??(provider=="gmail"?Ask("Authentication (oauth2/password)","oauth2"):acct.auth)).ToLowerInvariant();
                acct.username=a.Get("--username")??email;
                acct.tenant=a.Get("--tenant")??"consumers";
                ValidateAccount(acct);
                if(acct.auth=="password"){
                    string password=Secret(provider=="gmail"?"Google app password":"SMTP authorization code/password");
                    if(String.IsNullOrEmpty(password))throw new ArgumentException("A credential is required.");
                    secrets=new SecretBox{password=password};Protect(acct,secrets);
                }else if(acct.auth=="oauth2"){
                    secrets=BrowserAuthorize(acct,null);Protect(acct,secrets);
                }
                using(var transport=Provider(ProfileFrom(acct,new string[0]))){
                    try{transport.Authenticate(ProfileFrom(acct,new string[0]));}
                    catch(ArgumentException){
                        if(!a.Has("--save-unverified")&&(!Interactive()||Ask("Validation failed. Save as unverified? (yes/no)","no")!="yes"))throw;
                    }
                }
            }
            ValidateAccount(acct);
            bool makeDefault=a.Has("--default")||store.default_alias==null;
            ChangeAccounts(s=>{if(s.accounts.Any(x=>x.alias==acct.alias))throw new ArgumentException("Alias was added concurrently.");s.accounts.Add(acct);if(makeDefault||s.default_alias==null)s.default_alias=acct.alias;});
            Console.WriteLine(OutputData.Json(new{status=acct.status,account=acct.alias,provider=acct.provider,is_default=makeDefault,sender=acct.email}));
            return acct.status=="failed"||acct.status=="reauthorize"?3:0;
        }
        static int AccountCommand(string[] argv){
            if(argv.Length<2)throw new ArgumentException("accounts list|test|default|remove|reauthorize ALIAS");
            string cmd=argv[1];
            if(cmd=="list"){
                if(argv.Length!=2)throw new ArgumentException("accounts list requires no further options.");
                var store=ReadAccounts();
                Console.WriteLine(OutputData.Json(new{default_account=store.default_alias,accounts=store.accounts.Select(x=>new{x.alias,x.provider,x.email,x.host,x.port,x.tls,x.auth,x.status,x.tested_at,x.default_to}).ToArray()}));
                return 0;
            }
            if(argv.Length<3)throw new ArgumentException("Account alias required.");
            string alias=NormalAlias(argv[2]);var acct=FindAccount(ReadAccounts(),alias);
            var args=new Args(argv,3);
            if(cmd=="default"){
                args.Only();ChangeAccounts(s=>{FindAccount(s,alias);s.default_alias=alias;});
                Console.WriteLine(OutputData.Json(new{status="default",account=alias}));return 0;
            }
            if(cmd=="remove"){
                args.Only("--confirm");
                if(!args.Has("--confirm")&&(!Interactive()||Ask("Type alias to remove")!=alias))throw new ArgumentException("Removal not confirmed.");
                ChangeAccounts(s=>{var old=FindAccount(s,alias);s.accounts.Remove(old);if(s.default_alias==alias)s.default_alias=s.accounts.Count==1?s.accounts[0].alias:null;});
                Console.WriteLine(OutputData.Json(new{status="removed",account=alias}));return 0;
            }
            if(cmd=="reauthorize"){
                args.Only();
                SecretBox value;
                if(acct.auth=="oauth2"){SecretBox previous=null;try{previous=Unprotect(acct);}catch(ArgumentException){}value=BrowserAuthorize(acct,previous);}
                else if(acct.auth=="password"){string password=Secret("New authorization code/password");if(String.IsNullOrWhiteSpace(password))throw new ArgumentException("Missing credential.");value=new SecretBox{password=password};}
                else throw new ArgumentException("This account has no credential to renew.");
                Protect(acct,value);
            }else if(cmd!="test")throw new ArgumentException("Unknown accounts command.");
            if(cmd=="test")args.Only();
            using(var transport=Provider(ProfileFrom(acct,new string[0])))transport.Authenticate(ProfileFrom(acct,new string[0]));
            if(cmd=="reauthorize")ChangeAccounts(s=>FindAccount(s,alias).protected_secret=acct.protected_secret);
            if(acct.provider=="pickup")RecordStatus(acct,"verified_local");
            Console.WriteLine(OutputData.Json(new{status=acct.status,account=alias,connected=acct.provider!="pickup",tls_established=acct.provider!="pickup",authenticated=acct.provider!="pickup"&&acct.auth!="none",mail_sent=false}));return 0;
        }
    }
}
