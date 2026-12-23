using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace WeChatBookViewer {
    internal sealed class Row {
        public string Date, Time, Category, Merchant, RawDate; public int? Month,Day; public int Ordinal;
        public decimal Amount;
        public string AmountText;
    }
    internal static partial class Program {
        const string WindowTitle = "微信记账本";
        static readonly Regex YearMonth = new Regex(@"^(\d{4})年\s*(\d{1,2})月$");
        static readonly Regex Day = new Regex(@"^(\d{1,2})月\s*(\d{1,2})日(?:\s*.*)?$");
        static readonly Regex Time = new Regex(@"^(?:[01]\d|2[0-3]):[0-5]\d$");
        static readonly Regex Money = new Regex(@"^(?:[+-]\s*[¥￥]?\s*|[¥￥]\s*[+-]?\s*)?\d[\d,]*\.\d{2}$");
        static readonly Regex MoneySigns = new Regex(@"[¥￥,\s]");
        static string Clean(string s) {
            return (s ?? "").Replace("\uFFFC", "").Replace("\u200B", "").Trim();
        }
        static bool IsOfficialHost(AutomationElement e) {
            try {
                using (var p = Process.GetProcessById(e.Current.ProcessId)) {
                    if (!String.Equals(p.ProcessName, "WeChatAppEx", StringComparison.OrdinalIgnoreCase)) return false;
                    var path = p.MainModule.FileName;
                    return path.IndexOf(@"\Tencent\xwechat\xplugin\Plugins\RadiumWMPF\", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            } catch { return false; }
        }
        static AutomationElement FindWindow() {
            var cond = new PropertyCondition(AutomationElement.NameProperty, WindowTitle);
            var elems = AutomationElement.RootElement.FindAll(TreeScope.Children, cond);
            var found = new List<AutomationElement>();
            foreach (AutomationElement e in elems) if (IsOfficialHost(e)) found.Add(e);
            if (found.Count != 1) throw new InvalidOperationException(found.Count == 0 ?
                "找不到官方微信记账本窗口。请先在电脑版微信打开：微信支付→我的账单→记账统计。" :
                "存在多个微信记账本窗口，请仅保留一个再运行。");
            return found[0];
        }
        static AutomationElement FindPage(AutomationElement window) {
            var docs = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
            var pages = new List<AutomationElement>();
            foreach (AutomationElement p in docs) {
                if (p.Current.Name != "Page-Frame") continue;
                // Only inspect this named, official mini-program window; never inspect chat windows.
                pages.Add(p);
            }
            if (pages.Count != 1) throw new InvalidOperationException("无法唯一识别记账本明细页面，请先切换到记账本「明细」页。");
            return pages[0];
        }
        // With a hard privacy budget, count potential rows conservatively by text controls before reading names.
        // The ordinary unbounded path continues using UIA cached names.
        static int RemainingReadControls=-1;static string BoundedDateCutoff;static bool BoundedBoundary;
        static bool DebitReadControls(int count){
            if(RemainingReadControls<0)return true;
            if(count>RemainingReadControls)return false;
            RemainingReadControls-=count;return true;
        }
        static string[] GetTextNodes(AutomationElement page) {
            if(RemainingReadControls>=0){
                var bounded=page.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text));
                if(!DebitReadControls(bounded.Count))throw new InvalidOperationException("硬读取预算不足；未读取此批控件文本。");
                var values=new List<string>();
                BoundedBoundary=false;int y=0,m=0;
                foreach(AutomationElement e in bounded){
                    string value=Clean(e.Current.Name);if(value.Length==0)continue;
                    var ym=YearMonth.Match(value);if(ym.Success){y=int.Parse(ym.Groups[1].Value);m=int.Parse(ym.Groups[2].Value);}
                    var dm=Day.Match(value);values.Add(value);
                    if(BoundedDateCutoff!=null&&dm.Success){
                        int mm=int.Parse(dm.Groups[1].Value),dd=int.Parse(dm.Groups[2].Value);
                        // In the privacy-bounded path do not inspect transaction text after an unresolved/older date header.
                        if(y<2000||y>2100||mm!=m||mm<1||mm>12||dd<1||dd>DateTime.DaysInMonth(y,mm))break;
                        if(String.CompareOrdinal(new DateTime(y,mm,dd).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),BoundedDateCutoff)<0){BoundedBoundary=true;break;}
                    }
                }
                return values.ToArray();
            }
            var lines = new List<string>();
            var cache=new CacheRequest();
            cache.Add(AutomationElement.NameProperty);
            cache.TreeScope=TreeScope.Element;
            using(cache.Activate()) {
                var nodes=page.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text));
                foreach(AutomationElement e in nodes) {
                    try {string n=Clean(e.Cached.Name); if(n.Length>0) lines.Add(n);}
                    catch(ElementNotAvailableException){throw new InvalidOperationException("页面正在刷新，稍后重试。");}
                }
            }
            return lines.ToArray();
        }
        static bool HasLedgerHeader(string[] lines) {
            return lines.Any(l => YearMonth.IsMatch(l)) &&
                lines.Any(l=> l.StartsWith("总支出",StringComparison.Ordinal)) &&
                lines.Any(l=> l.StartsWith("总入账",StringComparison.Ordinal));
        }
        static bool AllFilter(AutomationElement page,string[] lines) {
            if(lines.Contains("全部类型")) return true;
            var c=new AndCondition(new PropertyCondition(AutomationElement.NameProperty,"全部类型"),new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button));
            return page.FindAll(TreeScope.Descendants,c).Count==1;
        }
        static void TryOpenDetails(AutomationElement page) {
            var cond = new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, "明细"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            var matches = page.FindAll(TreeScope.Descendants,cond);
            if (matches.Count != 1) throw new InvalidOperationException("当前不是明细页，请手动点击微信记账本底部「明细」。");
            object p;
            if (!matches[0].TryGetCurrentPattern(InvokePattern.Pattern,out p))
                throw new InvalidOperationException("请手动点击微信记账本底部「明细」，然后再运行。");
            ((InvokePattern)p).Invoke();
        }
        static void Assert(bool b, string name) {
            if(!b) throw new Exception("Test failed: "+name);
        }
        static int SelfTest() {
            string[] lines = new [] {"记账本","全部类型","2026年12月","总支出","¥20.01","总入账","¥0.00","12月22日 昨天","出","1.20","入","0.00","餐饮","08:57","样例商户","-1.20","修改分类","删除","餐饮","08:57","样例商户","-1.20","修改分类","删除","理财","10:43","样例基金","100.00","12月21日 星期一","购物","08:52","样例便利店","-0.01","无效","25:71","错误","-2.00","上滑加载更多","明细","统计","设置"};
            var rows=ParseObserved(lines);
            Assert(rows.Count==4,"row count; duplicates retained");
            Assert(rows[0].Date=="2026-12-22" && rows[0].Amount==-1.20m,"small expense");
            Assert(rows[1].Time=="08:57" && rows[1].Amount==rows[0].Amount,"same-time duplicate preserved");
            Assert(rows[2].Amount==100m && rows[2].AmountText=="100.00","unsigned value remains unsigned");
            Assert(rows[3].Date=="2026-12-21" && rows[3].Amount==-0.01m,"date and cent");
            Assert(ParseObserved(new[]{"2027年1月","2026年12月","12月31日","购物","23:59","测试","-1.00"})[0].Date=="2026-12-31","year boundary");
            Assert(ParseObserved(new[]{"2026年2月","2月30日","购物","09:09","测试","-1.00"})[0].Date==null,"invalid date remains unassigned");
            Assert(ParseObserved(new[]{"餐饮","10:00","测试","-1.00"})[0].Date==null,"missing date remains unassigned");
            Console.WriteLine("PASS: 8 checks (synthetic; no personal data)");
            return 0;
        }

        static bool QuietCapture=false;
        static volatile bool CancelCapture=false;
        static IntPtr StartingForeground=IntPtr.Zero;
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)] static extern bool GetUserObjectInformation(IntPtr h,int index,StringBuilder value,uint bytes,out uint needed);
        static bool InteractiveDefaultDesktop(){
            IntPtr h=OpenInputDesktop(0,false,1);
            if(h==IntPtr.Zero)return false;
            try {uint needed; var s=new StringBuilder(128);return GetUserObjectInformation(h,2,s,256,out needed)&&String.Equals(s.ToString(),"Default",StringComparison.OrdinalIgnoreCase);}
            finally{CloseDesktop(h);}
        }
        static bool SafeQuiet(AutomationElement window) {
            if(CancelCapture)return false;
            if(!QuietCapture)return true;
            if(!InteractiveDefaultDesktop())return false;
            IntPtr target=new IntPtr(window.Current.NativeWindowHandle), current=GetForegroundWindow();
            return target!=IntPtr.Zero && current!=IntPtr.Zero && current!=target && !IsIconic(target) &&
                (StartingForeground==IntPtr.Zero || StartingForeground==current);
        }
        static void GuardCapture() {
            if(CancelCapture)throw new OperationCanceledException();
            if(QuietCapture && !SafeQuiet(FindWindow()))throw new InvalidOperationException("后台条件变化，延期采集。");
        }

        sealed class RangeResult {
            public List<Row> Rows=new List<Row>();
            public List<Row> Observed=new List<Row>(); public bool Complete; public bool EndConfirmed; public bool DateBoundaryConfirmed; public Dictionary<string,decimal[]> Totals=new Dictionary<string,decimal[]>(); public HashSet<string> Verified=new HashSet<string>();
            public string Reason="";
            public int Steps, LoadedCount; public string LoadedOldest, LoadedNewest;
        }

        static void LimitResult(RangeResult r,int cap) {
            if(cap<=0||r.Rows.Count<cap)return;
            r.LoadedCount=r.Rows.Count; r.LoadedOldest=r.Rows.Last().Date; r.LoadedNewest=r.Rows.First().Date; r.Rows=r.Rows.Take(cap).ToList();r.Observed=r.Rows;
            var retained=new HashSet<string>(r.Rows.Select(x=>x.Date));
            r.Verified.IntersectWith(retained);
            foreach(var key in r.Totals.Keys.Where(x=>!retained.Contains(x)).ToList())r.Totals.Remove(key);
            if(r.Rows.Count>0)r.Verified.Remove(r.Rows.Last().Date);
            r.Complete=false;r.EndConfirmed=false;
            r.Reason="达到数量上限；尾日及更早历史未确认。";
        }

        // Derive a year only from an explicit heading or a uniquely bounded pair of headings.
        static string[] ResolveDays(string[] lines) {
            var next=new int?[lines.Length]; int? anchor=null;
            for(int i=lines.Length-1;i>=0;i--) {
                next[i]=anchor; var ym=YearMonth.Match(Clean(lines[i]));
                if(ym.Success){int y=int.Parse(ym.Groups[1].Value),m=int.Parse(ym.Groups[2].Value);anchor=y>=2000&&y<=2100&&m>=1&&m<=12?(int?)(y*12+m-1):null;}
            }
            var result=new string[lines.Length];anchor=null;
            for(int i=0;i<lines.Length;i++) {
                string line=Clean(lines[i]);var ym=YearMonth.Match(line);
                if(ym.Success){int y=int.Parse(ym.Groups[1].Value),m=int.Parse(ym.Groups[2].Value);anchor=y>=2000&&y<=2100&&m>=1&&m<=12?(int?)(y*12+m-1):null;continue;}
                var dm=Day.Match(line);if(!dm.Success||!anchor.HasValue)continue;
                int month=int.Parse(dm.Groups[1].Value),day=int.Parse(dm.Groups[2].Value);
                if(month<1||month>12)continue;
                int? candidate=null;
                if(anchor.Value%12+1==month)candidate=anchor;
                else if(next[i].HasValue&&next[i].Value<=anchor.Value){
                    for(int j=anchor.Value;j>=next[i].Value;j--) {
                        if(j%12+1!=month)continue;
                        if(candidate.HasValue){candidate=null;break;}candidate=j;
                    }
                }
                if(candidate.HasValue&&day>=1&&day<=DateTime.DaysInMonth(candidate.Value/12,month))
                    result[i]=new DateTime(candidate.Value/12,month,day).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            }
            return result;
        }
        static List<Row> ParseObserved(string[] lines){
            var dates=ResolveDays(lines);var result=new List<Row>();
            string date=null,raw=null;int? month=null,day=null;
            for(int i=0;i<lines.Length;i++){
                var line=Clean(lines[i]);if(YearMonth.IsMatch(line)){date=null;raw=null;month=null;day=null;continue;}
                var dm=Day.Match(line);
                if(dm.Success){date=dates[i];raw=line;int m=int.Parse(dm.Groups[1].Value),d=int.Parse(dm.Groups[2].Value);month=m>=1&&m<=12?(int?)m:null;day=d>=1&&d<=31&&(month==null||d<=DateTime.DaysInMonth(2000,month.Value))?(int?)d:null;continue;}
                if(i<1||i+2>=lines.Length||!Time.IsMatch(line))continue;
                string cat=Clean(lines[i-1]),merchant=Clean(lines[i+1]),amt=Clean(lines[i+2]);decimal a;
                if(cat=="入"||cat=="出"||cat=="删除"||cat=="修改分类"||merchant=="删除"||merchant=="修改分类"||Time.IsMatch(merchant)||Day.IsMatch(merchant)||!Money.IsMatch(amt)||!decimal.TryParse(MoneySigns.Replace(amt,""),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out a))continue;
                result.Add(new Row{Date=date,RawDate=raw,Month=month,Day=day,Ordinal=result.Count+1,Time=line,Category=cat,Merchant=merchant,Amount=a,AmountText=amt});i+=2;
            }
            return result;
        }
        static List<Row> ParseAnchored(string[] lines,int year,int month){return ParseObserved(lines).Where(x=>x.Date!=null).ToList();}
        static string Key(Row r) {
            return r.Date+"\u001f"+r.Time+"\u001f"+r.Category+"\u001f"+r.Merchant+"\u001f"+r.AmountText;
        }
        static bool Prefix(List<Row> prev,List<Row> next) {
            if(prev.Count>next.Count) return false;
            for(int i=0;i<prev.Count;i++) if(Key(prev[i])!=Key(next[i])) return false;
            return true;
        }
        static bool DateOrder(List<Row> rows) {
            for(int i=1;i<rows.Count;i++) if(String.CompareOrdinal(rows[i].Date,rows[i-1].Date)>0) return false;
            return true;
        }
        static ScrollPattern PageScroll(AutomationElement p) {
            object raw;
            if(!p.TryGetCurrentPattern(ScrollPattern.Pattern,out raw)) throw new InvalidOperationException("记账本没有公开滚动控件。");
            return (ScrollPattern)raw;
        }
        static bool Covers(List<Row> rows,string cutoff) {
            return cutoff!=null && rows.Count>0 && String.CompareOrdinal(rows[rows.Count-1].Date,cutoff)<0;
        }
        // Keep only the requested prefix and its immediately older date header. History already
        // loaded by the source is not evidence about correctness of an earlier, unrequested month.
        static string[] ScopePrefix(string[] lines,string cutoff,out bool boundary){
            boundary=false;if(cutoff==null)return lines;var dates=ResolveDays(lines);
            for(int i=0;i<dates.Length;i++)if(dates[i]!=null&&String.CompareOrdinal(dates[i],cutoff)<0){boundary=true;return lines.Take(i+1).ToArray();}
            return lines;
        }
        static RangeResult Scan(string cutoff,int maxPages,int maxRecords) {
            var result=new RangeResult(); var watch=Stopwatch.StartNew(); GuardCapture();
            var page=FindPage(FindWindow());
            var lines=GetTextNodes(page);
            if(!HasLedgerHeader(lines)) {
                if(QuietCapture)throw new InvalidOperationException("未在明细页，延期采集。"); TryOpenDetails(page);
                for(int i=0;i<20;i++) {
                    Thread.Sleep(250);
                    try {page=FindPage(FindWindow()); lines=GetTextNodes(page); if(HasLedgerHeader(lines)) break;}
                    catch(ElementNotAvailableException) {}
                }
            }
            if(!HasLedgerHeader(lines) || !AllFilter(page,lines)) throw new InvalidOperationException("无法确认官方明细页且未筛选交易。"); GuardCapture();
            var scroll=PageScroll(page);
            if(scroll.Current.VerticallyScrollable) scroll.SetScrollPercent(ScrollPattern.NoScroll,0);
            Thread.Sleep(700);
            page=FindPage(FindWindow()); lines=GetTextNodes(page);
            var ym=lines.Select(s=>YearMonth.Match(s)).FirstOrDefault(m=>m.Success);
            if(ym==null) throw new InvalidOperationException("未找到列表顶部年月，无法确定历史日期。");
            int y=int.Parse(ym.Groups[1].Value), mth=int.Parse(ym.Groups[2].Value); if(y!=ChinaToday().Year||mth!=ChinaToday().Month)throw new InvalidOperationException("顶部年月不是本月，可能筛选了历史月份。请手动切回最新月份再采集。");
            int stalled=0, endStable=0;
            try { for(int step=0;step<=maxPages;step++) { if(CancelCapture || (QuietCapture && !SafeQuiet(FindWindow()))){result.Reason="用户取消或后台会话变化，保留已验证记录";return result;}
                List<Row> parsed=null;List<Row> unverified=null;Check unverifiedCheck=null;bool scopedBoundary=false;
                for(int retry=0;retry<10;retry++) {
                    try {
                        page=FindPage(FindWindow()); lines=GetTextNodes(page);
                        bool boundary;lines=ScopePrefix(lines,cutoff,out boundary);scopedBoundary=boundary||BoundedBoundary;
                        var candidateAll=ParseObserved(lines);var candidate=candidateAll.Where(x=>x.Date!=null).ToList();
                        var check=CheckSnapshot(lines,candidate,y,mth);
                        if(candidateAll.Count>0&&AllFilter(page,lines)&&DateOrder(candidate)&&Prefix(result.Rows,candidate)){unverified=candidateAll;unverifiedCheck=check;}
                        if(candidate.Count>0 && AllFilter(page,lines) && DateOrder(candidate) && Prefix(result.Rows,candidate) && check.CoverageOk) {
                            parsed=candidate;break;
                        }
                    } catch(InvalidOperationException) {} catch(ElementNotAvailableException) {} catch(System.Runtime.InteropServices.COMException) {}
                    Thread.Sleep(500);
                }
                if(parsed==null) {if(unverified!=null){result.Observed=unverified;result.Rows=unverified.Where(x=>x.Date!=null).ToList();result.Totals=unverifiedCheck.Totals;result.Verified=new HashSet<string>(result.Totals.Keys);result.Complete=false;}result.Reason=unverifiedCheck==null?"列表刷新、顺序或前缀核对未通过；保留上一可靠结果":"部分日小计未通过；已核验日保留，异常日待复查（匹配日 "+unverifiedCheck.MatchedDays+"，不匹配日 "+unverifiedCheck.UnmatchedDays+"，缺失日期依据 "+unverifiedCheck.MissingDayHeaders+"）";return result;}
                if(CancelCapture || (QuietCapture && !SafeQuiet(FindWindow()))) {result.Reason="用户取消或前台条件改变，保留上一可靠结果";return result;} bool growth=parsed.Count>result.Rows.Count;
                result.Rows=parsed;result.Observed=parsed; result.Totals=CheckSnapshot(lines,parsed,y,mth).Totals; result.Verified=new HashSet<string>(result.Totals.Keys); result.Steps=step; ReportProgress(step,parsed.Count,parsed[parsed.Count-1].Date,maxRecords,watch); if(maxRecords>0 && parsed.Count>=maxRecords) {LimitResult(result,maxRecords);return result;}
                
                if(scopedBoundary||Covers(parsed,cutoff)){result.Complete=true;result.DateBoundaryConfirmed=true;result.Reason="已确认请求起始日之前的日期边界";return result;}
                bool loadMarker=lines.Any(s=>s=="上滑加载更多" || s.Contains("加载更多") || s.Contains("正在加载"));
                bool explicitEnd=lines.Any(s=>s=="没有更多了" || s=="没有更多" || s=="已全部加载" || s=="已加载全部" || s=="到底了" || s=="没有更多记录了" || s=="已无更多记录");
                scroll=PageScroll(page);
                bool atBottom=!scroll.Current.VerticallyScrollable || scroll.Current.VerticalScrollPercent>99.9;
                if(explicitEnd) {var endCheck=CheckSnapshot(lines,parsed,y,mth,true); result.Complete=endCheck.CoverageOk; result.EndConfirmed=result.Complete; if(result.Complete){result.Totals=endCheck.Totals;result.Verified=new HashSet<string>(result.Totals.Keys);}result.Reason=result.Complete?"页面明确显示末尾且所有日小计核对一致":"末尾日小计核对未通过，无法确认完整";return result;}
                if(!loadMarker && atBottom && !growth) {
                    if(++endStable>=2) {var endCheck=CheckSnapshot(lines,parsed,y,mth,true); result.Complete=endCheck.CoverageOk; result.EndConfirmed=result.Complete; if(result.Complete){result.Totals=endCheck.Totals;result.Verified=new HashSet<string>(result.Totals.Keys);}result.Reason=result.Complete?"末尾两次稳定、无加载标记且所有日小计一致（仅限记账本可读历史）":"末尾日小计核对未通过，无法确认完整";return result;}
                } else endStable=0;
                if(step==maxPages){result.Reason="达到安全分页上限；结果为部分账单";return result;}
                stalled=growth?0:stalled+1;
                if(stalled>=5){result.Reason="连续5轮未新增且未确认末尾，结果可能不完整";return result;}
                try {
                    if(scroll.Current.VerticallyScrollable) {
                        GuardCapture(); scroll.SetScrollPercent(ScrollPattern.NoScroll,65);
                        Thread.Sleep(350);
                        // Rendering can replace the provider after each scroll.
                        page=FindPage(FindWindow());scroll=PageScroll(page);
                        GuardCapture(); scroll.SetScrollPercent(ScrollPattern.NoScroll,100);
                        try {
                            var marker=page.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,"上滑加载更多"));
                            object item;
                            if(marker!=null && marker.TryGetCurrentPattern(ScrollItemPattern.Pattern,out item)) {GuardCapture(); ((ScrollItemPattern)item).ScrollIntoView();}
                        } catch(ElementNotAvailableException) {} catch(System.Runtime.InteropServices.COMException) {}
                    }
                } catch(ElementNotAvailableException) {} catch(System.Runtime.InteropServices.COMException) {} catch(InvalidOperationException) {}
                Thread.Sleep(1200);
            }
            } catch(OperationCanceledException){result.Reason="用户取消，保留已核验结果";return result;} catch(InvalidOperationException){result.Reason="控件或后台条件变化，保留已核验结果";return result;} catch(System.Runtime.InteropServices.COMException){result.Reason="UIA刷新失败，保留已核验结果";return result;}  result.Reason="达到安全上限";return result;
        }
        static int RangeTests() {
            SelfTest();
            var s=new[]{"2027年1月","1月1日","购物","08:00","A","-1.20","12月31日","餐饮","17:00","B","-0.01","2026年11月","11月30日","购物","09:20","C","-2.00"};
            var r=ParseAnchored(s,2027,1);
            Assert(r.Count==3 && r[1].Date=="2026-12-31" && r[2].Date=="2026-11-30","cross-year");
            Assert(DateOrder(r),"descending date");
            Assert(Prefix(r.Take(2).ToList(),r) && !Prefix(r,r.Take(2).ToList()),"prefix");
            Assert(Covers(r,"2026-12-01")&&!Covers(r,"2026-11-30"),"strict cutoff");
                        var auditData=new[]{"2026年12月","12月22日","出","2.40","入","0.00","餐饮","08:57","A","-1.20","餐饮","08:57","A","-1.20","12月21日","出","5.00","入","0.00","购物","09:00","B","-1.00"};
            var auditRows=ParseAnchored(auditData,2026,12);
            Assert(auditRows.Count==3,"duplicate retained in aggregate");
            Assert(CheckSnapshot(auditData,auditRows,2026,12).CoverageOk,"complete days reconcile; boundary day excluded");
            Assert(!CheckSnapshot(auditData,auditRows,2026,12,true).CoverageOk,"incomplete oldest day fails when claiming all");
            Assert(!CheckSnapshot(auditData,auditRows.Skip(1).ToList(),2026,12).CoverageOk,"missing parsed row detected");
            Assert(!Prefix(auditRows,new List<Row>{auditRows[0],auditRows[2],auditRows[1]}),"reordered page rejected");
            Assert(!Prefix(auditRows,new List<Row>{auditRows[2],auditRows[0],auditRows[1]}),"new head during read rejected");
            Assert(Prefix(auditRows.Take(1).ToList(),auditRows),"overlap preserves repeated records");
            var sparse=new[]{"2026年12月","12月22日","出","1.00","入","0.00","购物","09:00","A","-1.00","2025年11月","11月15日","出","2.00","入","0.00","购物","09:01","B","-2.00"};
            var sr=ParseAnchored(sparse,2026,12);
            Assert(sr.Count==2&&sr[1].Date=="2025-11-15","explicit sparse year");
            Assert(CheckSnapshot(sparse,sr,2026,12,true).CoverageOk,"explicit sparse totals");
            var ambiguous=new[]{"2026年12月","11月15日","购物","09:01","A","-2.00"};
            Assert(ParseAnchored(ambiguous,2026,12).Count==0&&ParseObserved(ambiguous).Count==1&&ParseObserved(ambiguous)[0].Date==null,"unbounded year not guessed, observation retained");
            var missing=new[]{"2026年12月","12月22日","出","1.00","入","0.00","购物","09:00","A","-1.00","12月21日","出","4.00","入","0.00","12月20日","出","2.00","入","0.00","购物","08:00","B","-2.00"};
            var mr=ParseAnchored(missing,2026,12);var mc=CheckSnapshot(missing,mr,2026,12);
            Assert(!mc.CoverageOk&&!mc.Totals.ContainsKey("2026-12-21"),"nonzero missing details not zero");
            var zero=missing.Select(x=>x=="4.00"?"0.00":x).ToArray();
            Assert(CheckSnapshot(zero,mr,2026,12).CoverageOk&&CheckSnapshot(zero,mr,2026,12).Totals.ContainsKey("2026-12-21"),"explicit empty day");
            RemainingReadControls=5;Assert(!DebitReadControls(6)&&RemainingReadControls==5,"reject before fetching names");Assert(DebitReadControls(3)&&RemainingReadControls==2&&!DebitReadControls(3),"cumulative conservative read budget");RemainingReadControls=-1;bool bound;var clipped=ScopePrefix(missing,"2026-12-22",out bound);var clipRows=ParseAnchored(clipped,2026,12);Assert(bound&&clipRows.Count==1&&CheckSnapshot(clipped,clipRows,2026,12).CoverageOk,"unrequested older bad day does not affect range");var unsigned=new[]{"2026年12月","12月22日","出","1.00","入","0.00","购物","09:00","A","-1.00","理财","09:20","B","20.00","12月21日"};
            var ur=ParseAnchored(unsigned,2026,12);Assert(ur.Count==2&&Direction(ur[1])=="unknown"&&CheckSnapshot(unsigned,ur,2026,12).CoverageOk,"unsigned transaction retained without assigning its direction");
            Console.WriteLine("PASS: 20 additional range/audit tests");return 0;
        }


        sealed class Check {
            public int TimeLabels, Rows, CheckedDays, MatchedDays, UnmatchedDays, MissingDayHeaders; public Dictionary<string,decimal[]> Totals=new Dictionary<string,decimal[]>();
            public bool CoverageOk { get { return TimeLabels==Rows && UnmatchedDays==0 && MissingDayHeaders==0; } }
        }
        static Check CheckSnapshot(string[] lines, List<Row> rows, int year, int month, bool includeOldest=false) {
            var result=new Check { TimeLabels=lines.Count(l=>Time.IsMatch(Clean(l))), Rows=rows.Count };
            var dates=ResolveDays(lines);var dayTotals=new Dictionary<string,decimal[]>();
            var headers=new HashSet<string>();var timeCounts=new Dictionary<string,int>();string tail=null,current=null;bool orderOk=true;
            for(int i=0;i<lines.Length;i++) {
                if(!Day.IsMatch(Clean(lines[i]))){if(YearMonth.IsMatch(Clean(lines[i])))current=null;else if(current!=null&&Time.IsMatch(Clean(lines[i]))){int n;timeCounts.TryGetValue(current,out n);timeCounts[current]=n+1;}continue;}
                string date=dates[i];current=date;if(date==null){result.MissingDayHeaders++;continue;}
                if(tail!=null&&String.CompareOrdinal(date,tail)>0){result.UnmatchedDays++;orderOk=false;continue;}
                tail=date;
                if(!headers.Add(date)){result.UnmatchedDays++;orderOk=false;continue;}
                if(i+4>=lines.Length || Clean(lines[i+1])!="出" || Clean(lines[i+3])!="入")continue;
                decimal outTotal,inTotal;
                if(decimal.TryParse(MoneySigns.Replace(Clean(lines[i+2]),""),NumberStyles.Number,CultureInfo.InvariantCulture,out outTotal) &&
                   decimal.TryParse(MoneySigns.Replace(Clean(lines[i+4]),""),NumberStyles.Number,CultureInfo.InvariantCulture,out inTotal)&&outTotal>=0&&inTotal>=0)
                    dayTotals[date]=new[]{outTotal,inTotal};
            }
            var groups=rows.GroupBy(r=>r.Date).ToDictionary(x=>x.Key,x=>x.ToList());
            foreach(var date in groups.Keys)if(!headers.Contains(date))result.MissingDayHeaders++;
            foreach(var date in headers) {
                // The boundary is the oldest visible header, not the oldest successfully parsed transaction.
                if(date==tail&&!includeOldest)continue;
                decimal[] totals;
                if(!dayTotals.TryGetValue(date,out totals)){result.MissingDayHeaders++;continue;}
                List<Row> g;if(!groups.TryGetValue(date,out g))g=new List<Row>();
                result.CheckedDays++;
                var outSum=g.Where(r=>Direction(r)=="expense").Sum(r=>Math.Abs(r.Amount));
                var inSum=g.Where(r=>Direction(r)=="income").Sum(r=>Math.Abs(r.Amount));
                int labels;timeCounts.TryGetValue(date,out labels);if(outSum==totals[0]&&inSum==totals[1]&&labels==g.Count){result.MatchedDays++;result.Totals[date]=totals;}
                else result.UnmatchedDays++;
            }
            if(!orderOk)result.Totals.Clear();return result;
        }
        static void ReportProgress(int step,int count,string date,int cap,Stopwatch watch) { if(QuietCapture)return;
            if(Console.IsErrorRedirected) {
                if(step==0 || step%10==0 || (cap>0 && count>=cap))
                    Console.Error.WriteLine("进度：{0} 条，最早 {1}，已用 {2:mm\\:ss}",count,date,watch.Elapsed);
                return;
            }
            string meter;
            if(cap>0) {
                int filled=Math.Min(24,(int)((long)count*24/cap));
                meter="["+new string('#',filled)+new string('-',24-filled)+"] "+Math.Min(100,(int)((long)count*100/cap))+"%（数量上限）";
            } else meter="["+"|/-\\"[step%4]+"]  历史总量未知";
            Console.Error.Write("\r"+(meter+"  "+count+" 条 | "+date+" | "+watch.Elapsed.ToString(@"mm\:ss")).PadRight(85));
        }
    }
}
