using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Text.RegularExpressions;

namespace XLedger {
internal sealed class Row { public string Date,Time,Category,Merchant,AmountText,ExplicitDirection,ProviderId,Currency; public decimal Amount; public int OriginalOrdinal; public string ObservationId; }
internal static partial class Program {
    const string Version="0.6.0";
    static JavaScriptSerializer Serializer=new JavaScriptSerializer{MaxJsonLength=32*1024*1024,RecursionLimit=32};
    static string J(object o){return Serializer.Serialize(o);}
    static string Id(){return Guid.NewGuid().ToString("N");}
    static string Stamp(){return DateTimeOffset.Now.ToString("o");}
    static string Iso(DateTime dt){return dt.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}
    static DateTime ChinaToday(){return DateTime.UtcNow.AddHours(8).Date;}
    static long Fen(decimal n){return checked((long)decimal.Round(n*100m,0,MidpointRounding.AwayFromZero));}
    static string TextVal(Dictionary<string,object> r,string key){return r.ContainsKey(key)&&r[key]!=null?Convert.ToString(r[key],CultureInfo.InvariantCulture):null;}
    static long Num(Dictionary<string,object> r,string key){return Convert.ToInt64(r[key],CultureInfo.InvariantCulture);}
    static string Hash(string input){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(input))).Replace("-","").ToLowerInvariant();}
    static string Finger(Row r){return Hash(J(new[]{r.Date,r.Time,r.Category,r.Merchant,r.AmountText,Fen(r.Amount).ToString(CultureInfo.InvariantCulture),Direction(r),r.Currency,r.ProviderId}));}
    static string Direction(Row r){return r.ExplicitDirection??((r.AmountText??"").StartsWith("-")?"expense":(r.AmountText??"").StartsWith("+")?"income":"unknown");}
    static string DayHash(List<Row> rows){return Hash(J(rows.Select(Finger).OrderBy(x=>x,StringComparer.Ordinal).ToArray()));}
    static bool Contained(List<string> old,List<string> next){
        var counts=next.GroupBy(x=>x).ToDictionary(g=>g.Key,g=>g.Count());
        foreach(var g in old.GroupBy(x=>x)){int n;if(!counts.TryGetValue(g.Key,out n)||n<g.Count())return false;}
        return true;
    }
    sealed class Args {
        readonly Dictionary<string,string> map=new Dictionary<string,string>(StringComparer.Ordinal);
        public string Cmd; public List<string> Pos=new List<string>();
        public Args(string[] a){
            Cmd=a.Length==0?"help":a[0];
            var flags=new HashSet<string>{"--all","--quiet","--json","--help","--no-scroll","--synthetic","--probe","--confirm","--all-sources","--dry-run","--scheduled"};
            for(int i=1;i<a.Length;i++){
                string k=a[i];if(!k.StartsWith("--")){Pos.Add(k);continue;}if(map.ContainsKey(k))throw new ArgumentException("未知或重复参数。");
                if(flags.Contains(k))map[k]="true";
                else {if(i+1>=a.Length||a[i+1].StartsWith("--"))throw new ArgumentException("参数缺少值："+k);map[k]=a[++i];}
            }
        }
        public void Set(string k,string v){if(map.ContainsKey(k))throw new ArgumentException("Duplicate argument "+k);map[k]=v;} public void Remove(string k){map.Remove(k);} public bool Has(string k){return map.ContainsKey(k);}
        public string Get(string k,string d=null){string v;return map.TryGetValue(k,out v)?v:d;}
        public int Int(string k,int def,int min,int max){string s=Get(k);int n;if(s==null)return def;if(!int.TryParse(s,out n)||n<min||n>max)throw new ArgumentException("参数超出范围："+k);return n;}
        public void Only(params string[] keys){var allowed=new HashSet<string>(keys);foreach(var k in map.Keys)if(!allowed.Contains(k))throw new ArgumentException("不支持的参数："+k);}
    }
    static DateTime ParseDay(string s){DateTime d;if(!DateTime.TryParseExact(s,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out d)||d.Year<2000||d.Year>2100)throw new ArgumentException("日期使用 YYYY-MM-DD。");return d.Date;}
    static string DefaultDb(){return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data","ledger.sqlite");}
    static string PathFor(Args a){return Path.GetFullPath(a.Get("--db",DefaultDb()));}
    static void Schema(Db d) {
        long v=d.Count("SELECT user_version AS n FROM pragma_user_version");
        if(v==3){AddObservationSchema(d);return;}
        if(v==2){
            d.BackupTo(d.PathName+".pre-v3-"+Id()+".sqlite");
            d.Run("BEGIN IMMEDIATE");try{
                d.Run("ALTER TABLE transactions RENAME TO transactions_v2");
                d.Run("CREATE TABLE transactions(record_id TEXT PRIMARY KEY,snapshot_id TEXT NOT NULL REFERENCES daily_snapshots(snapshot_id),source_ordinal INTEGER NOT NULL,date TEXT NOT NULL,time TEXT,source_category TEXT,merchant TEXT,amount_text TEXT,amount_minor INTEGER,direction TEXT NOT NULL,currency TEXT,provider_transaction_id TEXT,row_fingerprint TEXT NOT NULL,occurrence_index INTEGER NOT NULL,UNIQUE(snapshot_id,source_ordinal),UNIQUE(snapshot_id,row_fingerprint,occurrence_index))");
                d.Run("INSERT INTO transactions SELECT * FROM transactions_v2");d.Run("DROP TABLE transactions_v2");d.Run("CREATE INDEX transactions_date ON transactions(date,source_category)");
                AddObservationSchema(d);d.Run("PRAGMA user_version=3");d.Run("COMMIT");}catch{d.Run("ROLLBACK");throw;}return;
        }
        if(v!=0)throw new InvalidOperationException("数据库版本不兼容，不会自动覆盖。");
        d.Run("PRAGMA journal_mode=WAL");
        d.Run("BEGIN IMMEDIATE");
        try{
            d.Run("CREATE TABLE IF NOT EXISTS sync_runs(run_id TEXT PRIMARY KEY,source_id TEXT NOT NULL,mode TEXT NOT NULL,requested_from TEXT,requested_to TEXT,requested_count INTEGER,started_at TEXT NOT NULL,finished_at TEXT,status TEXT NOT NULL,stop_reason TEXT,observed_from TEXT,observed_to TEXT,observed_count INTEGER,verified_days INTEGER)");
            d.Run("CREATE TABLE IF NOT EXISTS daily_snapshots(snapshot_id TEXT PRIMARY KEY,source_id TEXT NOT NULL,day TEXT NOT NULL,run_id TEXT NOT NULL REFERENCES sync_runs(run_id),revision INTEGER NOT NULL,state TEXT NOT NULL,row_count INTEGER NOT NULL,source_income_minor INTEGER NOT NULL,source_expense_minor INTEGER NOT NULL,unknown_count INTEGER NOT NULL,content_hash TEXT NOT NULL,observed_at TEXT NOT NULL,is_current INTEGER NOT NULL CHECK(is_current IN(0,1)),UNIQUE(source_id,day,revision))");
            d.Run("CREATE UNIQUE INDEX IF NOT EXISTS one_current ON daily_snapshots(source_id,day) WHERE is_current=1");
            d.Run("CREATE TABLE IF NOT EXISTS transactions(record_id TEXT PRIMARY KEY,snapshot_id TEXT NOT NULL REFERENCES daily_snapshots(snapshot_id),source_ordinal INTEGER NOT NULL,date TEXT NOT NULL,time TEXT,source_category TEXT,merchant TEXT,amount_text TEXT,amount_minor INTEGER,direction TEXT NOT NULL,currency TEXT,provider_transaction_id TEXT,row_fingerprint TEXT NOT NULL,occurrence_index INTEGER NOT NULL,UNIQUE(snapshot_id,source_ordinal),UNIQUE(snapshot_id,row_fingerprint,occurrence_index))");
            d.Run("CREATE TABLE IF NOT EXISTS capture_receipts(run_id TEXT PRIMARY KEY,source_id TEXT NOT NULL,protocol_version INTEGER NOT NULL,original_run_id TEXT NOT NULL,payload_hash TEXT NOT NULL,currency TEXT,status TEXT NOT NULL,timezone TEXT NOT NULL)");
            d.Run("CREATE INDEX IF NOT EXISTS transactions_date ON transactions(date,source_category)");
            d.Run("CREATE TABLE IF NOT EXISTS staged_snapshots(staging_id TEXT PRIMARY KEY,run_id TEXT NOT NULL REFERENCES sync_runs(run_id),source_id TEXT NOT NULL,day TEXT NOT NULL,payload_json TEXT NOT NULL,state TEXT NOT NULL,reason TEXT NOT NULL,observed_at TEXT NOT NULL,UNIQUE(run_id,day))");
            AddObservationSchema(d);d.Run("PRAGMA user_version=3");d.Run("COMMIT");
        }catch{d.Run("ROLLBACK");throw;}
    }
    static void AddObservationSchema(Db d){
        d.Run("CREATE TABLE IF NOT EXISTS observations(source_id TEXT NOT NULL,run_id TEXT NOT NULL REFERENCES sync_runs(run_id),ordinal INTEGER NOT NULL,observation_id TEXT NOT NULL PRIMARY KEY,day TEXT,payload_json TEXT NOT NULL,state TEXT NOT NULL,UNIQUE(source_id,run_id,ordinal))");
        d.Run("CREATE INDEX IF NOT EXISTS observation_source_day ON observations(source_id,day,state)");
        d.Run("CREATE TABLE IF NOT EXISTS day_verifications(source_id TEXT NOT NULL,day TEXT NOT NULL,run_id TEXT NOT NULL REFERENCES sync_runs(run_id),verified_at TEXT NOT NULL,PRIMARY KEY(source_id,day))");
        d.Run("CREATE TABLE IF NOT EXISTS capture_details(run_id TEXT PRIMARY KEY REFERENCES sync_runs(run_id),semantics TEXT NOT NULL,ordering TEXT NOT NULL,metadata_json TEXT NOT NULL)");
        d.Run("CREATE TABLE IF NOT EXISTS collector_bindings(exe_path TEXT NOT NULL COLLATE NOCASE,account TEXT NOT NULL,source_id TEXT NOT NULL,exe_hash TEXT NOT NULL,PRIMARY KEY(exe_path,account))");
        d.Run("CREATE TABLE IF NOT EXISTS event_records(source_id TEXT NOT NULL,provider_id TEXT NOT NULL,day TEXT NOT NULL,fingerprint TEXT NOT NULL,observation_id TEXT NOT NULL REFERENCES observations(observation_id),PRIMARY KEY(source_id,provider_id))");
        d.Run("CREATE TABLE IF NOT EXISTS observation_resolutions(resolution_id TEXT PRIMARY KEY,observation_id TEXT NOT NULL REFERENCES observations(observation_id),day TEXT NOT NULL,evidence TEXT NOT NULL,confirmed_at TEXT NOT NULL)");
        d.Run("CREATE TABLE IF NOT EXISTS record_links(record_id TEXT PRIMARY KEY REFERENCES transactions(record_id),prior_record_id TEXT NOT NULL REFERENCES transactions(record_id),evidence TEXT NOT NULL)");
        d.Run("CREATE TABLE IF NOT EXISTS observation_links(observation_id TEXT PRIMARY KEY REFERENCES observations(observation_id),record_id TEXT NOT NULL REFERENCES transactions(record_id))");d.Run("CREATE INDEX IF NOT EXISTS observation_record ON observation_links(record_id)");
    }
    static void RequireSchema(Db d){if(d.Count("SELECT user_version AS n FROM pragma_user_version")!=3)throw new InvalidOperationException("数据库需由写入命令升级后读取。");}
    static string Source(Db d,Args a,bool init){
        string s=a.Get("--source");if(a.Has("--provider")){if(s==null)throw new ArgumentException("--provider requires --source");s=Label(a.Get("--provider"))+":"+Label(s);}var known=d.Run("SELECT DISTINCT source_id FROM sync_runs ORDER BY source_id").Select(x=>TextVal(x,"source_id")).ToList();
        if(s==null && known.Count==1)s=known[0];
        if(s!=null&&!s.Contains(":")&&!known.Contains(s)){var aliases=known.Where(x=>x.StartsWith(s+":",StringComparison.Ordinal)).ToList();if(aliases.Count==1)s=aliases[0];else if(aliases.Count>1)throw new ArgumentException("Multiple source accounts, use provider:account");}
        if(s==null)throw new ArgumentException("请使用 --provider 和 --source 指定来源，或使用完整 provider:source_id。");
        if(s.Length>130||String.IsNullOrWhiteSpace(s))throw new ArgumentException("来源名无效。");
        if(!init&&!known.Contains(s))throw new InvalidOperationException("该来源尚未初始化。");
        return s;
    }
    static void StartRun(Db d,string id,string source,string mode,string from,string to,int count){
        d.Run("INSERT INTO sync_runs(run_id,source_id,mode,requested_from,requested_to,requested_count,started_at,status) VALUES(?,?,?,?,?,?,?,?)",id,source,mode,from,to,count>0?(object)count:null,Stamp(),"running");
    }
    static void EndRun(Db d,string id,string state,string reason,RangeResult r,int days){
        d.Run("UPDATE sync_runs SET finished_at=?,status=?,stop_reason=?,observed_from=?,observed_to=?,observed_count=?,verified_days=? WHERE run_id=?",Stamp(),state,reason,r.Rows.Count>0?r.Rows.Last().Date:null,r.Rows.Count>0?r.Rows.First().Date:null,r.Rows.Count,days,id);
    }
    static object RowDto(Row r){return new {date=r.Date,time=r.Time,category=r.Category,merchant=r.Merchant,amount_text=r.AmountText,amount_minor=Fen(r.Amount),direction=Direction(r),currency=r.Currency,provider_transaction_id=r.ProviderId};}
    static void Stage(Db d,string run,string source,string day,List<Row> rows,string state,string reason,decimal[] totals=null,string baseSnapshot=null,string currency=null){
        string payload=J(new{base_snapshot_id=baseSnapshot,currency,rows=rows.Select(RowDto).ToArray(),source_expense_minor=totals==null?(long?)null:Fen(totals[0]),source_income_minor=totals==null?(long?)null:Fen(totals[1])});
        d.Run("INSERT INTO staged_snapshots(staging_id,run_id,source_id,day,payload_json,state,reason,observed_at) VALUES(?,?,?,?,?,?,?,?)",Id(),run,source,day,payload,state,reason,Stamp());
    }
    sealed class ApplyStats {public int verified_days,unchanged_days,new_days,changed_days,added_rows,partial_days,conflict_days;}
    static bool Reconciles(List<Row> rows,decimal[] totals){
        return totals!=null && rows.Where(r=>Direction(r)=="expense").Sum(r=>Math.Abs(Fen(r.Amount)))==Fen(totals[0]) && rows.Where(r=>Direction(r)=="income").Sum(r=>Math.Abs(Fen(r.Amount)))==Fen(totals[1]);
    }
    static void MarkVerified(Db d,string run,string source,string day){
        d.Run("INSERT OR REPLACE INTO day_verifications(source_id,day,run_id,verified_at) VALUES(?,?,?,?)",source,day,run,Stamp());
        d.Run("UPDATE staged_snapshots SET state='superseded' WHERE source_id=? AND day=? AND state IN('partial','conflict') AND run_id<>?",source,day,run);

    }
    static void ApplyDay(Db d,string run,string source,string day,List<Row> rows,decimal[] totals,bool verified,string currency,ApplyStats stat,bool allowReplace=false){
        foreach(var row in rows)row.Currency=currency;
        if(!verified||!Reconciles(rows,totals)){Stage(d,run,source,day,rows,"partial","日期边界或日小计未确认",totals,null,currency);stat.partial_days++;return;}
        string hash=DayHash(rows);
        var old=d.Run("SELECT snapshot_id,run_id,revision,content_hash,row_count,source_income_minor,source_expense_minor FROM daily_snapshots WHERE source_id=? AND day=? AND is_current=1",source,day);
        int rev=1;var links=new Dictionary<int,string>();
        if(old.Count>0){
            var prior=old[0];rev=(int)Num(prior,"revision")+1;
            if(TextVal(prior,"content_hash")==hash && Num(prior,"row_count")==rows.Count && Num(prior,"source_expense_minor")==Fen(totals[0])&&Num(prior,"source_income_minor")==Fen(totals[1])){MarkVerified(d,run,source,day);ResolvePendingDay(d,source,run,day,rows);stat.verified_days++;stat.unchanged_days++;return;}
            var previous=PriorRows(d,TextVal(prior,"snapshot_id"));
            var order=d.Run("SELECT ordering FROM capture_details WHERE run_id IN (?,?)",TextVal(prior,"run_id"),run);
            bool stable=order.Count==2&&order.All(x=>TextVal(x,"ordering")=="stable");
            var matched=MatchPrior(previous,rows,stable,out links);
            if(!allowReplace&&!matched){Stage(d,run,source,day,rows,"conflict","已验证交易减少或替换，等待独立核对",totals,TextVal(prior,"snapshot_id"),currency);stat.conflict_days++;return;}
            stat.changed_days++;stat.added_rows+=Math.Max(0,rows.Count-previous.Count);
        }else{stat.new_days++;stat.added_rows+=rows.Count;}
        var snapshot=Id();d.Run("UPDATE daily_snapshots SET is_current=0 WHERE source_id=? AND day=? AND is_current=1",source,day);
        d.Run("INSERT INTO daily_snapshots(snapshot_id,source_id,day,run_id,revision,state,row_count,source_income_minor,source_expense_minor,unknown_count,content_hash,observed_at,is_current) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,1)",snapshot,source,day,run,rev,"verified",rows.Count,Fen(totals[1]),Fen(totals[0]),rows.Count(x=>Direction(x)=="unknown"),hash,Stamp());
        var seen=new Dictionary<string,int>();int ordinal=0;
        foreach(var r in rows) {
            string fp=Finger(r);int occurrence;seen.TryGetValue(fp,out occurrence);seen[fp]=++occurrence;
            string recordId=Id();
            d.Run("INSERT INTO transactions(record_id,snapshot_id,source_ordinal,date,time,source_category,merchant,amount_text,amount_minor,direction,currency,provider_transaction_id,row_fingerprint,occurrence_index) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?)",recordId,snapshot,++ordinal,r.Date,r.Time,r.Category,r.Merchant,r.AmountText,Fen(r.Amount),Direction(r),currency,r.ProviderId,fp,occurrence);
            if(r.ObservationId!=null)d.Run("INSERT OR IGNORE INTO observation_links VALUES(?,?)",r.ObservationId,recordId);string prev;if(links.TryGetValue(ordinal-1,out prev))d.Run("INSERT INTO record_links VALUES(?,?,?)",recordId,prev,"unique compatible match");
        }
        MarkVerified(d,run,source,day);ResolvePendingDay(d,source,run,day,rows);stat.verified_days++;
    }
    static ApplyStats Apply(Db d,string run,string source,RangeResult result,string from,string to,string currency){
        var stat=new ApplyStats();
        var grouped=result.Rows.Where(r=>(from==null||String.CompareOrdinal(r.Date,from)>=0)&&String.CompareOrdinal(r.Date,to)<=0).GroupBy(r=>r.Date).ToDictionary(g=>g.Key,g=>g.ToList());
        // Only dates explicitly certified by the provider may be empty.
        foreach(string day in result.Verified)if(!grouped.ContainsKey(day))grouped[day]=new List<Row>();
        foreach(string day in result.Partial)if(!grouped.ContainsKey(day))grouped[day]=new List<Row>();
        foreach(var g in grouped.OrderBy(x=>x.Key)){
            decimal[] totals;result.Totals.TryGetValue(g.Key,out totals);
            ApplyDay(d,run,source,g.Key,g.Value,totals,result.Verified.Contains(g.Key),currency,stat);
        }
        return stat;
    }
    static List<Dictionary<string,object>> CurrentDays(Db d,string s){return d.Run("SELECT day,row_count,source_income_minor,source_expense_minor,unknown_count,observed_at FROM daily_snapshots WHERE source_id=? AND is_current=1 ORDER BY day",s);}
    static string SyncFrom(Db d,string source,int overlap){
        var days=CurrentDays(d,source).Select(x=>TextVal(x,"day")).ToList();
        var starts=d.Run("SELECT requested_from,observed_from FROM sync_runs WHERE source_id=?",source).SelectMany(x=>new[]{TextVal(x,"requested_from"),TextVal(x,"observed_from")}).Where(x=>x!=null).ToList();
        starts.AddRange(days);
        if(starts.Count==0)throw new InvalidOperationException("没有日期锚点，请明确指定补采起始日期。");
        DateTime min=ParseDay(starts.OrderBy(x=>x,StringComparer.Ordinal).First());if(days.Count==0)return Iso(min);
        DateTime last=ParseDay(days.Last()),from=last.AddDays(-overlap+1);if(from<min)from=min;
        var set=new HashSet<string>(days);for(DateTime t=min;t<=last;t=t.AddDays(1))if(!set.Contains(Iso(t))){if(t<from)from=t;break;}
        var staged=d.Run("SELECT min(day) AS day FROM staged_snapshots WHERE source_id=? AND state IN('partial','conflict')",source);
        if(staged.Count>0&&TextVal(staged[0],"day")!=null){var earliest=ParseDay(TextVal(staged[0],"day"));if(earliest<from)from=earliest;}
        return Iso(from);
    }
    static int Capture(Args a,bool init){return InvokeProvider(a,init);}
    static bool RegexCurrency(string s){return System.Text.RegularExpressions.Regex.IsMatch(s,@"^[A-Z]{3}$");}
    static object Coverage(Db d,string source,DateTime from,DateTime to){
        var days=d.Run("SELECT day,observed_at FROM daily_snapshots WHERE source_id=? AND is_current=1 AND day BETWEEN ? AND ? ORDER BY day",source,Iso(from),Iso(to));
        HashSet<string> found=new HashSet<string>(days.Select(x=>TextVal(x,"day")));var missing=new List<string>();
        for(DateTime t=from;t<=to;t=t.AddDays(1))if(!found.Contains(Iso(t)))missing.Add(Iso(t));
        return new{complete=missing.Count==0,covered_days=days.Count,unknown_days=missing,as_of=days.Count==0?null:TextVal(days.Last(),"observed_at")};
    }
    static List<Dictionary<string,object>> QueryRows(Db d,string source,string from,string to,string cat){
        const string select="SELECT t.record_id,t.date,t.time,t.source_category AS category,t.merchant,t.amount_text,t.amount_minor,t.direction,t.currency,t.provider_transaction_id FROM transactions t JOIN daily_snapshots s ON t.snapshot_id=s.snapshot_id WHERE s.is_current=1 AND s.source_id=? AND t.date BETWEEN ? AND ?";
        return cat==null?d.Run(select+" ORDER BY t.date DESC,t.source_ordinal",source,from,to):d.Run(select+" AND t.source_category=? ORDER BY t.date DESC,t.source_ordinal",source,from,to,cat);
    }
    static int ReadData(Args a){
        a.Only("--db","--provider","--source","--from","--to","--category","--month","--json","--format","--out");
        string path=PathFor(a);
        using(var d=new Db(path,false)){
            RequireSchema(d);if(a.Cmd=="status"&&!a.Has("--source")&&!a.Has("--provider")){Console.WriteLine(J(new{sources=d.Run("SELECT c.source_id,count(DISTINCT CASE WHEN s.is_current=1 THEN s.day END) AS verified_days FROM (SELECT DISTINCT source_id FROM capture_receipts) c LEFT JOIN daily_snapshots s ON c.source_id=s.source_id GROUP BY c.source_id ORDER BY c.source_id")}));return 0;}string source=Source(d,a,false);
            if(a.Cmd=="status"){
                var last=d.Run("SELECT run_id,status,stop_reason,requested_from,requested_to,observed_count,finished_at,verified_days FROM sync_runs WHERE source_id=? ORDER BY started_at DESC LIMIT 1",source);
                var covered=CurrentDays(d,source);Console.WriteLine(J(new{source,verified_day_count=covered.Count,first_day=covered.Count==0?null:TextVal(covered.First(),"day"),last_day=covered.Count==0?null:TextVal(covered.Last(),"day"),latest_run=last,staged_count=d.Count("SELECT count(*) AS n FROM staged_snapshots WHERE source_id=?",source)}));return 0;
            }
            if(a.Cmd=="staged"){
                Console.WriteLine(J(d.Run("SELECT staging_id,day,state,reason,observed_at FROM staged_snapshots WHERE source_id=? ORDER BY observed_at DESC",source)));return 0;
            }
            DateTime end=ParseDay(a.Get("--to",Iso(ChinaToday()))),start=ParseDay(a.Get("--from",Iso(end.AddDays(-29))));
            if(a.Has("--month")){start=ParseDay(a.Get("--month")+"-01");end=start.AddMonths(1).AddDays(-1);}
            if(start>end)throw new ArgumentException("范围无效。");
            string f=Iso(start),t=Iso(end);object coverage=Coverage(d,source,start,end);
            var rows=QueryRows(d,source,f,t,a.Get("--category"));
            if(a.Cmd=="summary"){
                var groups=rows.GroupBy(x=>new{category=TextVal(x,"category"),direction=TextVal(x,"direction"),currency=TextVal(x,"currency")}).Select(g=>new{g.Key.category,g.Key.direction,g.Key.currency,count=g.Count(),amount_minor=g.Sum(x=>Num(x,"amount_minor"))}).ToArray();
                Console.WriteLine(J(new{source,from=f,to=t,coverage,groups}));return 0;
            }
            if(a.Cmd=="audit"){
                int mismatch=0,checkedDays=0;
                foreach(var snap in d.Run("SELECT * FROM daily_snapshots WHERE is_current=1 AND source_id=? AND day BETWEEN ? AND ?",source,f,t)){
                    var tx=d.Run("SELECT date,time,source_category,merchant,amount_text,amount_minor,direction,currency,provider_transaction_id,row_fingerprint,occurrence_index FROM transactions WHERE snapshot_id=? ORDER BY source_ordinal",TextVal(snap,"snapshot_id"));
                    var actual=tx.Select(x=>new Row{Date=TextVal(x,"date"),Time=TextVal(x,"time"),Category=TextVal(x,"source_category"),Merchant=TextVal(x,"merchant"),AmountText=TextVal(x,"amount_text"),Amount=Num(x,"amount_minor")/100m,ExplicitDirection=TextVal(x,"direction"),Currency=TextVal(x,"currency"),ProviderId=TextVal(x,"provider_transaction_id")}).ToList();
                    bool ok=actual.Count==Num(snap,"row_count")&&DayHash(actual)==TextVal(snap,"content_hash")&&Reconciles(actual,new decimal[]{Num(snap,"source_expense_minor")/100m,Num(snap,"source_income_minor")/100m});
                    if(!ok)mismatch++;checkedDays++;
                }
                int expected=(end-start).Days+1;
                var active=d.Count("SELECT count(*) AS n FROM staged_snapshots WHERE source_id=? AND day BETWEEN ? AND ? AND state IN('partial','conflict')",source,f,t);
                long pending=d.Count("SELECT count(*) AS n FROM observations WHERE source_id=? AND state='pending' AND (day IS NULL OR day BETWEEN ? AND ?)",source,f,t);
                var recent=d.Run("SELECT status FROM sync_runs WHERE source_id=? AND COALESCE(requested_from,observed_from,'0000-01-01')<=? AND COALESCE(requested_to,observed_to,'9999-12-31')>=? ORDER BY started_at DESC,rowid DESC LIMIT 1",source,t,f);
                bool historical=mismatch==0&&checkedDays==expected&&active==0;
                bool fresh=recent.Count>0&&TextVal(recent[0],"status")=="complete"&&pending==0&&active==0;
                bool complete=historical&&fresh;
                Console.WriteLine(J(new{source,from=f,to=t,coverage,checked_days=checkedDays,mismatched_days=mismatch,active_conflicts=active,pending_observations=pending,historical_complete=historical,freshness_complete=fresh,complete}));return complete?0:3;
            }
            if(a.Cmd=="export"){
                string fmt=a.Get("--format","csv");if(fmt!="csv"&&fmt!="json")throw new ArgumentException("format 只能为 csv 或 json。");
                string dir=Path.Combine(Path.GetDirectoryName(path),"exports");Directory.CreateDirectory(dir);
                string outPath=Path.GetFullPath(a.Get("--out",Path.Combine(dir,"ledger-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Id().Substring(0,6)+"."+fmt)));
                if(File.Exists(outPath)||(fmt=="csv"&&File.Exists(outPath+".coverage.json")))throw new InvalidOperationException("导出路径或覆盖说明已存在，不覆盖。");
                using(var stream=new FileStream(outPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var w=new StreamWriter(stream,new UTF8Encoding(true))){
                    if(fmt=="json")w.Write(J(new{source,from=f,to=t,coverage,rows}));
                    else {w.WriteLine("date,time,category,amount_text,direction,currency,merchant");foreach(var x in rows)w.WriteLine(String.Join(",",Csv(TextVal(x,"date"),false),Csv(TextVal(x,"time"),false),Csv(TextVal(x,"category"),true),Csv(TextVal(x,"amount_text"),false),Csv(TextVal(x,"direction"),true),Csv(TextVal(x,"currency"),true),Csv(TextVal(x,"merchant"),true)));}
                }
                if(fmt=="csv")File.WriteAllText(outPath+".coverage.json",J(new{source,from=f,to=t,coverage}),new UTF8Encoding(false));
                Console.WriteLine(J(new{path=outPath,count=rows.Count,coverage}));return 0;
            }
            Console.WriteLine(J(new{source,from=f,to=t,coverage,rows}));return 0;
        }
    }
    static int BackupCommand(Args a){
        a.Only("--db","--out");string path=PathFor(a);string dest=a.Get("--out");if(dest==null)throw new ArgumentException("必须指定新文件 --out。");
        using(var d=new Db(path,false)){RequireSchema(d);d.BackupTo(dest);}
        Console.WriteLine(J(new{status="ok",path=Path.GetFullPath(dest)}));return 0;
    }
    static int Doctor(Args a){
        a.Only("--db","--json","--provider");string p=a.Get("--provider");
        Console.WriteLine(J(new{version=Version,sqlite=Db.EngineVersion(),db_exists=File.Exists(PathFor(a)),provider=p,provider_installed=p==null?(bool?)null:File.Exists(ProviderPath(p))}));return 0;
    }
    static void CliHelp(){Console.WriteLine(@"xledger | local ledger
  sync COLLECTOR.exe [--source provider:account] [--days N | --from DATE --to DATE | --count N | --all] [--max-read N]
  capture COLLECTOR.exe [range options] [--out NEWFILE]
  ingest CAPTURE.json | query SOURCE | audit SOURCE | summary SOURCE | conflicts list SOURCE
  generate FORMAT SOURCE --month YYYY-MM --out FILE
  setup email | deliver email SOURCE --format csv --to ADDRESS --month YYYY-MM
  job add ID --config FILE | job list | job run ID --dry-run | job resume ID --confirm | job pause ID
  init --provider NAME --source ID (--from YYYY-MM-DD | --days N | --count N | --all) [--to YYYY-MM-DD] [--quiet] [--db PATH]
  sync --provider NAME --source ID [--overlap-days N | --from YYYY-MM-DD] [--quiet] [--db PATH]
  ingest --file capture.json [--db PATH]
  dataset [--provider NAME --source ID | --all-sources] [--month YYYY-MM | --from DATE --to DATE] [--out NEWFILE] [--db PATH]
  status | query | summary | audit | export | staged [--provider NAME --source ID] [--from ... --to ...] [--month YYYY-MM]
  export --format csv|json [--out NEWFILE]
  resolve --staging-id ID --confirm | backup --out NEWFILE | restore --db BACKUP --out NEWFILE | doctor | self-test | benchmark --rows 2000
  Return codes: 0 verified, 2 blocked/failed, 3 partial/conflict.");}
    static int LedgerTests(){
        ProtocolTests();
        string folder=Path.Combine(Path.GetTempPath(),"xledger-test-"+Id());Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"test.sqlite");
        using(var d=new Db(path,true)){
            Schema(d);Assert(Db.EngineVersion()!=null,"native version");
            Func<string,string,Row> mk=(merchant,amount)=>new Row{Date="2026-01-02",Time="08:30",Category="餐饮",Merchant=merchant,AmountText=amount,Amount=decimal.Parse(amount,CultureInfo.InvariantCulture)};
            var rows=new List<Row>{mk("测试商户","-1.20"),mk("测试商户","-1.20"),mk("样例","100.00")};
            string source="synthetic";
            Action<List<Row>,decimal[],bool,string> apply=(rs,totals,ok,id)=>{StartRun(d,id,source,"test","2026-01-02","2026-01-02",0);d.Run("BEGIN IMMEDIATE");try{var stat=new ApplyStats();ApplyDay(d,id,source,"2026-01-02",rs,totals,ok,"CNY",stat);d.Run("COMMIT");}catch{d.Run("ROLLBACK");throw;}};
            apply(rows,new decimal[]{2.40m,0},true,"run1");Assert(d.Count("SELECT count(*) AS n FROM transactions")==3,"real duplicates remain");
            apply(rows,new decimal[]{2.40m,0},true,"run2");Assert(d.Count("SELECT count(*) AS n FROM daily_snapshots")==1,"idempotent");
            apply(rows.Take(1).ToList(),new decimal[]{2.40m,0},false,"run3");Assert(d.Count("SELECT count(*) AS n FROM staged_snapshots WHERE state='partial'")==1,"partial staged");
            Assert(d.Count("SELECT count(*) AS n FROM transactions t JOIN daily_snapshots s ON s.snapshot_id=t.snapshot_id WHERE s.is_current=1")==3,"partial no overwrite");
            apply(rows.Take(1).ToList(),new decimal[]{1.20m,0},true,"run4");Assert(d.Count("SELECT count(*) AS n FROM staged_snapshots WHERE state='conflict'")==1,"deletion conflict");
            var added=rows.Concat(new[]{mk("新的一笔","-0.01")}).ToList();apply(added,new decimal[]{2.41m,0},true,"run5");
            Assert(d.Count("SELECT count(*) AS n FROM transactions t JOIN daily_snapshots s ON s.snapshot_id=t.snapshot_id WHERE s.is_current=1")==4,"addition published");
            Assert(d.Count("SELECT count(*) AS n FROM daily_snapshots")==2,"revision retained");
            Assert(d.Count("SELECT count(*) AS n FROM staged_snapshots WHERE state IN('partial','conflict')")==0,"verified replacement supersedes old pending conflicts");Assert(d.Count("SELECT count(*) AS n FROM day_verifications WHERE source_id=?",source)==1,"verification timestamp tracked");
            Assert(d.Run("SELECT merchant FROM transactions WHERE merchant=?","测试商户").Count==4,"UTF8 roundtrip and duplicate handling");
            Assert(Fen(-0.01m)==-1,"cent precision");
            Dictionary<int,string> mlinks;var prior2=new List<PriorRow>{new PriorRow{Id="a",Row=mk("X","-1.20")},new PriorRow{Id="b",Row=mk("X","-1.20")}};Assert(!MatchPrior(prior2,new List<Row>{mk("X","-1.20")},true,out mlinks),"ambiguous duplicate removal stays conflict");Assert(MatchPrior(prior2,new List<Row>{mk("X","-1.20"),mk("X","-1.20"),mk("Y","-2.00")},true,out mlinks)&&mlinks.Count==0,"duplicate count matched without invented identity");
            d.Run("BEGIN IMMEDIATE");d.Run("UPDATE daily_snapshots SET is_current=0");d.Run("ROLLBACK");
            Assert(d.Count("SELECT count(*) AS n FROM daily_snapshots WHERE is_current=1")==1,"atomic rollback");
            string backup=Path.Combine(folder,"backup.sqlite");d.BackupTo(backup);using(var b=new Db(backup,false)){RequireSchema(b);Assert(b.Count("SELECT count(*) AS n FROM daily_snapshots")==2,"backup roundtrip");}
            Assert(SyncFrom(d,source,7)=="2026-01-02","sync begins at established first day");
            StartRun(d,"first-partial","gap","init","2026-01-01","2026-01-03",0);Assert(SyncFrom(d,"gap",7)=="2026-01-01","can resume zero verified days");
            Assert(QueryRows(d,source,"2026-01-01","2026-01-03",null).Count==4,"query only current snapshot");
            var a1=mk("A","-1.00");a1.Date="2026-01-03";
            var a2=mk("B","-2.00");a2.Date="2026-01-02";
            var a3=mk("C","-3.00");a3.Date="2026-01-01";
            var cap=new RangeResult{Rows=new List<Row>{a1,a2,a3},Complete=true,EndConfirmed=true,Verified=new HashSet<string>{"2026-01-03","2026-01-02","2026-01-01"}};
            cap.Totals["2026-01-03"]=new decimal[]{1m,0m};cap.Totals["2026-01-02"]=new decimal[]{2m,0m};cap.Totals["2026-01-01"]=new decimal[]{3m,0m};
            LimitResult(cap,2);
            Assert(cap.Rows.Count==2&&!cap.Complete&&!cap.EndConfirmed&&cap.Verified.SetEquals(new[]{"2026-01-03"}),"quantity removes unselected days and tail");
            Assert(!cap.Totals.ContainsKey("2026-01-01"),"unselected day total removed");
            StartRun(d,"cap","capped","init",null,"2026-01-03",2);
            var cs=Apply(d,"cap","capped",cap,null,"2026-01-03","CNY");
            Assert(cs.verified_days==1&&cs.partial_days==1&&d.Count("SELECT count(*) AS n FROM daily_snapshots WHERE source_id='capped'")==1,"no fake historical empty days after cap");
            string stale=TextVal(d.Run("SELECT staging_id FROM staged_snapshots WHERE run_id='run4'")[0],"staging_id");
            bool refused=false;try{ResolveStaged(d,source,stale,true);}catch(InvalidOperationException){refused=true;}
            Assert(refused,"stale conflict rejected");
            apply(rows,new decimal[]{2.40m,0},true,"run6");
            string fresh=TextVal(d.Run("SELECT staging_id FROM staged_snapshots WHERE run_id='run6'")[0],"staging_id");
            bool declined=false;try{ResolveStaged(d,source,fresh,false);}catch(ArgumentException){declined=true;}
            Assert(declined,"explicit conflict confirmation required");
            ResolveStaged(d,source,fresh,true);
            Assert(QueryRows(d,source,"2026-01-02","2026-01-02",null).Count==3&&d.Count("SELECT count(*) AS n FROM daily_snapshots WHERE source_id=?",source)==3,"confirmed correction switches version but retains history");
        }
        Console.WriteLine("PASS: 24 local SQLite ledger assertions (synthetic)");
        // Only the uniquely named synthetic test files created here, no real账单.
        foreach(var name in new[]{"test.sqlite","test.sqlite-wal","test.sqlite-shm","backup.sqlite","backup.sqlite-wal","backup.sqlite-shm"}){var f=Path.Combine(folder,name);if(File.Exists(f))File.Delete(f);}
        Directory.Delete(folder,false);
        return 0;
    }

    static int Benchmark(Args a){
        a.Only("--rows");
        int n=a.Int("--rows",2000,10,10000);
        var watch=Stopwatch.StartNew();
        string folder=Path.Combine(Path.GetTempPath(),"xledger-bench-"+Id());Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"sample.sqlite");
        long queryMs,dbBytes,ingestMs; int count;
        using(var d=new Db(path,true)){
            Schema(d);string source="synthetic-benchmark",run=Id();StartRun(d,run,source,"benchmark",null,null,n);
            d.Run("BEGIN IMMEDIATE");try{
                for(int i=0;i<n;i+=10){
                    string day=Iso(new DateTime(2020,1,1).AddDays(i/10));var rows=new List<Row>();
                    for(int j=i;j<Math.Min(n,i+10);j++)rows.Add(new Row{Date=day,Time="09:30",Category="合成",Merchant="样例商户"+(j%8),Amount=-1.20m,AmountText="-1.20"});
                    ApplyDay(d,run,source,day,rows,new decimal[]{rows.Count*1.20m,0},true,"CNY",new ApplyStats());
                }
                d.Run("COMMIT");
            }catch{d.Run("ROLLBACK");throw;}
            ingestMs=watch.ElapsedMilliseconds;watch.Restart();count=QueryRows(d,source,"2020-01-01","2030-01-01",null).Count;queryMs=watch.ElapsedMilliseconds;
            d.Run("PRAGMA wal_checkpoint(TRUNCATE)");dbBytes=new FileInfo(path).Length;
        }
        long exeBytes=new FileInfo(System.Reflection.Assembly.GetExecutingAssembly().Location).Length;
        Console.WriteLine(J(new{synthetic=true,requested=n,queried=count,ingest_ms=ingestMs,query_ms=queryMs,db_bytes=dbBytes,exe_bytes=exeBytes,peak_working_set_bytes=Process.GetCurrentProcess().PeakWorkingSet64}));
        foreach(var f in new[]{path,path+"-wal",path+"-shm"})if(File.Exists(f))File.Delete(f);
        Directory.Delete(folder,false);
        return count==n?0:3;
    }


    static ApplyStats ResolveStaged(Db d,string source,string sid,bool confirm){
        if(!confirm)throw new ArgumentException("确认冲突覆盖需显式 --confirm；历史版本仍保留。");
        var item=d.Run("SELECT * FROM staged_snapshots WHERE source_id=? AND staging_id=? AND state='conflict'",source,sid);
        if(item.Count!=1)throw new InvalidOperationException("找不到待确认的冲突快照。");
        var obj=(Dictionary<string,object>)Serializer.DeserializeObject(TextVal(item[0],"payload_json"));string day=TextVal(item[0],"day");
        object basis; if(!obj.TryGetValue("base_snapshot_id",out basis)||basis==null)throw new InvalidOperationException("缺少原始版本标识，请重新采集核对。");
        var current=d.Run("SELECT snapshot_id FROM daily_snapshots WHERE source_id=? AND day=? AND is_current=1",source,day);
        if(current.Count!=1||TextVal(current[0],"snapshot_id")!=Convert.ToString(basis))throw new InvalidOperationException("原有效版本已变化，请重新采集核对。");
        var rows=new List<Row>();foreach(var x in (object[])obj["rows"]){
            var r=(Dictionary<string,object>)x;var row=new Row{Date=TextVal(r,"date"),Time=TextVal(r,"time"),Category=TextVal(r,"category"),Merchant=TextVal(r,"merchant"),AmountText=TextVal(r,"amount_text"),Amount=Num(r,"amount_minor")/100m,ExplicitDirection=TextVal(r,"direction"),Currency=TextVal(r,"currency"),ProviderId=TextVal(r,"provider_transaction_id")};
            if(row.Date!=day||!ValidTime(row.Time))throw new InvalidOperationException("候选字段不合法。");
            rows.Add(row);
        }
        if(obj["source_income_minor"]==null||obj["source_expense_minor"]==null)throw new InvalidOperationException("候选无完整对账依据。");
        decimal[] totals={Convert.ToInt64(obj["source_expense_minor"])/100m,Convert.ToInt64(obj["source_income_minor"])/100m};
        if(!Reconciles(rows,totals))throw new InvalidOperationException("候选小计不匹配。");
        string c=TextVal(obj,"currency");
        string run=Id();var stats=new ApplyStats();
        d.Run("BEGIN IMMEDIATE");try{
            StartRun(d,run,source,"resolve",day,day,0);ApplyDay(d,run,source,day,rows,totals,true,c,stats,true);
            d.Run("UPDATE staged_snapshots SET state='resolved' WHERE staging_id=?",sid);
            d.Run("UPDATE sync_runs SET finished_at=?,status=?,observed_count=?,verified_days=? WHERE run_id=?",Stamp(),"complete",rows.Count,stats.verified_days,run);d.Run("COMMIT");
        }catch{d.Run("ROLLBACK");throw;}
        return stats;
    }
    static int ResolveCommand(Args a){
        a.Only("--db","--provider","--source","--staging-id","--confirm");
        var path=PathFor(a);if(!File.Exists(path))throw new InvalidOperationException("请先初始化账本。");
        using(var syncLock=new FileStream(path+".sync.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
        using(var d=new Db(path,true)){RequireSchema(d);string source=Source(d,a,false);string sid=a.Get("--staging-id");if(sid==null)throw new ArgumentException("需要 --staging-id。");Console.WriteLine(J(new{status="complete",stats=ResolveStaged(d,source,sid,a.Has("--confirm"))}));}
        return 0;
    }

    [MTAThread]
    static int Main(string[] argv){
        Console.OutputEncoding=new UTF8Encoding(false);
        try{
            var a=new Args(argv);
            if(a.Cmd=="ingest"&&a.Pos.Count==1){a.Set("--file",a.Pos[0]);a.Pos.Clear();}
            if(a.Cmd=="conflicts"&&a.Pos.Count>0&&a.Pos[0]=="list"){a.Cmd="observations";a.Pos.RemoveAt(0);}
            if(new[]{"query","summary","audit","status","dataset","observations","staged","export"}.Contains(a.Cmd)&&a.Pos.Count==1){a.Set("--source",a.Pos[0]);a.Pos.Clear();}
            if(new[]{"query","summary","audit","dataset","export"}.Contains(a.Cmd)&&a.Has("--days")){
                Need(!a.Has("--month")&&!a.Has("--from"),"choose date range");DateTime end=ParseDay(a.Get("--to",Iso(ChinaToday())));a.Set("--from",Iso(end.AddDays(-a.Int("--days",0,1,40000)+1)));a.Remove("--days");
            }
            if(a.Pos.Count>0&&!new[]{"sync","capture","doctor","generate","deliver","setup","source","job","conflicts"}.Contains(a.Cmd))throw new ArgumentException("Unexpected positional argument");
            switch(a.Cmd){
                case "source":if(a.Pos.Count==1&&a.Pos[0]=="list"){a.Cmd="status";a.Pos.Clear();if(!File.Exists(PathFor(a))){Console.WriteLine(J(new{sources=new object[0]}));return 0;}return ReadData(a);}throw new ArgumentException("source list; first sync registers a source");
                case "conflicts":return ConflictCommand(a);case "job":return JobCommand(a);case "generate":return GenerateCli(a);case "deliver":return DeliverCli(a);case "setup":if(a.Pos.Count==1&&a.Pos[0]=="email"){a.Only();string output;return Component("xledger-mail.exe",new[]{"setup"},false,out output);}throw new ArgumentException("setup email");
                case "help":case "--help":case "-h":CliHelp();return 0;
                case "doctor":if(a.Pos.Count==1){int c;Console.WriteLine(ReadCollector(CollectorExe(a.Pos[0]),"doctor",false,out c));return c;}return Doctor(a);
                case "self-test":return LedgerTests();
                case "init":return Capture(a,true);
                case "ingest":a.Only("--db","--file");return IngestFile(a);
                case "capture":return DirectCapture(a,false);case "sync":return a.Pos.Count>0?DirectCapture(a,true):Capture(a,false);case "observations":return ObservationsCommand(a); case "dataset":return DatasetCommand(a);
                case "status":case "query":case "summary":case "audit":case "export":case "staged":return ReadData(a);
                case "resolve":return ResolveCommand(a); case "backup":case "restore":return BackupCommand(a); case "benchmark":return Benchmark(a);
                default:throw new ArgumentException("未知命令，请运行 help。");
            }
        }catch(Exception e){Console.Error.WriteLine(J(new{status="failed",error=e is ArgumentException||e is InvalidOperationException?e.Message:e.GetType().Name}));return 2;}
    }
}
}
