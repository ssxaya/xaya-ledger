using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
namespace WeChatBookViewer {
internal static partial class Program {
    static JavaScriptSerializer Serializer=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue,RecursionLimit=128};
    static string J(object o){return Serializer.Serialize(o);}
    static string Id(){return Guid.NewGuid().ToString("N");}
    static string Stamp(){return DateTimeOffset.Now.ToString("o");}
    static string Iso(DateTime dt){return dt.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}
    static DateTime ChinaToday(){return DateTime.UtcNow.AddHours(8).Date;}
    static long Fen(decimal n){return checked((long)decimal.Round(n*100m,0,MidpointRounding.AwayFromZero));}
    sealed class Args {
        readonly Dictionary<string,string> map=new Dictionary<string,string>(StringComparer.Ordinal);
        public string Cmd;
        public Args(string[] a){
            Cmd=a.Length==0?"help":a[0];
            var flags=new HashSet<string>{"--all","--quiet","--json","--help","--no-scroll","--synthetic","--probe","--confirm"};
            for(int i=1;i<a.Length;i++){
                string k=a[i];if(!k.StartsWith("--")||map.ContainsKey(k))throw new ArgumentException("未知或重复参数。");
                if(flags.Contains(k))map[k]="true";
                else {if(i+1>=a.Length||a[i+1].StartsWith("--"))throw new ArgumentException("参数缺少值："+k);map[k]=a[++i];}
            }
        }
        public bool Has(string k){return map.ContainsKey(k);}
        public string Get(string k,string d=null){string v;return map.TryGetValue(k,out v)?v:d;}
        public int Int(string k,int def,int min,int max){string s=Get(k);int n;if(s==null)return def;if(!int.TryParse(s,out n)||n<min||n>max)throw new ArgumentException("参数超出范围："+k);return n;}
        public void Only(params string[] keys){var allowed=new HashSet<string>(keys);foreach(var k in map.Keys)if(!allowed.Contains(k))throw new ArgumentException("不支持的参数："+k);}
    }
    static DateTime ParseDay(string s){DateTime d;if(!DateTime.TryParseExact(s,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out d)||d.Year<2000||d.Year>2100)throw new ArgumentException("日期使用 YYYY-MM-DD。");return d.Date;}

    static string Direction(Row r){string v=MoneySigns.Replace(r.AmountText,"");return v.StartsWith("-")?"expense":v.StartsWith("+")?"income":"unknown";}
    [MTAThread]
    static int Main(string[] argv){
        Console.OutputEncoding=new UTF8Encoding(false);
        try{
            var a=new Args(argv);
            if(a.Cmd=="self-test")return RangeTests();
            if(a.Cmd=="doctor"){a.Only();bool open=false,ready=false,quiet=false;try{var win=FindWindow();open=true;ready=HasLedgerHeader(GetTextNodes(FindPage(win)));QuietCapture=true;quiet=SafeQuiet(win);}catch{}Console.WriteLine(J(new{provider="wechat",wechat_window=open,detail_page=ready,quiet_preconditions=quiet,interactive_desktop=InteractiveDefaultDesktop()}));return 0;}
            if(a.Cmd=="help"||a.Cmd=="--help"){Console.WriteLine("xledger-wechat capture --source ID (--from YYYY-MM-DD [--to YYYY-MM-DD] | --days N | --count N | --all) [--max-read N] [--quiet]\n doctor | self-test");return 0;}
            if(a.Cmd!="capture")throw new ArgumentException("Unknown command");
            a.Only("--source","--from","--to","--days","--count","--all","--quiet","--max-read");RemainingReadControls=a.Int("--max-read",-1,1,1000000);int maxRead=RemainingReadControls;
            string source=a.Get("--source");if(source==null||!System.Text.RegularExpressions.Regex.IsMatch(source,@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$"))throw new ArgumentException("Invalid source ID");
            string to=a.Get("--to",Iso(ChinaToday()));var td=ParseDay(to);if(td>ChinaToday())throw new ArgumentException("Future date");
            string from=a.Get("--from");int count=a.Int("--count",0,1,100000);
            if((from!=null?1:0)+(a.Has("--days")?1:0)+(a.Has("--count")?1:0)+(a.Has("--all")?1:0)!=1)throw new ArgumentException("Exactly one range is required");
            if(a.Has("--days"))from=Iso(td.AddDays(-a.Int("--days",0,1,40000)+1));
            if(from!=null&&ParseDay(from)>td)throw new ArgumentException("Invalid range");if(count>0&&a.Has("--to"))throw new ArgumentException("Count starts at newest");
            string mode=count>0?"count":a.Has("--all")?"all":"date";
            string started=Stamp();QuietCapture=a.Has("--quiet");StartingForeground=QuietCapture?GetForegroundWindow():IntPtr.Zero;CancelCapture=false;
            Console.CancelKeyPress+=(sender,e)=>{e.Cancel=true;CancelCapture=true;};
            RangeResult r;
            try{BoundedDateCutoff=from;r=Scan(from,200,count);}catch(Exception ex){r=new RangeResult{Reason=ex is InvalidOperationException?ex.Message:ex.GetType().Name};}
            bool focus=!QuietCapture||GetForegroundWindow()==StartingForeground;
            if(!focus){r.Complete=false;r.EndConfirmed=false;r.Reason="Foreground changed";r.Verified.Clear();}
            var observed=r.Observed.Count>0?r.Observed:r.Rows;var selected=observed.Where(x=>x.Date==null||(from==null||String.CompareOrdinal(x.Date,from)>=0)&&String.CompareOrdinal(x.Date,to)<=0).ToList();
            var verified=new HashSet<string>(r.Verified.Where(x=>(from==null||String.CompareOrdinal(x,from)>=0)&&String.CompareOrdinal(x,to)<=0));
            // Only certify empty gaps bounded by the verified continuous top-to-bottom read.
            if(verified.Count>0&&focus&&r.Complete){
                string first=verified.Min();
                if(from!=null&&r.Complete&&(r.DateBoundaryConfirmed||Covers(r.Rows,from)))first=from;
                var actual=new HashSet<string>(r.Rows.Select(x=>x.Date));
                for(DateTime day=ParseDay(first);day<=td;day=day.AddDays(1)){
                    string k=Iso(day);if(!actual.Contains(k)){verified.Add(k);r.Totals[k]=new decimal[]{0,0};}
                }
            }
            var partial=selected.Where(x=>x.Date!=null).Select(x=>x.Date).Distinct().Where(x=>!verified.Contains(x)).OrderBy(x=>x).ToArray();
            var unknown=new List<string>();
            if(from!=null)for(var day=ParseDay(from);day<=td;day=day.AddDays(1)){string k=Iso(day);if(!verified.Contains(k)&&!partial.Contains(k))unknown.Add(k);}
            bool complete=r.Complete&&partial.Length==0&&unknown.Count==0&&focus;
            complete=complete&&!selected.Any(x=>x.Date==null);string status=selected.Count==0&&!complete?"waiting":complete?"complete":"partial";
            if(!QuietCapture&&!Console.IsErrorRedirected)Console.Error.WriteLine();
            Console.WriteLine(J(new{schema_version=2,provider="wechat",semantics="snapshot",ordering="stable",max_read=maxRead>0?(int?)maxRead:null,source_id=source,run_id=Id(),started_at=started,finished_at=Stamp(),timezone="Asia/Shanghai",currency="CNY",request=new{mode,from,to,count=count>0?(int?)count:null},
                observed=new{oldest=r.LoadedOldest??(r.Rows.Count>0?r.Rows.Last().Date:null),newest=r.LoadedNewest??(r.Rows.Count>0?r.Rows.First().Date:null),loaded_count=Math.Max(r.LoadedCount,observed.Count),returned_count=selected.Count,read_controls=maxRead>0?(int?)(maxRead-RemainingReadControls):null},
                status,stop_reason=r.Reason,source_end_confirmed=r.EndConfirmed,quiet=QuietCapture,foreground_unchanged=focus,
                coverage=new{verified_days=verified.OrderBy(x=>x).ToArray(),partial_days=partial,unknown_days=unknown},
                daily_totals=verified.OrderBy(x=>x).Select(x=>new{date=x,currency="CNY",income_minor=Fen(r.Totals[x][1]),expense_minor=Fen(r.Totals[x][0]),evidence="wechat_daily_totals_or_bounded_empty"}).ToArray(),
                rows=selected.Select((x,i)=>new{provider_transaction_id=(string)null,date=x.Date,raw_date=x.RawDate,year=x.Date==null?(int?)null:ParseDay(x.Date).Year,month=x.Month,day=x.Day,date_precision=x.Date!=null?"day":x.Month!=null&&x.Day!=null?"month_day":x.Month!=null?"month":"unknown",date_evidence=x.Date==null?null:"explicit or uniquely bounded month-year heading",time=x.Time,merchant=x.Merchant,category=x.Category,amount_minor=Fen(x.Amount),amount_text=x.AmountText,direction=Direction(x),currency="CNY",source_ordinal=x.Ordinal>0?x.Ordinal:i+1,field_status=new{year=x.Date==null?"unknown":"known",date=x.Date==null?"unknown":"known"}}).ToArray()}));
            return status=="complete"?0:status=="partial"?3:2;
        }catch(Exception e){Console.Error.WriteLine(e is ArgumentException?e.Message:e.GetType().Name);return 2;}
    }
}
}
