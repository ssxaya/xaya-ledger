using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Security;
using System.Security.Principal;
using System.Text.RegularExpressions;
using XLedger.Output;
namespace XLedger {
#pragma warning disable 0649
internal sealed class JobConfig {
    public string collector,source,account_fingerprint,out_dir,format,as_mode,from,to,time,mail_account,lang;
    public int days,max_read;public bool sync_all,send,allow_partial;public string[] recipients;
}
internal sealed class JobDefinition {public int schema_version;public string id,collector_sha256,config_hash;public bool send_authorized;public JobConfig config;}
internal static partial class Program {
    static string JobRoot(Args a){return Path.Combine(Path.GetDirectoryName(PathFor(a)),"jobs");}
    static string JobId(string s){if(s==null||!Regex.IsMatch(s,@"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$"))throw new ArgumentException("Invalid job ID");return s;}
    static string JobFile(string root,string id){return Path.Combine(root,JobId(id)+".json");}
    static string ScheduleName(string root,string id){return "XLedger-"+JobId(id)+"-"+Hash(root.ToLowerInvariant()).Substring(0,12);}
    static string ValidateAddress(string s){var a=new MailAddress(s);Need(a.Address==s&&String.IsNullOrEmpty(a.DisplayName),"bare recipient address");return a.Address;}
    static JobConfig ParseJob(string file){
        string raw=File.ReadAllText(file,OutputData.Utf8);Need(raw.Length<=65536,"job config size");OutputData.RejectDuplicateKeys(raw);
        var obj=Obj(Serializer.DeserializeObject(raw),"job config");
        Keys(obj,"collector source account_fingerprint out_dir format","as_mode from to time mail_account days max_read sync_all send allow_partial recipients lang");
        var c=Serializer.Deserialize<JobConfig>(raw);c.collector=CollectorExe(c.collector);c.out_dir=Path.GetFullPath(c.out_dir);
        Need(c.source!=null&&c.source.Split(':').Length==2,"job source provider:account");foreach(var s in c.source.Split(':'))Label(s);
        Need(c.account_fingerprint!=null&&Regex.IsMatch(c.account_fingerprint,@"^[A-Za-z0-9._:-]{1,256}$"),"scheduled source identity required");
        Need(new[]{"txt","csv","json","xlsx","md","report"}.Contains(c.format),"job format");if(c.lang!=null)Need(c.format=="report"&&(c.lang=="en"||c.lang=="zh"),"report language");c.as_mode=c.as_mode??(c.format=="txt"?"body":"attachment");
        Need(new[]{"body","attachment"}.Contains(c.as_mode)&&(c.as_mode!="body"||new[]{"txt","csv","json","md"}.Contains(c.format)),"job delivery mode");
        if(c.days>0)Need(c.days<=365&&c.from==null&&c.to==null,"relative report range");
        else Need(c.from!=null&&c.to!=null&&ParseDay(c.from)<=ParseDay(c.to),"explicit report range");
        Need(c.max_read>=0&&c.max_read<=1000000,"job read budget");
        if(c.time!=null){DateTime dt;Need(DateTime.TryParseExact(c.time,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out dt),"daily task time");}
        if(c.send){Need(c.mail_account!=null&&c.recipients!=null&&c.recipients.Length>0&&c.recipients.Length<=20,"sender and recipients required");c.recipients=c.recipients.Select(ValidateAddress).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();}
        else Need(c.recipients==null||c.recipients.Length==0,"recipients only with send");
        return c;
    }
    static JobDefinition LoadJob(string root,string id){
        string raw=File.ReadAllText(JobFile(root,id),OutputData.Utf8);OutputData.RejectDuplicateKeys(raw);var d=Serializer.Deserialize<JobDefinition>(raw);
        Need(d!=null&&d.schema_version==1&&d.id==id&&d.config!=null&&d.config_hash==Hash(J(d.config))&&d.collector_sha256==OutputData.HashFile(d.config.collector),"job definition or collector changed; recreate/revalidate");
        Need(!d.config.send||d.send_authorized,"job not authorized to deliver");return d;
    }
    static void WriteState(string path,object value){
        string tmp=path+"."+Id()+".tmp";try{OutputData.WriteText(tmp,J(value));if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);}finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    static int Scheduler(IEnumerable<string> args){
        string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"schtasks.exe");
        var psi=new ProcessStartInfo(exe,String.Join(" ",args.Select(QuoteArg))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        using(var p=Process.Start(psi)){var output=p.StandardOutput.ReadToEndAsync();var err=p.StandardError.ReadToEndAsync();if(!p.WaitForExit(20000)){p.Kill();throw new IOException("Task Scheduler timed out");}p.WaitForExit();if(p.ExitCode!=0)Console.Error.Write(err.Result+output.Result);return p.ExitCode;}
    }
    static string TaskXml(string path,string root,string id,string db,string time){
        string script=Path.Combine(Path.GetDirectoryName(path),"run-quiet.vbs");Need(File.Exists(script),"quiet launcher missing");string x=SecurityElement.Escape(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"wscript.exe")),arg=SecurityElement.Escape(String.Join(" ",new[]{"//B","//NoLogo",script,id,db,"--scheduled"}.Select(QuoteArg))),boundary=DateTime.Today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+"T"+time+":00";
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers><CalendarTrigger><StartBoundary>"+boundary+"</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger></Triggers><Principals><Principal id=\"Author\"><UserId>"+SecurityElement.Escape(WindowsIdentity.GetCurrent().User.Value)+"</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals><Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><Enabled>true</Enabled><ExecutionTimeLimit>PT45M</ExecutionTimeLimit></Settings><Actions Context=\"Author\"><Exec><Command>"+x+"</Command><Arguments>"+arg+"</Arguments><WorkingDirectory>"+SecurityElement.Escape(Path.GetDirectoryName(path))+"</WorkingDirectory></Exec></Actions></Task>";
    }
    static int JobCommand(Args a){
        a.Only("--db","--config","--confirm","--dry-run","--scheduled");Need(a.Pos.Count>=1&&a.Pos.Count<=2,"job list|add|run|pause|resume|remove [id]");
        string command=a.Pos[0],root=JobRoot(a);Directory.CreateDirectory(root);
        if(command=="list"){var files=Directory.GetFiles(root,"*.json").Where(f=>!Path.GetFileName(f).StartsWith(".")).Select(f=>new{id=Path.GetFileNameWithoutExtension(f),enabled=File.Exists(f+".enabled")}).ToArray();Console.WriteLine(J(new{jobs=files}));return 0;}
        Need(a.Pos.Count==2,"job ID");string id=JobId(a.Pos[1]),path=JobFile(root,id);
        if(command=="add"){
            var config=ParseJob(a.Get("--config"));Need(!config.send||a.Has("--confirm"),"explicit authorization for recurring recipients and contents");
            OutputData.WriteText(path,J(new JobDefinition{schema_version=1,id=id,collector_sha256=OutputData.HashFile(config.collector),config_hash=Hash(J(config)),config=config,send_authorized=config.send&&a.Has("--confirm")}));
            Console.WriteLine(J(new{status="added_paused",id,config.send}));return 0;
        }
        var job=LoadJob(root,id);var c=job.config;
        if(command=="run"){
            if(a.Has("--dry-run")){Console.WriteLine(J(new{status="dry_run",job=id,source=c.source,collector=c.collector,format=c.format,send=c.send,recipients=c.recipients,days=c.days,from=c.from,to=c.to,max_read=c.max_read,quiet=true}));return 0;}
            if(a.Has("--scheduled")&&!File.Exists(path+".enabled"))throw new InvalidOperationException("Job is paused");
            return ExecuteJob(job,a,root);
        }
        string task=ScheduleName(root,id),enabled=path+".enabled",registered=path+".registered";
        if(command=="resume"){
            Need(a.Has("--confirm")&&c.time!=null,"confirm local daily schedule and configure a time");
            if(a.Has("--dry-run")){Console.WriteLine(J(new{status="dry_run",schedule=task,daily=c.time,timezone=TimeZoneInfo.Local.Id,interactive=true}));return 0;}
            int code;if(File.Exists(registered))code=Scheduler(new[]{"/Change","/TN",task,"/Enable"});
            else{string xml=path+".task.xml";WriteState(xml+".meta",new{task,time=c.time});
                File.WriteAllText(xml,TaskXml(System.Reflection.Assembly.GetExecutingAssembly().Location,root,id,PathFor(a),c.time),System.Text.Encoding.Unicode);
                code=Scheduler(new[]{"/Create","/TN",task,"/XML",xml});if(code==0)OutputData.WriteText(registered,task);}
            if(code!=0)return 2;if(!File.Exists(enabled))OutputData.WriteText(enabled,Stamp());Console.WriteLine(J(new{status="enabled",task,daily=c.time}));return 0;
        }
        if(command=="pause"||command=="remove"){Need(!a.Has("--dry-run"),"dry-run supported for run and resume");
            if(command=="remove")Need(a.Has("--confirm"),"job removal requires confirmation");if(File.Exists(enabled))File.Delete(enabled);
            if(File.Exists(registered)){int code=Scheduler(command=="pause"?new[]{"/Change","/TN",task,"/Disable"}:new[]{"/Delete","/TN",task,"/F"});if(code!=0)return 2;}
            if(command=="remove"){if(File.Exists(registered))File.Delete(registered);File.Move(path,path+".archived-"+Id());}
            Console.WriteLine(J(new{status=command=="pause"?"paused":"removed",job=id}));return 0;
        }
        throw new ArgumentException("Unknown job command");
    }
    static int ExecuteJob(JobDefinition job,Args a,string root){
        var c=job.config;string id=job.id,run=Id(),dir=Path.Combine(root,"logs",id);Directory.CreateDirectory(dir);
        string log=Path.Combine(dir,run+".json");var stages=new List<object>();var started=Stamp();string status="running";int exit=2;
        Action save=()=>WriteState(log,new{job=id,run_id=run,source=c.source,started_at=started,updated_at=Stamp(),status,stages});
        save();
        try{
            using(var gate=new FileStream(Path.Combine(root,id+".run.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
                string to=c.days>0?Iso(ChinaToday()):c.to,from=c.days>0?Iso(ParseDay(to).AddDays(1-c.days)):c.from;
                var args=new List<string>{"sync",c.collector,"--source",c.source,"--account-fingerprint",c.account_fingerprint,"--db",PathFor(a),"--quiet"};
                if(c.sync_all)args.Add("--all");else args.AddRange(new[]{"--from",from,"--to",to});
                if(c.max_read>0)args.AddRange(new[]{"--max-read",c.max_read.ToString(CultureInfo.InvariantCulture)});
                string output;int sync=Component("xledger.exe",args,true,out output);stages.Add(new{stage="sync",exit_code=sync});save();
                if(sync==2||sync==3&&!c.allow_partial){status=sync==2?"blocked":"partial";exit=sync;return exit;}
                var b=GenerateBatch(new List<string>{"--db",PathFor(a),"--source",c.source,"--from",from,"--to",to},c.format,c.out_dir,c.lang);
                stages.Add(new{stage="generate",exit_code=b.Code,manifest=b.Manifest});save();
                if(b.Code!=0&&!c.allow_partial){status="partial";exit=3;return exit;}
                if(c.send){
                    var send=new List<string>{"send","--input",b.Dataset,"--manifest",b.Manifest,"--account",c.mail_account,"--confirm","--job-key",id};
                    foreach(string recipient in c.recipients)send.AddRange(new[]{"--to",recipient});if(c.allow_partial)send.Add("--allow-partial");
                    if(c.as_mode=="body")send.AddRange(new[]{"--body-file",b.Outputs[c.format]});else send.AddRange(new[]{"--attach",b.Outputs[c.format]});
                    int delivered=Component("xledger-mail.exe",send,true,out output);stages.Add(new{stage="deliver",exit_code=delivered,result=delivered==0?Serializer.DeserializeObject(output):null});save();
                    if(delivered!=0){status=delivered==3?"delivery_uncertain":"delivery_blocked";exit=delivered;return exit;}
                }
                exit=sync==0&&b.Code==0?0:3;status=exit==0?"complete":"partial";return exit;
            }
        }catch(Exception e){status="blocked";stages.Add(new{stage="failure",error=e is ArgumentException||e is InvalidOperationException?e.Message:e.GetType().Name});return 2;}
        finally{save();Console.WriteLine(J(new{status,job=id,run_id=run,log}));}
    }
}
}
