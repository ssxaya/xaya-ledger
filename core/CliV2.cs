using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace XLedger {
internal static partial class Program {
    static string CollectorExe(string path){
        Need(!String.IsNullOrWhiteSpace(path)&&Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase),"collector executable");
        string full=Path.GetFullPath(path);
        if(!File.Exists(full)&&Path.GetFileName(path)==path)full=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,path);
        Need(File.Exists(full),"collector executable not found");
        return Path.GetFullPath(full);
    }
    static string ReadCollector(string exe,string options,bool quiet,out int exitCode) {
        var start=new ProcessStartInfo(exe,options){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=new UTF8Encoding(false,true),StandardErrorEncoding=new UTF8Encoding(false),CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)};
        using(var proc=Process.Start(start)){
            var output=Task.Factory.StartNew(()=>ReadBounded(proc.StandardOutput,32*1024*1024));
            var error=Task.Factory.StartNew(()=>{string line;while((line=proc.StandardError.ReadLine())!=null)if(!quiet)Console.Error.WriteLine(line);});
            var clock=Stopwatch.StartNew();
            while(!proc.WaitForExit(200)){
                if(output.IsFaulted||error.IsFaulted||clock.Elapsed.TotalMinutes>30){proc.Kill();proc.WaitForExit();throw new InvalidOperationException("Provider output failure or timeout");}
            }
            if(!Task.WaitAll(new Task[]{output,error},10000))throw new InvalidOperationException("Collector streams not closed");
            exitCode=proc.ExitCode;Need(exitCode==0||exitCode==2||exitCode==3,"collector exit code");
            Need(!String.IsNullOrWhiteSpace(output.Result),"empty collector response");return output.Result;
        }
    }
    static int DirectCapture(Args a,bool sync){
        a.Only("--db","--source","--from","--to","--days","--count","--all","--overlap-days","--quiet","--max-read","--out","--json","--account-fingerprint");
        Need(a.Pos.Count==1,"collector path");string exe=CollectorExe(a.Pos[0]),db=PathFor(a);
        string source=a.Get("--source"),provider=null,account=null;
        if(source!=null){int split=source.IndexOf(':');if(split>=0){provider=Label(source.Substring(0,split));account=Label(source.Substring(split+1));}else account=Label(source);}
        string from=a.Get("--from"),to=a.Get("--to",Iso(ChinaToday()));var end=ParseDay(to);
        Need(end<=ChinaToday(),"future date");int count=a.Int("--count",0,1,100000),maxRead=a.Int("--max-read",0,1,1000000);
        bool allowFull=a.Has("--all");int scopes=(from!=null?1:0)+(a.Has("--days")?1:0)+(count>0?1:0)+(a.Has("--all")?1:0);
        Need(scopes<=1,"one range choice");Need(count==0||!a.Has("--to"),"count excludes end date");
        if(a.Has("--days"))from=Iso(end.AddDays(-a.Int("--days",0,1,40000)+1));
        if(File.Exists(db)){
            using(var d=new Db(db,sync)){if(sync)Schema(d);else RequireSchema(d);
                var bindings=d.Run("SELECT source_id,account FROM collector_bindings WHERE exe_path=? COLLATE NOCASE",exe);
                if(account!=null)bindings=bindings.Where(x=>TextVal(x,"account")==account&&(provider==null||TextVal(x,"source_id")==provider+":"+account)).ToList();
                if(bindings.Count>1)throw new ArgumentException("Multiple accounts; specify --source provider:account");
                if(bindings.Count==1){string bound=TextVal(bindings[0],"source_id");provider=bound.Substring(0,bound.IndexOf(':'));account=TextVal(bindings[0],"account");}
                if(scopes==0&&sync&&provider!=null&&account!=null){
                    var prev=d.Run("SELECT mode FROM sync_runs WHERE source_id=? ORDER BY started_at DESC,rowid DESC LIMIT 1",provider+":"+account);
                    if(prev.Count>0&&TextVal(prev[0],"mode")=="observed")allowFull=true;
                    else from=SyncFrom(d,provider+":"+account,a.Int("--overlap-days",7,1,365));
                    scopes=1;
                }
            }
        }
        account=account??"default";
        Need(scopes==1,"First capture requires --days, --from, --count or --all");
        if(from!=null)Need(ParseDay(from)<=end,"date range");
        if(sync&&a.Has("--out"))throw new ArgumentException("Use capture --out to save a raw response");
        string options="capture --source "+account+(from!=null?" --from "+from:count>0?" --count "+count:" --all")+(count==0?" --to "+to:"")+(maxRead>0?" --max-read "+maxRead:"")+(a.Has("--quiet")?" --quiet":"");
        // A process-wide controller lock against competing captures, independent of database paths.
        using(var mutex=new Mutex(false,@"Local\XLedgerCapture")){
            bool locked=false;
            try {
                try{locked=mutex.WaitOne(0);}catch(AbandonedMutexException){locked=true;}
                if(!locked)throw new InvalidOperationException("Another collector is running");
                var attempts=new List<object>();int remaining=maxRead;int result=2;RangeResult last=null;
                for(int attempt=0;attempt<3;attempt++){
                    string actualOptions=options;if(maxRead>0)actualOptions=options.Replace(" --max-read "+maxRead," --max-read "+remaining);
                    int code;string raw=ReadCollector(exe,actualOptions,a.Has("--quiet"),out code);
                    var r=ParseCapture(raw);last=r;Need(r.Source==account&&(provider==null||r.Provider==provider),"collector account response");
                    if(provider==null)provider=r.Provider;if(a.Has("--account-fingerprint")){Need(r.Version==2&&OptStr(Obj(Serializer.DeserializeObject(r.Metadata),"metadata"),"account_fingerprint")==a.Get("--account-fingerprint"),"collector account verification");}
                    if(r.Mode!="observed")Need(r.From==from&&r.To==to&&r.Count==count,"collector response scope");
                    else {Need(maxRead==0,"unverified read capability");Need(allowFull,"collector did not confirm requested scope");}
                    if(maxRead>0){
                        Need(r.Version==2,"collector must declare read budget evidence");
                        var md=Obj(Serializer.DeserializeObject(r.Metadata),"capture metadata");
                        var declared=OptInt(md,"max_read",1,1000000);var read=md.ContainsKey("observed")?OptInt(Obj(md["observed"],"observed"),"read_controls",0,1000000):null;
                        Need(declared==remaining&&read.HasValue&&read<=remaining,"hard read budget evidence");remaining-=checked((int)read.Value);
                    }
                    if(!sync){if(a.Has("--out"))XLedger.Output.OutputData.WriteText(a.Get("--out"),raw);else Console.WriteLine(raw);return r.Complete?0:r.Status=="waiting"||r.Status=="failed"?2:3;}
                    var original=Console.Out;using(var writer=new StringWriter(CultureInfo.InvariantCulture)){try{Console.SetOut(writer);result=Persist(r,db);}finally{Console.SetOut(original);}attempts.Add(Serializer.DeserializeObject(writer.ToString().Trim()));}
                    if(result!=2)using(var d=new Db(db,true)){Schema(d);d.Run("INSERT OR REPLACE INTO collector_bindings VALUES(?,?,?,?)",exe,account,r.Provider+":"+r.Source,XLedger.Output.OutputData.HashFile(exe));}
                    // Re-read only when a repeat can add evidence. Never loop on unsupported date or exhausted budget.
                    if(result!=3||!sync||r.Semantics!="snapshot"||maxRead>0&&remaining==0||r.Observations.Count==0||r.Observations.Any(o=>o.Day==null))break;
                    if(attempt==2)break;
                }
                Console.WriteLine(J(new{status=result==0?"complete":result==3?"partial":"blocked",source=last.Provider+":"+last.Source,attempts=attempts.ToArray(),read_budget_remaining=maxRead>0?(int?)remaining:null}));
                return result;
            }finally{if(locked)mutex.ReleaseMutex();}
        }
    }
    static int ConflictCommand(Args a){
        a.Only("--db","--date","--confirm","--choice");Need(a.Pos.Count==2,"conflicts show|resolve ID");var operation=a.Pos[0];string id=Label(a.Pos[1]),path=PathFor(a);
        using(var d=new Db(path,operation=="resolve")){
            RequireSchema(d);
            var obs=d.Run("SELECT * FROM observations WHERE observation_id=?",id);
            var staged=d.Run("SELECT * FROM staged_snapshots WHERE staging_id=?",id);
            if(operation=="show"){Need(obs.Count+staged.Count==1,"conflict not found");Console.WriteLine(J(new{observation=obs.FirstOrDefault(),staged=staged.FirstOrDefault()}));return 0;}
            Need(operation=="resolve"&&a.Has("--confirm"),"explicit resolution confirmation");
            if(obs.Count==1){
                Need(a.Has("--date")&&TextVal(obs[0],"state")=="pending"&&TextVal(obs[0],"day")==null,"date assignment requires unassigned observation");
                string date=Iso(ParseDay(a.Get("--date")));var raw=Obj(Serializer.DeserializeObject(TextVal(obs[0],"payload_json")),"observation");
                var dt=ParseDay(date);var y=OptInt(raw,"year",2000,2100);var m=OptInt(raw,"month",1,12);var day=OptInt(raw,"day",1,31);
                Need((!y.HasValue||dt.Year==y)&&(!m.HasValue||dt.Month==m)&&(!day.HasValue||dt.Day==day),"date contradicts observed fields");
                d.Run("BEGIN IMMEDIATE");try{d.Run("INSERT INTO observation_resolutions VALUES(?,?,?,?,?)",Id(),id,date,"explicit user confirmation",Stamp());d.Run("UPDATE observations SET day=? WHERE observation_id=?",date,id);d.Run("COMMIT");}catch{d.Run("ROLLBACK");throw;}
                Console.WriteLine(J(new{status="assigned_pending_verification",observation=id,date}));return 3;
            }
            Need(staged.Count==1&&a.Get("--choice","candidate")=="candidate","choose staged candidate");
            var stats=ResolveStaged(d,TextVal(staged[0],"source_id"),id,true);Console.WriteLine(J(new{status="complete",stats}));return 0;
        }
    }
    static int ObservationsCommand(Args a){
        a.Only("--db","--source","--provider","--json");using(var d=new Db(PathFor(a),false)){
            RequireSchema(d);string source=Source(d,a,false);
            var records=d.Run("SELECT observation_id,run_id,ordinal,day,state,payload_json FROM observations WHERE source_id=? AND state='pending' ORDER BY run_id,ordinal",source);
            var staged=d.Run("SELECT staging_id,run_id,day,state,reason FROM staged_snapshots WHERE source_id=? AND state IN('partial','conflict') ORDER BY day",source);
            var events=d.Run("SELECT e.provider_id,e.day,o.payload_json FROM event_records e JOIN observations o ON o.observation_id=e.observation_id WHERE e.source_id=? ORDER BY e.day",source);Console.WriteLine(J(new{source,pending=records,conflicts=staged,confirmed_events=events}));return records.Count+staged.Count==0?0:3;
        }
    }
}
}
