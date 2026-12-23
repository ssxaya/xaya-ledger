using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using MailKit.Security;
using MimeKit;
using XLedger.Output;

namespace XLedger.Mail {
    internal static partial class Program {
#if MAIL_TEST
        static System.Net.Security.RemoteCertificateValidationCallback LocalTestCertificateValidator;
#endif
        interface IMailProvider:IDisposable {
            void Authenticate(Profile p);
            void Send(Draft d,Profile p,string key);
        }
        sealed class PickupProvider:IMailProvider {
            public void Authenticate(Profile p) { /* no network */ }
            public void Send(Draft d,Profile p,string key){
                Directory.CreateDirectory(p.pickup_directory);
                byte[] mime=Mime(d,p);
                string path=Path.Combine(p.pickup_directory,key+".eml");
                OutputData.WriteAtomic(path,s=>s.Write(mime,0,mime.Length));
            }
            public void Dispose(){}
        }
        sealed class NetworkProvider:IMailProvider {
            MailKit.Net.Smtp.SmtpClient client;
            public void Authenticate(Profile p){
                string password=null;
                try{
                    if(p.auth=="oauth2")password=OAuthAccess(p.account);
                    else if(p.auth=="password"){
                        password=p.account!=null?Unprotect(p.account).password:Environment.GetEnvironmentVariable(p.password_env);
                        if(String.IsNullOrEmpty(password))throw new ArgumentException("Missing SMTP authorization/password. Run setup or accounts reauthorize.");
                    }
                    client=new MailKit.Net.Smtp.SmtpClient();
                    client.Timeout=30000;
                    client.CheckCertificateRevocation=true;
#if MAIL_TEST
                    client.ServerCertificateValidationCallback=LocalTestCertificateValidator;
#endif
                    client.SslProtocols=SslProtocols.Tls12;
                    client.Connect(p.host,p.port,p.tls=="implicit"?SecureSocketOptions.SslOnConnect:SecureSocketOptions.StartTls);
                    if(!client.IsSecure)throw new ArgumentException("SMTP server did not establish required TLS.");
                    if(p.auth=="oauth2")client.Authenticate(new SaslMechanismOAuth2(p.username,password));
                    else if(p.auth=="password"){
                        client.AuthenticationMechanisms.Remove("XOAUTH2");
                        client.AuthenticationMechanisms.Remove("OAUTHBEARER");
                        client.Authenticate(p.username,password);
                    }
                    if(p.account!=null)RecordStatus(p.account,"verified");
                }catch(ArgumentException){if(p.account!=null&&p.account.status!="reauthorize")RecordStatus(p.account,"failed");throw;}
                catch(MailKit.Security.AuthenticationException){if(p.account!=null)RecordStatus(p.account,p.auth=="oauth2"?"reauthorize":"failed");throw new ArgumentException("SMTP authentication failed. Verify authorization or reauthorize the account.");}
                catch(MailKit.Security.SslHandshakeException){if(p.account!=null)RecordStatus(p.account,"failed");throw new ArgumentException("SMTP TLS handshake/certificate validation failed.");}
                catch{if(p.account!=null)RecordStatus(p.account,"failed");throw new ArgumentException("SMTP connection or authentication could not be verified.");}
            }
            public void Send(Draft d,Profile p,string key){
                using(var input=new MemoryStream(Mime(d,p),false)){
                    MimeMessage message=MimeMessage.Load(input);
                    // MailKit SMTP handles escaping, MIME, SMTPUTF8, and protocol state.
                    // Envelope is taken from the explicit authorized profile, not message data.
                    var result=client.Send(new MailKit.Net.Smtp.SmtpSendRequest(message,MailboxAddress.Parse(p.from),p.to.Select(MailboxAddress.Parse))); if(result.RejectedRecipients.Count!=0||result.AcceptedRecipients.Count!=p.to.Length)throw new IOException("Not all requested recipients were accepted.");
                }
            }
            public void Dispose(){
                if(client==null)return;
                try{if(client.IsConnected)client.Disconnect(true);}catch{}
                client.Dispose();client=null;
            }
        }
        static IMailProvider Provider(Profile p){return p.mode=="pickup"?(IMailProvider)new PickupProvider():new NetworkProvider();}
    }
}
