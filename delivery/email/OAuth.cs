using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace XLedger.Mail {
    internal static partial class Program {
        static string B64Url(byte[] b){return Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');}
        static string RandomState(){var b=new byte[32];using(var r=RandomNumberGenerator.Create())r.GetBytes(b);return B64Url(b);}
        static string Challenge(string verifier){using(var s=SHA256.Create())return B64Url(s.ComputeHash(Encoding.ASCII.GetBytes(verifier)));}
        static string Form(IDictionary<string,string> values){return String.Join("&",values.Select(x=>Uri.EscapeDataString(x.Key)+"="+Uri.EscapeDataString(x.Value??"")).ToArray());}
        static string AuthEndpoint(MailAccount a){return a.provider=="gmail"?"https://accounts.google.com/o/oauth2/v2/auth":"https://login.microsoftonline.com/"+a.tenant+"/oauth2/v2.0/authorize";}
        static string TokenEndpoint(MailAccount a){return a.provider=="gmail"?"https://oauth2.googleapis.com/token":"https://login.microsoftonline.com/"+a.tenant+"/oauth2/v2.0/token";}
        static string OAuthScope(MailAccount a){return a.provider=="gmail"?"https://mail.google.com/":"https://outlook.office.com/SMTP.Send offline_access";}
        static Dictionary<string,string> Query(string input){
            var q=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string pair in input.Split('&')){
                int at=pair.IndexOf('=');if(at<1)continue;
                string k=Uri.UnescapeDataString(pair.Substring(0,at).Replace("+"," ")),v=Uri.UnescapeDataString(pair.Substring(at+1).Replace("+"," "));
                if(q.ContainsKey(k))throw new ArgumentException("Duplicate OAuth callback parameter.");q.Add(k,v);
            }return q;
        }
        static string ReadRequest(NetworkStream stream){
            byte[] buf=new byte[16384];int n=0;
            while(n<buf.Length){int value=stream.ReadByte();if(value<0)break;buf[n++]=(byte)value;if(n>=4&&buf[n-4]==13&&buf[n-3]==10&&buf[n-2]==13&&buf[n-1]==10)break;}
            if(n>=buf.Length)throw new IOException("Request too large.");
            return Encoding.ASCII.GetString(buf,0,n);
        }
        static void CallbackReply(NetworkStream stream,bool success){
            byte[] body=Encoding.UTF8.GetBytes(success?"OAuth callback received. You may close this tab and return to XLedger.":"This is not the expected authorization callback.");
            byte[] headers=Encoding.ASCII.GetBytes((success?"HTTP/1.1 200 OK":"HTTP/1.1 400 Bad Request")+"\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'\r\nConnection: close\r\nContent-Length: "+body.Length+"\r\n\r\n");
            stream.Write(headers,0,headers.Length);stream.Write(body,0,body.Length);stream.Flush();
        }
        static string AwaitCode(TcpListener listener,string state){
            var stop=DateTime.UtcNow.AddMinutes(5);
            while(DateTime.UtcNow<stop){
                if(!listener.Pending()){Thread.Sleep(100);continue;}
                using(var tcp=listener.AcceptTcpClient()){
                    tcp.ReceiveTimeout=5000;tcp.SendTimeout=5000;
                    try{
                        var stream=tcp.GetStream();
                        string request=ReadRequest(stream),first=request.Split(new[]{"\r\n"},StringSplitOptions.None)[0];
                        string[] parts=first.Split(' ');
                        if(parts.Length!=3||parts[0]!="GET"||!parts[1].StartsWith("/?",StringComparison.Ordinal)){CallbackReply(stream,false);continue;}
                        var q=Query(parts[1].Substring(2));string incoming,code;
                        if(!q.TryGetValue("state",out incoming)||incoming!=state){CallbackReply(stream,false);continue;}
                        if(q.ContainsKey("error")){CallbackReply(stream,true);throw new ArgumentException("Browser authorization was declined or failed.");}
                        if(!q.TryGetValue("code",out code)||String.IsNullOrWhiteSpace(code)||code.Length>8192){CallbackReply(stream,false);continue;}
                        CallbackReply(stream,true);return code;
                    }catch(IOException){}catch(SocketException){}
                }
            }
            throw new ArgumentException("OAuth browser authorization timed out.");
        }
        sealed class OAuthExchangeException:ArgumentException {
            public string Kind;
            public OAuthExchangeException(string kind):base("OAuth token exchange failed ("+kind+")."){Kind=kind;}
        }
        static Dictionary<string,object> Exchange(MailAccount a,Dictionary<string,string> form){
            try{
                // Token endpoint is fixed to the chosen official provider; never follow redirects.
                ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
                var req=(HttpWebRequest)WebRequest.Create(TokenEndpoint(a));
                req.Method="POST";req.AllowAutoRedirect=false;req.Timeout=30000;req.ReadWriteTimeout=30000;req.ContentType="application/x-www-form-urlencoded";req.Accept="application/json";
                byte[] data=Encoding.UTF8.GetBytes(Form(form));req.ContentLength=data.Length;
                try{using(var output=req.GetRequestStream())output.Write(data,0,data.Length);}
                finally{Array.Clear(data,0,data.Length);}
                using(var resp=(HttpWebResponse)req.GetResponse()){
                    if(resp.StatusCode!=HttpStatusCode.OK)throw new ArgumentException("OAuth token exchange failed.");
                    using(var input=resp.GetResponseStream())using(var buffer=new MemoryStream()){
                        byte[] chunk=new byte[4096];int n;
                        while((n=input.Read(chunk,0,chunk.Length))>0){if(buffer.Length+n>65536)throw new IOException("Token response too large.");buffer.Write(chunk,0,n);}
                        return JsonSerializer().Deserialize<Dictionary<string,object>>(Utf8.GetString(buffer.ToArray()));
                    }
                }
            }catch(WebException ex){var response=ex.Response as HttpWebResponse;if(response==null)throw new OAuthExchangeException("transient");using(response){int status=(int)response.StatusCode;if(status==429||status>=500)throw new OAuthExchangeException("transient");string error=null;try{using(var stream=response.GetResponseStream())using(var rr=new StreamReader(stream,Utf8)){char[] buffer=new char[4096];int n=rr.ReadBlock(buffer,0,buffer.Length);var obj=JsonSerializer().Deserialize<Dictionary<string,object>>(new string(buffer,0,n));error=TokenString(obj,"error");}}catch{}throw new OAuthExchangeException(error=="invalid_grant"?"reauthorize":"config_error");}}catch(OAuthExchangeException){throw;}catch(IOException){throw new OAuthExchangeException("transient");}catch{throw new OAuthExchangeException("config_error");}
        }
        static string TokenString(Dictionary<string,object> values,string key){
            object item;return values!=null&&values.TryGetValue(key,out item)?item as string:null;
        }
        static SecretBox Tokens(SecretBox s,Dictionary<string,object> values,bool requireRefresh){
            string access=TokenString(values,"access_token"),refresh=TokenString(values,"refresh_token"),type=TokenString(values,"token_type");
            object expires;long seconds;
            if(String.IsNullOrWhiteSpace(access)||access.Length>32768||!String.Equals(type,"Bearer",StringComparison.OrdinalIgnoreCase)||values==null||!values.TryGetValue("expires_in",out expires)||!Int64.TryParse(Convert.ToString(expires,CultureInfo.InvariantCulture),out seconds)||seconds<=0||seconds>86400*7)throw new ArgumentException("Provider returned an invalid access token.");
            if(requireRefresh&&String.IsNullOrWhiteSpace(refresh))throw new ArgumentException("Provider did not grant offline refresh authorization; reauthorize with offline access.");
            if(!String.IsNullOrWhiteSpace(refresh)){if(refresh.Length>32768)throw new ArgumentException("Invalid refresh credential.");s.refresh_token=refresh;}
            s.access_token=access;s.expires_at=DateTime.UtcNow.AddSeconds(seconds).ToString("o",CultureInfo.InvariantCulture);return s;
        }
        static void ClientValues(MailAccount a,SecretBox s,Dictionary<string,string> form){
            form["client_id"]=s.client_id;
            if(a.provider=="gmail"&&!String.IsNullOrEmpty(s.client_secret))form["client_secret"]=s.client_secret;
        }
        static SecretBox BrowserAuthorize(MailAccount a,SecretBox previous){
            if(!Interactive())throw new ArgumentException("OAuth authorization requires an interactive console and browser.");
            Console.WriteLine(a.provider=="gmail"?"Register a Google OAuth desktop application and grant the Gmail SMTP scope.":"Register a Microsoft public desktop client with localhost redirect and delegated SMTP.Send/offline_access permission.");
            string clientId=Ask("Registered OAuth client ID",previous==null?null:previous.client_id);
            if(String.IsNullOrWhiteSpace(clientId)||clientId.Length>512||clientId.Any(Char.IsControl))throw new ArgumentException("Invalid OAuth client ID.");
            string clientSecret=null;
            if(a.provider=="gmail"){
                clientSecret=Secret("Google desktop client secret (blank uses previous, if any)");
                if(String.IsNullOrEmpty(clientSecret)&&previous!=null)clientSecret=previous.client_secret;
            }
            var secret=new SecretBox{client_id=clientId,client_secret=clientSecret};
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            try{
                int port=((IPEndPoint)listener.LocalEndpoint).Port;
                string redirect="http://"+(a.provider=="gmail"?"127.0.0.1":"localhost")+":"+port.ToString(CultureInfo.InvariantCulture)+"/",state=RandomState(),verifier=RandomState();
                var query=new Dictionary<string,string>{{"client_id",clientId},{"redirect_uri",redirect},{"response_type","code"},{"scope",OAuthScope(a)},{"state",state},{"code_challenge",Challenge(verifier)},{"code_challenge_method","S256"},{"login_hint",a.email}};
                if(a.provider=="gmail"){query["access_type"]="offline";query["prompt"]="consent";}else query["prompt"]="select_account";
                // The person explicitly requested setup/reauthorize; the browser shows the official provider consent page.
                Process.Start(new ProcessStartInfo(AuthEndpoint(a)+"?"+Form(query)){UseShellExecute=true});
                string code=AwaitCode(listener,state);
                var form=new Dictionary<string,string>{{"grant_type","authorization_code"},{"code",code},{"redirect_uri",redirect},{"code_verifier",verifier}};
                ClientValues(a,secret,form);
                return Tokens(secret,Exchange(a,form),true);
            }finally{listener.Stop();}
        }
        static string OAuthAccess(MailAccount a){
            if(a==null)throw new ArgumentException("OAuth2 requires a managed account.");
            Directory.CreateDirectory(MailHome());
            using(var gate=new FileStream(Path.Combine(MailHome(),"oauth-"+NormalAlias(a.alias)+".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
            var current=FindAccount(ReadAccounts(),a.alias);if(!Entropy(a).SequenceEqual(Entropy(current)))throw new ArgumentException("Account configuration changed; retry.");
            a.protected_secret=current.protected_secret;
            SecretBox s=Unprotect(a);DateTime expiration;
            if(!String.IsNullOrWhiteSpace(s.access_token)&&DateTime.TryParse(s.expires_at,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out expiration)&&expiration.ToUniversalTime()>DateTime.UtcNow.AddMinutes(2))return s.access_token;
            if(String.IsNullOrWhiteSpace(s.refresh_token)||String.IsNullOrWhiteSpace(s.client_id)){
                RecordStatus(a,"reauthorize");throw new ArgumentException("OAuth authorization expired; use accounts reauthorize.");
            }
            try{
                var form=new Dictionary<string,string>{{"grant_type","refresh_token"},{"refresh_token",s.refresh_token}};
                if(a.provider=="outlook")form["scope"]=OAuthScope(a);
                ClientValues(a,s,form);s=Tokens(s,Exchange(a,form),false);UpdateSecret(a,s);return s.access_token;
            }catch(OAuthExchangeException ex){RecordStatus(a,ex.Kind);throw;}catch(ArgumentException){RecordStatus(a,"config_error");throw new ArgumentException("OAuth token response invalid; verify account configuration.");}
            }
        }
    }
}
