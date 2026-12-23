using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
namespace XLedger {
internal static partial class Program {
    sealed class RangeResult {
        public List<Row> Rows=new List<Row>();
        public bool Complete,EndConfirmed;
        public Dictionary<string,decimal[]> Totals=new Dictionary<string,decimal[]>();
        public HashSet<string> Verified=new HashSet<string>(),Partial=new HashSet<string>(),Unknown=new HashSet<string>();
        public string Reason="",Provider,Source,Run,Mode,From,To,Currency,Status,Timezone,Started,Finished,Hash;
        public int Count,Loaded;
    }
    static void Assert(bool ok,string name){if(!ok)throw new InvalidOperationException("Assertion: "+name);}
    static string Csv(string s,bool text){s=s??"";if(text&&s.Length>0&&"=+-@\t\r".IndexOf(s[0])>=0)s="'"+s;return "\""+s.Replace("\"","\"\"")+"\"";}
    static void LimitResult(RangeResult r,int cap){
        if(cap<=0||r.Rows.Count<cap)return;
        r.Rows=r.Rows.Take(cap).ToList();
        var retained=new HashSet<string>(r.Rows.Select(x=>x.Date));r.Verified.IntersectWith(retained);
        foreach(var k in r.Totals.Keys.Where(x=>!retained.Contains(x)).ToList())r.Totals.Remove(k);
        if(r.Rows.Count>0)r.Verified.Remove(r.Rows.Last().Date);
        r.Complete=false;r.EndConfirmed=false;
    }
    static string Label(string s){if(s==null||!Regex.IsMatch(s,@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$"))throw new ArgumentException("Invalid source/provider/run identifier");return s;}
    static bool ValidTime(string s){return s==null||Regex.IsMatch(s,@"^(?:[01]\d|2[0-3]):[0-5]\d(?::[0-5]\d)?$");}
    static void Need(bool condition,string field){if(!condition)throw new ArgumentException("Invalid capture: "+field);}
    static Dictionary<string,object> Obj(object value,string name){var d=value as Dictionary<string,object>;Need(d!=null,name);return d;}
    static void Keys(Dictionary<string,object> d, string required, string optional=""){
        var req=required.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
        var allow=new HashSet<string>(req.Concat(optional.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries)));
        Need(req.All(d.ContainsKey)&&d.Keys.All(allow.Contains),"schema fields");
    }
    static object[] Arr(Dictionary<string,object> d,string k){var a=d[k] as object[];Need(a!=null,k);return a;}
    static string Str(Dictionary<string,object> d,string k,int max=256,bool nullable=false){
        object x=d[k]; if(x==null&&nullable)return null;var s=x as string;Need(s!=null&&s.Length<=max&&s.IndexOf('\0')<0,k);return s;
    }
    static long Integer(Dictionary<string,object> d,string k,long min,long max){object x=d[k];Need(x is int||x is long,k);long n=Convert.ToInt64(x);Need(n>=min&&n<=max,k);return n;}
    static bool Bool(Dictionary<string,object> d,string k){Need(d[k] is bool,k);return (bool)d[k];}
    static string Date(Dictionary<string,object> d,string k,bool nullable=false){string s=Str(d,k,10,nullable);if(s!=null)ParseDay(s);return s;}
    static DateTimeOffset StampValue(string s){DateTimeOffset v;Need(s!=null&&Regex.IsMatch(s,@"^\d{4}-\d{2}-\d{2}T.*(?:Z|[+-]\d{2}:\d{2})$")&&DateTimeOffset.TryParse(s,CultureInfo.InvariantCulture,DateTimeStyles.None,out v),"timestamp");return DateTimeOffset.Parse(s,CultureInfo.InvariantCulture);}
    static HashSet<string> DaySet(Dictionary<string,object> d,string k,string from,string to){
        var result=new HashSet<string>();
        foreach(var x in Arr(d,k)){var s=x as string;Need(s!=null,k);ParseDay(s);Need((from==null||String.CompareOrdinal(s,from)>=0)&&String.CompareOrdinal(s,to)<=0&&result.Add(s),k);}
        return result;
    }
    static RangeResult ParseCapture(string json){
        Need(json!=null&&json.Length>0&&json.Length<=32*1024*1024,"size");
        var d=Obj(Serializer.DeserializeObject(json),"root");
        Keys(d,"schema_version provider source_id run_id started_at finished_at timezone currency request observed status stop_reason source_end_confirmed coverage daily_totals rows","quiet foreground_unchanged");
        Need(Integer(d,"schema_version",1,1)==1,"version");
        var r=new RangeResult{Provider=Label(Str(d,"provider")),Source=Label(Str(d,"source_id")),Run=Label(Str(d,"run_id")),Started=Str(d,"started_at"),Finished=Str(d,"finished_at"),Timezone=Str(d,"timezone"),Currency=Str(d,"currency",3,true),Reason=Str(d,"stop_reason",1024),Status=Str(d,"status"),EndConfirmed=Bool(d,"source_end_confirmed")};
        Need(StampValue(r.Finished)>=StampValue(r.Started),"timestamp order");
        Need(Regex.IsMatch(r.Timezone,@"^(?:UTC|[A-Za-z_]+(?:/[A-Za-z0-9_+-]+)+)$"),"timezone");
        Need(r.Currency==null||RegexCurrency(r.Currency),"currency");
        Need(new[]{"complete","partial","waiting","failed"}.Contains(r.Status),"status");r.Complete=r.Status=="complete";
        if(d.ContainsKey("quiet"))Bool(d,"quiet");if(d.ContainsKey("foreground_unchanged")){bool unchanged=Bool(d,"foreground_unchanged");Need(unchanged||!r.Complete,"changed foreground cannot be complete");}
        var req=Obj(d["request"],"request");Keys(req,"mode from to count");r.Mode=Str(req,"mode");r.From=Date(req,"from",true);r.To=Date(req,"to");
        r.Count=req["count"]==null?0:(int)Integer(req,"count",1,100000);
        Need((r.Mode=="date"&&r.From!=null&&r.Count==0)||(r.Mode=="all"&&r.From==null&&r.Count==0)||(r.Mode=="count"&&r.From==null&&r.Count>0),"request mode");
        Need(r.From==null||String.CompareOrdinal(r.From,r.To)<=0,"range");
        var obs=Obj(d["observed"],"observed");Keys(obs,"oldest newest loaded_count returned_count");
        var oldest=Date(obs,"oldest",true);var newest=Date(obs,"newest",true);r.Loaded=(int)Integer(obs,"loaded_count",0,1000000);
        int returned=(int)Integer(obs,"returned_count",0,100000);
        Need(returned<=r.Loaded&&(r.Count==0||returned<=r.Count),"count");
        Need(r.Loaded==0?oldest==null&&newest==null:oldest!=null&&newest!=null&&String.CompareOrdinal(oldest,newest)<=0,"observed range");
        var coverage=Obj(d["coverage"],"coverage");Keys(coverage,"verified_days partial_days unknown_days");
        r.Verified=DaySet(coverage,"verified_days",r.From,r.To);r.Partial=DaySet(coverage,"partial_days",r.From,r.To);r.Unknown=DaySet(coverage,"unknown_days",r.From,r.To);
        Need(!r.Verified.Overlaps(r.Partial)&&!r.Verified.Overlaps(r.Unknown)&&!r.Partial.Overlaps(r.Unknown),"coverage disjoint");
        if(r.Mode=="date"){int days=(ParseDay(r.To)-ParseDay(r.From)).Days+1;Need(days==r.Verified.Count+r.Partial.Count+r.Unknown.Count,"range coverage must be exhaustive");}
        Need(!r.Complete||r.Partial.Count==0&&r.Unknown.Count==0&&(r.Mode=="date"||r.EndConfirmed),"complete coverage");
        Need(!(r.Status=="waiting"||r.Status=="failed")||returned==0&&r.Verified.Count==0&&r.Partial.Count==0,"failed capture must not contain eligible records");
        Need(r.Loaded>0||r.Verified.Count==0,"no observed evidence");
        foreach(string day in r.Verified)Need(oldest!=null&&String.CompareOrdinal(day,oldest)>=0,"verified date outside observed history");
        foreach(var item in Arr(d,"daily_totals")){
            var t=Obj(item,"daily totals");Keys(t,"date currency income_minor expense_minor evidence");string day=Date(t,"date");
            Need(r.Verified.Contains(day)&&!r.Totals.ContainsKey(day),"daily total date");
            Need(Str(t,"currency",3,true)==r.Currency,"daily currency");Need(!String.IsNullOrWhiteSpace(Str(t,"evidence",256)),"daily evidence");
            r.Totals.Add(day,new[]{Integer(t,"expense_minor",0,9000000000000000L)/100m,Integer(t,"income_minor",0,9000000000000000L)/100m});
        }
        Need(r.Totals.Count==r.Verified.Count,"verified totals");
        var ids=new HashSet<string>();string prev=null;int n=0;
        foreach(var item in Arr(d,"rows")){
            var t=Obj(item,"row");Keys(t,"provider_transaction_id date time merchant category amount_minor amount_text direction currency source_ordinal");
            var row=new Row{ProviderId=Str(t,"provider_transaction_id",256,true),Date=Date(t,"date"),Time=Str(t,"time",8,true),Merchant=Str(t,"merchant",4096),Category=Str(t,"category",1024,true),AmountText=Str(t,"amount_text",256),Amount=Integer(t,"amount_minor",-9000000000000L,9000000000000L)/100m,ExplicitDirection=Str(t,"direction"),Currency=Str(t,"currency",3,true)};
            Need(row.ProviderId==null||row.ProviderId.Length>0&&ids.Add(row.ProviderId),"stable transaction ID");
            Need(ValidTime(row.Time)&&!String.IsNullOrWhiteSpace(row.Merchant)&&!String.IsNullOrWhiteSpace(row.AmountText),"row fields");
            Need(row.Currency==r.Currency,"one currency per source account");Need(new[]{"income","expense","transfer","unknown"}.Contains(row.ExplicitDirection),"direction");
            Need(row.ExplicitDirection!="expense"||row.Amount<=0,"expense sign");Need(row.ExplicitDirection!="income"||row.Amount>=0,"income sign");
            Need(Integer(t,"source_ordinal",1,100000)==++n,"ordinal");
            Need(oldest!=null&&String.CompareOrdinal(row.Date,oldest)>=0&&String.CompareOrdinal(row.Date,newest)<=0&&(prev==null||String.CompareOrdinal(row.Date,prev)<=0),"row date order");
            Need(r.Verified.Contains(row.Date)||r.Partial.Contains(row.Date),"row coverage");prev=row.Date;r.Rows.Add(row);
        }
        Need(n==returned,"returned count");
        var groups=r.Rows.GroupBy(x=>x.Date).ToDictionary(g=>g.Key,g=>g.ToList());
        foreach(var day in r.Verified){List<Row> rows;if(!groups.TryGetValue(day,out rows))rows=new List<Row>();Need(Reconciles(rows,r.Totals[day]),"daily reconciliation");}
        r.Hash=Hash(J(d));return r;
    }
    static int IngestFile(Args a){
        string file=a.Get("--file");if(file==null)throw new ArgumentException("Required --file");
        var fi=new FileInfo(file);Need(fi.Exists&&fi.Length<=32*1024*1024,"file size");
        var r=ParseCapture(File.ReadAllText(fi.FullName,new UTF8Encoding(false,true)));return Persist(r,PathFor(a));
    }
    static int Persist(RangeResult r,string path){
        string source=r.Provider+":"+r.Source, run=Hash(source+"\n"+r.Run);
        if(r.Status=="waiting"||r.Status=="failed"){Console.WriteLine(J(new{status=r.Status,run_id=r.Run,stop_reason=r.Reason}));return 2;}
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using(var syncLock=new FileStream(path+".sync.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
        using(var d=new Db(path,true)){
            Schema(d);d.Run("BEGIN IMMEDIATE");
            try{
                var prior=d.Run("SELECT payload_hash,status FROM capture_receipts WHERE run_id=?",run);
                if(prior.Count>0){Need(TextVal(prior[0],"payload_hash")==r.Hash,"run ID reused with different payload");d.Run("COMMIT");string previous=TextVal(prior[0],"status");Console.WriteLine(J(new{status=previous,duplicate_run=true,added_rows=0,run_id=r.Run}));return previous=="complete"?0:3;}
                var known=d.Run("SELECT DISTINCT currency,timezone FROM capture_receipts WHERE source_id=?",source);
                Need(known.All(x=>TextVal(x,"currency")==r.Currency&&TextVal(x,"timezone")==r.Timezone),"source currency/timezone changed");
                // Reject stable identifiers moving between dates instead of silently duplicating them.
                foreach(var row in r.Rows.Where(x=>x.ProviderId!=null)){
                    Need(d.Count("SELECT count(*) AS n FROM transactions t JOIN daily_snapshots s ON s.snapshot_id=t.snapshot_id WHERE s.source_id=? AND s.is_current=1 AND t.provider_transaction_id=? AND t.date<>?",source,row.ProviderId,row.Date)==0,"transaction ID moved to another day");
                }
                StartRun(d,run,source,r.Mode,r.From,r.To,r.Count);
                var stat=Apply(d,run,source,r,r.From,r.To,r.Currency);
                string status=r.Complete&&stat.partial_days==0&&stat.conflict_days==0?"complete":"partial";
                EndRun(d,run,status,r.Reason,r,stat.verified_days);
                d.Run("UPDATE sync_runs SET started_at=?,finished_at=?,observed_count=? WHERE run_id=?",r.Started,r.Finished,r.Loaded,run);
                d.Run("INSERT INTO capture_receipts VALUES(?,?,?,?,?,?,?,?)",run,source,1,r.Run,r.Hash,r.Currency,status,r.Timezone);
                d.Run("COMMIT");
                Console.WriteLine(J(new{status,source,run_id=r.Run,stop_reason=r.Reason,stats=stat,unknown_days=r.Unknown.Count}));return status=="complete"?0:3;
            }catch{d.Run("ROLLBACK");throw;}
        }
    }
    static string ProviderPath(string p){return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"xledger-"+Label(p)+".exe");}
    static string ReadBounded(StreamReader reader,int limit){var b=new StringBuilder();char[] buf=new char[8192];int n;while((n=reader.Read(buf,0,buf.Length))>0){if(b.Length+n>limit)throw new InvalidOperationException("Provider response exceeded size limit");b.Append(buf,0,n);}return b.ToString();}
    static int InvokeProvider(Args a,bool init){
        a.Only("--db","--provider","--source","--from","--to","--days","--count","--all","--overlap-days","--quiet","--json");
        string p=Label(a.Get("--provider")),s=Label(a.Get("--source")),path=PathFor(a);
        string to=a.Get("--to",Iso(ChinaToday()));var td=ParseDay(to);if(td>ChinaToday())throw new ArgumentException("Future date");
        string from=a.Get("--from");int count=a.Int("--count",0,1,100000);
        if(init){Need((from!=null?1:0)+(a.Has("--days")?1:0)+(a.Has("--count")?1:0)+(a.Has("--all")?1:0)==1,"initial range");Need(!a.Has("--overlap-days"),"init overlap");}
        else {Need(!a.Has("--days")&&!a.Has("--count")&&!a.Has("--all"),"sync range");using(var d=new Db(path,false)){RequireSchema(d);string source=p+":"+s;Need(d.Count("SELECT count(*) AS n FROM capture_receipts WHERE source_id=?",source)>0,"source not initialized");if(from==null)from=SyncFrom(d,source,a.Int("--overlap-days",7,1,365));}}
        if(a.Has("--days"))from=Iso(td.AddDays(-a.Int("--days",0,1,40000)+1));
        if(from!=null)Need(ParseDay(from)<=td,"range");
        if(count>0)Need(!a.Has("--to"),"count end date");
        string exe=ProviderPath(p);if(!File.Exists(exe))throw new InvalidOperationException("Provider is not installed beside xledger.exe");
        // Only safe identifiers, fixed command words, and validated dates/numbers reach the argv string.
        string options="capture --source "+s+(from!=null?" --from "+from:count>0?" --count "+count:" --all")+(count==0?" --to "+to:"")+(a.Has("--quiet")?" --quiet":"");
        var start=new ProcessStartInfo(exe,options){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=new UTF8Encoding(false,true),StandardErrorEncoding=new UTF8Encoding(false),CreateNoWindow=true,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory};
        using(var proc=Process.Start(start)){
            var output=Task.Factory.StartNew(()=>ReadBounded(proc.StandardOutput,32*1024*1024));
            var error=Task.Factory.StartNew(()=>{string line;while((line=proc.StandardError.ReadLine())!=null){if(!a.Has("--quiet"))Console.Error.WriteLine(line);} });
            var clock=Stopwatch.StartNew();
            while(!proc.WaitForExit(200)){
                if(output.IsFaulted||error.IsFaulted||clock.Elapsed.TotalMinutes>30){proc.Kill();proc.WaitForExit();throw new InvalidOperationException("Provider output failure or timeout");}
            }
            if(!Task.WaitAll(new Task[]{output,error},10000))throw new InvalidOperationException("Provider did not close output");
            if(proc.ExitCode!=0&&proc.ExitCode!=3&&proc.ExitCode!=2)throw new InvalidOperationException("Provider failed");
            if(String.IsNullOrWhiteSpace(output.Result))throw new InvalidOperationException("Provider returned no capture");
            var r=ParseCapture(output.Result);
            Need(r.Provider==p&&r.Source==s&&r.From==from&&r.To==to&&r.Count==count,"provider response scope");
            Need(proc.ExitCode==(r.Status=="complete"?0:r.Status=="partial"?3:2),"provider exit code");
            return Persist(r,path);
        }
    }
    static void ProtocolTests(){
        string good=J(new{schema_version=1,provider="synthetic",source_id="wallet",run_id="test-1",started_at="2026-01-01T00:00:00Z",finished_at="2026-01-01T00:00:01Z",timezone="UTC",currency="USD",request=new{mode="date",from="2026-01-01",to="2026-01-01",count=(int?)null},observed=new{oldest="2026-01-01",newest="2026-01-01",loaded_count=2,returned_count=2},status="complete",stop_reason="fixture",source_end_confirmed=false,coverage=new{verified_days=new[]{"2026-01-01"},partial_days=new string[0],unknown_days=new string[0]},daily_totals=new[]{new{date="2026-01-01",currency="USD",income_minor=0,expense_minor=240,evidence="synthetic totals"}},rows=Enumerable.Range(1,2).Select(i=>new{provider_transaction_id=(string)null,date="2026-01-01",time=(string)null,merchant="Sample",category=(string)null,amount_minor=-120,amount_text="1.20",direction="expense",currency="USD",source_ordinal=i}).ToArray()});
        var r=ParseCapture(good);Assert(r.Rows.Count==2&&r.Verified.Count==1&&r.Currency=="USD","protocol fixture");
        foreach(var bad in new[]{good.Replace("\"schema_version\":1","\"schema_version\":2"),good.Replace("\"expense_minor\":240","\"expense_minor\":241"),good.Replace("\"returned_count\":2","\"returned_count\":1"),good.Replace("\"source_ordinal\":2","\"source_ordinal\":1"),good.Replace("\"amount_minor\":-120","\"amount_minor\":-120.5"),good.Replace("\"direction\":\"expense\"","\"direction\":\"income\""),good.Substring(0,good.Length-4)}){
            bool rejected=false;try{ParseCapture(bad);}catch{rejected=true;}Assert(rejected,"reject malformed capture");
        }
        string folder=Path.Combine(Path.GetTempPath(),"xledger-protocol-"+Id());Directory.CreateDirectory(folder);string path=Path.Combine(folder,"test.sqlite");
        Assert(Persist(r,path)==0,"independent ingest");Assert(Persist(r,path)==0,"repeat capture");
        Assert(Persist(ParseCapture(good.Replace("\"provider\":\"synthetic\"","\"provider\":\"second\"").Replace("\"USD\"","\"CNY\"")),path)==0,"second provider");
        bool conflict=false;try{Persist(ParseCapture(good.Replace("\"merchant\":\"Sample\"","\"merchant\":\"Changed\"")),path);}catch(ArgumentException){conflict=true;}Assert(conflict,"same ID changed payload");
        using(var d=new Db(path,false)){Assert(QueryRows(d,"synthetic:wallet","2026-01-01","2026-01-01",null).Count==2,"duplicate multiplicity");Assert(QueryRows(d,"second:wallet","2026-01-01","2026-01-01",null).Count==2,"namespace isolation");Assert(d.Count("SELECT count(*) AS n FROM capture_receipts")==2,"receipt count");}
        foreach(var f in new[]{path,path+"-wal",path+"-shm",path+".sync.lock"})if(File.Exists(f))File.Delete(f);
        Directory.Delete(folder,false);Console.WriteLine("PASS: 15 protocol assertions (synthetic, isolated providers)");
    }
}
}
