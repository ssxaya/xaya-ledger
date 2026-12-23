#if MAIL_TEST
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
namespace XLedger.Mail {
    internal static class MailSelfTest {
        static int Main(){try{Program.LocalTransportTests();return 0;}catch(Exception e){Console.Error.WriteLine(e.GetType().Name+": "+e.Message);return 1;}}
    }
    internal static partial class Program {
        static void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);}
        sealed class MockSmtp:IDisposable {
            readonly TcpListener listener;readonly Thread thread;readonly X509Certificate2 cert;readonly bool implicitTls,rejectAuth;
            public volatile bool SawAuth,SawData;public string Content="",Envelope="";public Exception Failure;
            public int Port{get{return ((IPEndPoint)listener.LocalEndpoint).Port;}}
            public MockSmtp(X509Certificate2 c,bool implicitMode,bool reject){
                cert=c;implicitTls=implicitMode;rejectAuth=reject;
                listener=new TcpListener(IPAddress.Loopback,0);listener.Start();thread=new Thread(Run){IsBackground=true};thread.Start();
            }
            static string Line(Stream s){
                var bytes=new MemoryStream();
                while(bytes.Length<1024*1024){int n=s.ReadByte();if(n<0)return null;if(n==10)break;if(n!=13)bytes.WriteByte((byte)n);}
                return Encoding.UTF8.GetString(bytes.ToArray());
            }
            static void Reply(Stream s,string text){byte[] b=Encoding.ASCII.GetBytes(text+"\r\n");s.Write(b,0,b.Length);s.Flush();}
            Stream Tls(Stream stream){var s=new SslStream(stream,false);s.AuthenticateAsServer(cert,false,SslProtocols.Tls12,false);return s;}
            void Run(){
                try{
                    using(var client=listener.AcceptTcpClient()){
                        client.ReceiveTimeout=15000;client.SendTimeout=15000;
                        Stream stream=client.GetStream();bool secure=implicitTls;if(secure)stream=Tls(stream);
                        try{
                            Reply(stream,"220 localhost synthetic SMTP fixture");
                            string line;
                            while((line=Line(stream))!=null){
                                if(line.StartsWith("EHLO ",StringComparison.OrdinalIgnoreCase)){
                                    Reply(stream,secure?"250-localhost\r\n250-AUTH PLAIN\r\n250 SIZE 16000000":"250-localhost\r\n250 STARTTLS");
                                }else if(line=="STARTTLS"&&!secure){
                                    Reply(stream,"220 Begin TLS");stream=Tls(stream);secure=true;
                                }else if(line.StartsWith("AUTH PLAIN",StringComparison.OrdinalIgnoreCase)){
                                    if(!secure)throw new IOException("Credential before TLS.");
                                    SawAuth=true;string payload=line.Length>"AUTH PLAIN ".Length?line.Substring("AUTH PLAIN ".Length):null;
                                    if(payload==null){Reply(stream,"334 ");payload=Line(stream);}
                                    string clear=Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                                    if(rejectAuth||!clear.EndsWith("\0sender@example.invalid\0synthetic-secret",StringComparison.Ordinal)){Reply(stream,"535 5.7.8 Authentication rejected");}
                                    else Reply(stream,"235 2.7.0 Authentication accepted");
                                }else if(line.StartsWith("MAIL FROM:",StringComparison.OrdinalIgnoreCase)){Envelope+=line+"\n";Reply(stream,"250 2.1.0 Sender accepted");}
                                else if(line.StartsWith("RCPT TO:",StringComparison.OrdinalIgnoreCase)){Envelope+=line+"\n";Reply(stream,"250 2.1.5 Recipient accepted");}
                                else if(line=="DATA"){
                                    if(!secure||!SawAuth)throw new IOException("DATA before secure authentication.");
                                    SawData=true;Reply(stream,"354 End with dot.");var content=new StringBuilder();
                                    while((line=Line(stream))!=null&&line!="."){if(line.StartsWith(".."))line=line.Substring(1);content.AppendLine(line);}
                                    Content=content.ToString();Reply(stream,"250 2.0.0 Queued synthetic");
                                }else if(line=="QUIT"){Reply(stream,"221 Goodbye");break;}
                                else if(line=="RSET"||line=="NOOP")Reply(stream,"250 OK");
                                else Reply(stream,"500 Unsupported fixture command");
                            }
                        }finally{stream.Dispose();}
                    }
                }catch(Exception e){Failure=e;}
            }
            public void Dispose(){listener.Stop();thread.Join(20000);}
        }
        static MailAccount SyntheticAccount(int port,string tls){
            var a=new MailAccount{alias="fixture",provider="custom",email="sender@example.invalid",username="sender@example.invalid",host="localhost",port=port,tls=tls,auth="password",default_to=new[]{"recipient@example.invalid"}};
            Protect(a,new SecretBox{password="synthetic-secret"});return a;
        }
        static void TestTransport(X509Certificate2 cert,bool implicitMode,bool reject,bool trust){
            using(var mock=new MockSmtp(cert,implicitMode,reject)){
                LocalTestCertificateValidator=trust?(RemoteCertificateValidationCallback)((sender,c,chain,errors)=>c!=null&&new X509Certificate2(c).Thumbprint==cert.Thumbprint):null;
                var acct=SyntheticAccount(mock.Port,implicitMode?"implicit":"starttls");
                var profile=ProfileFrom(acct,acct.default_to);
                bool failed=false;
                using(var p=Provider(profile)){
                    try{p.Authenticate(profile);if(reject||!trust)throw new InvalidOperationException("TLS/auth unexpectedly accepted.");
                        var draft=new Draft{schema_version=1,subject="Synthetic SMTP path",body="fixture-only",attachments=new FrozenAttachment[0]};p.Send(draft,profile,"fixture-"+Guid.NewGuid().ToString("N"));
                    }catch(ArgumentException e){failed=true;Console.WriteLine("Fixture exception: "+e.Message);}
                }
                mock.Dispose();
                if(!trust){Check(failed&&!mock.SawAuth&&!mock.SawData,"Untrusted TLS must block credentials and DATA");}
                else if(reject){Check(failed&&mock.SawAuth&&!mock.SawData,"Failed SMTP auth must block DATA");}
                else {
                    Check(!failed&&mock.Failure==null&&mock.SawAuth&&mock.SawData,"SMTP success fixture failed: "+failed+" "+mock.SawAuth+" "+mock.SawData+" "+(mock.Failure==null?"none":mock.Failure.ToString()));
                    Check(mock.Envelope.Contains("sender@example.invalid")&&mock.Envelope.Contains("recipient@example.invalid"),"SMTP envelope mismatch");
                    Check(mock.Content.Contains("Synthetic SMTP path"),"Message not received by SMTP fixture");
                }
            }
        }
        internal static void LocalTransportTests(){
            var a=SyntheticAccount(465,"implicit");
            Check(a.protected_secret!=null&&!a.protected_secret.Contains("synthetic-secret"),"DPAPI plaintext leak");
            Check(Unprotect(a).password=="synthetic-secret","DPAPI roundtrip mismatch");
            a.host="changed.example.invalid";bool failed=false;try{Unprotect(a);}catch(ArgumentException){failed=true;}Check(failed,"DPAPI host binding failed"); a.host="localhost";a.alias="changed";failed=false;try{Unprotect(a);}catch(ArgumentException e){failed=true;Console.WriteLine("Fixture exception: "+e.Message);}Check(failed,"DPAPI alias binding failed");
            var expired=new MailAccount{alias="expired",provider="outlook",email="expired@example.invalid",username="expired@example.invalid",host="smtp-mail.outlook.com",port=587,tls="starttls",tenant="consumers",auth="oauth2",status="configured",default_to=new string[0]};
            Protect(expired,new SecretBox{access_token="synthetic-token",expires_at="2000-01-01T00:00:00Z"});ChangeAccounts(store=>store.accounts.Add(expired));failed=false;
            try{OAuthAccess(expired);}catch(ArgumentException e){failed=true;Console.WriteLine("Fixture exception: "+e.Message);}
            Check(failed&&expired.status=="reauthorize","Expired credential should require reauthorization without network");
            using(var key=RSA.Create()){
                key.KeySize=2048;
                var req=new CertificateRequest("CN=localhost",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                using(var generated=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10),DateTimeOffset.UtcNow.AddHours(1))) using(var cert=new X509Certificate2(generated.Export(X509ContentType.Pfx,"test-only"),"test-only",X509KeyStorageFlags.UserKeySet|X509KeyStorageFlags.Exportable)){
                    TestTransport(cert,true,false,true);
                    TestTransport(cert,false,false,true);
                    TestTransport(cert,false,true,true);
                    TestTransport(cert,true,false,false);
                }
            }
            LocalTestCertificateValidator=null;
            Console.WriteLine("PASS: current-user DPAPI roundtrip and alias binding, expired OAuth handling, local implicit TLS and STARTTLS send, authentication rejection, default untrusted certificate rejection.");
        }
    }
}
#endif
