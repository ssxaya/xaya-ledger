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
        public string Date, Time, Category, Merchant;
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
        internal static List<Row> Parse(IEnumerable<string> tokens) {
            var lines = tokens.Select(Clean).Where(x => x.Length > 0).ToArray();
            var result = new List<Row>();
            int year = 0, month = 0;
            string date = null;
            for (int i = 0; i < lines.Length; i++) {
                var ym = YearMonth.Match(lines[i]);
                if (ym.Success) {
                    year = int.Parse(ym.Groups[1].Value);
                    month = int.Parse(ym.Groups[2].Value);
                    date = null;
                    continue;
                }
                var dm = Day.Match(lines[i]);
                if (dm.Success) {
                    int m = int.Parse(dm.Groups[1].Value), d = int.Parse(dm.Groups[2].Value);
                    date = null;
                    if (year >= 2000 && year <= 2100 && month >= 1 && month <= 12 && m >= 1 && m <= 12) {
                        int y = year;
                        if (month == 1 && m == 12) y--;
                        else if (month == 12 && m == 1) y++;
                        if (d >= 1 && d <= DateTime.DaysInMonth(y, m))
                            date = new DateTime(y, m, d).ToString("yyyy-MM-dd");
                    }
                    continue;
                }
                if (date == null || i < 1 || i + 2 >= lines.Length || !Time.IsMatch(lines[i])) continue;
                string cat = lines[i-1], merchant = lines[i+1], amountText = lines[i+2];
                decimal amount;
                if (cat == "入" || cat == "出" || cat == "删除" || cat == "修改分类" ||
                    merchant == "删除" || merchant == "修改分类" || Time.IsMatch(merchant) || Day.IsMatch(merchant) ||
                    !Money.IsMatch(amountText) || !decimal.TryParse(MoneySigns.Replace(amountText, ""), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount))
                    continue;
                result.Add(new Row { Date=date, Time=lines[i], Category=cat, Merchant=merchant, Amount=amount, AmountText=amountText });
                i += 2;
            }
            return result;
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
        static string[] GetTextNodes(AutomationElement page) {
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
        static string[] GetDocumentLines(AutomationElement page) {
            object p;
            if (!page.TryGetCurrentPattern(TextPattern.Pattern, out p)) return new string[0];
            string txt = ((TextPattern)p).DocumentRange.GetText(200000);
            return txt.Split(new [] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(Clean).ToArray();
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
        static List<Row> Read(bool allowNavigate) {
            var window = FindWindow();
            var page = FindPage(window);
            var lines = GetTextNodes(page);
            if (!HasLedgerHeader(lines) && allowNavigate) {
                if(QuietCapture)throw new InvalidOperationException("未在明细页，延期采集。"); TryOpenDetails(page);
                for (int i=0;i<15;i++) {
                    Thread.Sleep(250);
                    try { page=FindPage(FindWindow()); lines=GetTextNodes(page); if(HasLedgerHeader(lines)) break; }
                    catch(InvalidOperationException) { if(i==14) throw; }
                    catch(ElementNotAvailableException) { if(i==14) throw; }
                }
            }
            var rows = HasLedgerHeader(lines) ? Parse(lines) : new List<Row>();
            if(rows.Count==0) {
                string[] full = GetDocumentLines(page);
                if (HasLedgerHeader(full)) rows=Parse(full);
            }
            if(rows.Count==0) throw new InvalidOperationException("未取得可验证的账单明细；请打开含交易的「明细」页重试。无法判断是空账单还是识别异常。");
            return rows;
        }
        static void Assert(bool b, string name) {
            if(!b) throw new Exception("Test failed: "+name);
        }
        static int SelfTest() {
            string[] lines = new [] {"记账本","全部类型","2026年12月","总支出","¥20.01","总入账","¥0.00","12月22日 昨天","出","1.20","入","0.00","餐饮","08:57","样例商户","-1.20","修改分类","删除","餐饮","08:57","样例商户","-1.20","修改分类","删除","理财","10:43","样例基金","100.00","12月21日 星期一","购物","08:52","样例便利店","-0.01","无效","25:71","错误","-2.00","上滑加载更多","明细","统计","设置"};
            var rows=Parse(lines);
            Assert(rows.Count==4,"row count; duplicates retained");
            Assert(rows[0].Date=="2026-12-22" && rows[0].Amount==-1.20m,"small expense");
            Assert(rows[1].Time=="08:57" && rows[1].Amount==rows[0].Amount,"same-time duplicate preserved");
            Assert(rows[2].Amount==100m && rows[2].AmountText=="100.00","unsigned value remains unsigned");
            Assert(rows[3].Date=="2026-12-21" && rows[3].Amount==-0.01m,"date and cent");
            Assert(Parse(new[]{"2027年1月","12月31日","购物","23:59","测试","-1.00"})[0].Date=="2026-12-31","year boundary");
            Assert(Parse(new[]{"2026年2月","2月30日","购物","09:09","测试","-1.00"}).Count==0,"invalid date");
            Assert(Parse(new[]{"餐饮","10:00","测试","-1.00"}).Count==0,"missing date");
            Console.WriteLine("PASS: 8 checks (synthetic; no personal data)");
            return 0;
        }

        static int Diagnose() {
            var page=FindPage(FindWindow());
            var all=new List<AutomationElement>(); all.Add(page);
            foreach(AutomationElement e in page.FindAll(TreeScope.Descendants,Condition.TrueCondition)) all.Add(e);
            foreach(var e in all) {
                try {
                    object p;
                    if(e.TryGetCurrentPattern(ScrollPattern.Pattern,out p)) {
                        var s=((ScrollPattern)p).Current;
                        Console.WriteLine("SCROLL type={0} vertical={1} percent={2} size={3}",e.Current.ControlType.ProgrammaticName,s.VerticallyScrollable,s.VerticalScrollPercent,s.VerticalViewSize);
                    }
                    string name=Clean(e.Current.Name);
                    if(YearMonth.IsMatch(name) || name=="上滑加载更多" || name=="明细") {
                        Console.WriteLine("CONTROL {0} {1} patterns={2} bounds={3}",YearMonth.IsMatch(name)?"YEAR_MONTH":name,e.Current.ControlType.ProgrammaticName,String.Join(",",e.GetSupportedPatterns().Select(q=>q.ProgrammaticName)),e.Current.BoundingRectangle);
                        var a=TreeWalker.ControlViewWalker.GetParent(e);
                        for(int i=0;i<3 && a!=null;i++,a=TreeWalker.ControlViewWalker.GetParent(a)) Console.WriteLine("ANCESTOR {0} {1}",a.Current.ControlType.ProgrammaticName,String.Join(",",a.GetSupportedPatterns().Select(q=>q.ProgrammaticName)));
                    }
                } catch(ElementNotAvailableException) {}
            }
            var nodes=GetTextNodes(page);var doc=GetDocumentLines(page);
            Console.WriteLine("NODE_ROWS={0} DOC_ROWS={1}",Parse(nodes).Count,Parse(doc).Count);
            return 0;
        }


        static int ScrollTest() {
            for(int i=0;i<8;i++) {
                var page=FindPage(FindWindow());
                var nodes=GetTextNodes(page);var rows=Parse(nodes);
                var month=nodes.FirstOrDefault(n=>YearMonth.IsMatch(n));
                var markers=nodes.Where(s=>s=="上滑加载更多" || s.Contains("没有更多") || s.Contains("暂无记录") || s.Contains("到底了") || s.Contains("已全部加载")).Distinct();
                object raw;
                if(!page.TryGetCurrentPattern(ScrollPattern.Pattern,out raw)) { Console.WriteLine("No page scroll pattern"); break;}
                var scroll=(ScrollPattern)raw;
                Console.WriteLine("STEP={0}, Month={1}, rows={2}, earliest={3}, marker={4}, pos={5}, size={6}, vertical={7}",
                    i,month,rows.Count,rows.Count>0?rows.Min(x=>x.Date):"none",string.Join(",",markers),scroll.Current.VerticalScrollPercent,scroll.Current.VerticalViewSize,scroll.Current.VerticallyScrollable);
                if(!scroll.Current.VerticallyScrollable) break;
                                var marker=page.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty,"上滑加载更多"));
                object item;
                GuardCapture(); scroll.SetScrollPercent(ScrollPattern.NoScroll,65);
                Thread.Sleep(350);
                GuardCapture(); scroll.SetScrollPercent(ScrollPattern.NoScroll,100);
                if(marker!=null && marker.TryGetCurrentPattern(ScrollItemPattern.Pattern,out item)) {GuardCapture(); ((ScrollItemPattern)item).ScrollIntoView();}
                Thread.Sleep(1200);
            }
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
            public bool Complete; public bool EndConfirmed; public Dictionary<string,decimal[]> Totals=new Dictionary<string,decimal[]>(); public HashSet<string> Verified=new HashSet<string>();
            public string Reason="";
            public int Steps, LoadedCount; public string LoadedOldest, LoadedNewest;
        }

        static void LimitResult(RangeResult r,int cap) {
            if(cap<=0||r.Rows.Count<cap)return;
            r.LoadedCount=r.Rows.Count; r.LoadedOldest=r.Rows.Last().Date; r.LoadedNewest=r.Rows.First().Date; r.Rows=r.Rows.Take(cap).ToList();
            var retained=new HashSet<string>(r.Rows.Select(x=>x.Date));
            r.Verified.IntersectWith(retained);
            foreach(var key in r.Totals.Keys.Where(x=>!retained.Contains(x)).ToList())r.Totals.Remove(key);
            if(r.Rows.Count>0)r.Verified.Remove(r.Rows.Last().Date);
            r.Complete=false;r.EndConfirmed=false;
            r.Reason="达到数量上限；尾日及更早历史未确认。";
        }

        static List<Row> ParseAnchored(string[] lines, int year, int month) {
            var adjusted = new List<string>(); int prevMonth=month;
            foreach(string raw in lines) {
                string line=Clean(raw); if(YearMonth.IsMatch(line)) continue;
                var match=Day.Match(line);
                if(match.Success) {
                    int m=int.Parse(match.Groups[1].Value);
                    if(m>=1 && m<=12) {
                        if(m>prevMonth) year--;
                        prevMonth=m;
                        adjusted.Add(year+"年"+m+"月");
                    }
                }
                adjusted.Add(line);
            }
            return Parse(adjusted);
        }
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
                List<Row> parsed=null;
                for(int retry=0;retry<10;retry++) {
                    try {
                        page=FindPage(FindWindow()); lines=GetTextNodes(page);
                        var candidate=ParseAnchored(lines,y,mth);
                        if(candidate.Count>0 && AllFilter(page,lines) && DateOrder(candidate) && Prefix(result.Rows,candidate) && CheckSnapshot(lines,candidate,y,mth).CoverageOk) {
                            parsed=candidate;break;
                        }
                    } catch(InvalidOperationException) {} catch(ElementNotAvailableException) {} catch(System.Runtime.InteropServices.COMException) {}
                    Thread.Sleep(500);
                }
                if(parsed==null) {result.Reason="列表刷新、顺序、前缀或逐日小计核对未通过；保留上一可靠结果";return result;}
                if(CancelCapture || (QuietCapture && !SafeQuiet(FindWindow()))) {result.Reason="用户取消或前台条件改变，保留上一可靠结果";return result;} bool growth=parsed.Count>result.Rows.Count;
                result.Rows=parsed; result.Totals=CheckSnapshot(lines,parsed,y,mth).Totals; result.Verified=new HashSet<string>(result.Totals.Keys); result.Steps=step; ReportProgress(step,parsed.Count,parsed[parsed.Count-1].Date,maxRecords,watch); if(maxRecords>0 && parsed.Count>=maxRecords) {LimitResult(result,maxRecords);return result;}
                
                if(Covers(parsed,cutoff)){result.Complete=true;result.Reason="已读取到请求起始日之前";return result;}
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
        static string Csv(string s,bool text) {
            s=s??"";
            if(text && s.Length>0 && "=+-@\t\r".IndexOf(s[0])>=0) s="'"+s;
            return "\""+s.Replace("\"","\"\"")+"\"";
        }
        static string Export(List<Row> rows,bool complete,string label) {
            var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"exports");
            Directory.CreateDirectory(folder);
            string name="wechat-"+label+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+(complete?"":"-partial")+"-"+Guid.NewGuid().ToString("N").Substring(0,6)+".csv";
            var path=Path.Combine(folder,name);
            var sb=new StringBuilder("日期,时间,分类,金额原文,商户\r\n");
            foreach(var r in rows) sb.AppendLine(String.Join(",",Csv(r.Date,false),Csv(r.Time,false),Csv(r.Category,true),Csv(r.AmountText,false),Csv(r.Merchant,true)));
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(file,new UTF8Encoding(true))) writer.Write(sb.ToString());
            return path;
        }
        static int RunRange(string[] args) {
            var now=DateTime.Today;
            string cutoff=null,label="all";
            if(args.Contains("--7")) {cutoff=now.AddDays(-6).ToString("yyyy-MM-dd");label="7d";}
            if(args.Contains("--14")) {cutoff=now.AddDays(-13).ToString("yyyy-MM-dd");label="14d";}
            if(args.Contains("--month")) {cutoff=now.AddMonths(-1).ToString("yyyy-MM-dd");label="month";}
            var result=Scan(cutoff,200,args.Contains("--cap2000")?2000:0);
            if(!Console.IsErrorRedirected) Console.Error.WriteLine(); var selected=result.Rows.Where(r=>cutoff==null || String.CompareOrdinal(r.Date,cutoff)>=0).Where(r=>String.CompareOrdinal(r.Date,now.ToString("yyyy-MM-dd"))<=0).ToList();
            Console.WriteLine("RANGE={0} COMPLETE={1} ROWS={2} LOADED={3} PAGES={4} EARLIEST={5} LATEST={6} REASON={7}",
                label,result.Complete,selected.Count,result.Rows.Count,result.Steps,selected.Count>0?selected.Min(r=>r.Date):"none",selected.Count>0?selected.Max(r=>r.Date):"none",result.Reason);
            if(args.Contains("--test-ranges")) {
                foreach(var span in new [] {new {label="7d",cut=now.AddDays(-6).ToString("yyyy-MM-dd")},new {label="14d",cut=now.AddDays(-13).ToString("yyyy-MM-dd")},new {label="month",cut=now.AddMonths(-1).ToString("yyyy-MM-dd")}}) {
                    var r=result.Rows.Where(x=>String.CompareOrdinal(x.Date,span.cut)>=0 && String.CompareOrdinal(x.Date,now.ToString("yyyy-MM-dd"))<=0).ToList();
                    Console.WriteLine("RANGE={0} COMPLETE={1} ROWS={2} START={3} END={4}",span.label,result.Complete||Covers(result.Rows,span.cut),r.Count,span.cut,now.ToString("yyyy-MM-dd"));
                }
            }
            if(args.Contains("--csv") && selected.Count>0) Console.WriteLine("CSV={0}",Export(selected,result.Complete,label));
            if(!args.Contains("--probe") && !args.Contains("--test-ranges")) {
                Console.WriteLine("日期\t时间\t分类\t金额原文\t商户");
                foreach(var r in selected) Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}",r.Date,r.Time,r.Category,r.AmountText,r.Merchant);
            }
            return result.Complete?0:3;
        }
        static int RangeTests() {
            SelfTest();
            var s=new[]{"2027年1月","1月1日","购物","08:00","A","-1.20","12月31日","餐饮","17:00","B","-0.01","2026年11月","11月30日","购物","09:20","C","-2.00"};
            var r=ParseAnchored(s,2027,1);
            Assert(r.Count==3 && r[1].Date=="2026-12-31" && r[2].Date=="2026-11-30","cross-year");
            Assert(DateOrder(r),"descending date");
            Assert(Prefix(r.Take(2).ToList(),r) && !Prefix(r,r.Take(2).ToList()),"prefix");
            Assert(Covers(r,"2026-12-01")&&!Covers(r,"2026-11-30"),"strict cutoff");
            Assert(Csv("=1+1",true)=="\"'=1+1\"","CSV formula prevention");
                        var auditData=new[]{"2026年12月","12月22日","出","2.40","入","0.00","餐饮","08:57","A","-1.20","餐饮","08:57","A","-1.20","12月21日","出","5.00","入","0.00","购物","09:00","B","-1.00"};
            var auditRows=ParseAnchored(auditData,2026,12);
            Assert(auditRows.Count==3,"duplicate retained in aggregate");
            Assert(CheckSnapshot(auditData,auditRows,2026,12).CoverageOk,"complete days reconcile; boundary day excluded");
            Assert(!CheckSnapshot(auditData,auditRows,2026,12,true).CoverageOk,"incomplete oldest day fails when claiming all");
            Assert(!CheckSnapshot(auditData,auditRows.Skip(1).ToList(),2026,12).CoverageOk,"missing parsed row detected");
            Assert(!Prefix(auditRows,new List<Row>{auditRows[0],auditRows[2],auditRows[1]}),"reordered page rejected");
            Assert(!Prefix(auditRows,new List<Row>{auditRows[2],auditRows[0],auditRows[1]}),"new head during read rejected");
            Assert(Prefix(auditRows.Take(1).ToList(),auditRows),"overlap preserves repeated records");
            Console.WriteLine("PASS: 12 additional range/audit tests");return 0;
        }


        sealed class Check {
            public int TimeLabels, Rows, CheckedDays, MatchedDays, UnmatchedDays, MissingDayHeaders; public Dictionary<string,decimal[]> Totals=new Dictionary<string,decimal[]>();
            public bool CoverageOk { get { return TimeLabels==Rows && UnmatchedDays==0 && MissingDayHeaders==0; } }
        }
        static Check CheckSnapshot(string[] lines, List<Row> rows, int year, int month, bool includeOldest=false) {
            var result=new Check { TimeLabels=lines.Count(l=>Time.IsMatch(Clean(l))), Rows=rows.Count };
            var dayTotals = new Dictionary<string,decimal[]>();
            int prevMonth=month;
            for(int i=0;i<lines.Length;i++) {
                var dm=Day.Match(Clean(lines[i])); if(!dm.Success)continue;
                int m=int.Parse(dm.Groups[1].Value), d=int.Parse(dm.Groups[2].Value);
                if(m<1 || m>12)continue;
                if(m>prevMonth)year--;prevMonth=m;
                if(d<1 || d>DateTime.DaysInMonth(year,m))continue;
                string date=new DateTime(year,m,d).ToString("yyyy-MM-dd");
                if(i+4>=lines.Length || Clean(lines[i+1])!="出" || Clean(lines[i+3])!="入")continue;
                decimal outTotal,inTotal;
                if(decimal.TryParse(MoneySigns.Replace(Clean(lines[i+2]),""),NumberStyles.Number,CultureInfo.InvariantCulture,out outTotal) &&
                   decimal.TryParse(MoneySigns.Replace(Clean(lines[i+4]),""),NumberStyles.Number,CultureInfo.InvariantCulture,out inTotal))
                    dayTotals[date]=new[]{outTotal,inTotal};
            }
            // The oldest loaded day may straddle a page; do not compare its full-day total.
            string tail=rows.Count>0?rows.Last().Date:"";
            foreach(var g in rows.GroupBy(r=>r.Date)) {
                if(g.Key==tail && !includeOldest)continue;
                decimal[] totals;
                if(!dayTotals.TryGetValue(g.Key,out totals)){result.MissingDayHeaders++;continue;}
                result.CheckedDays++;
                var outSum=g.Where(r=>r.AmountText.StartsWith("-")||r.AmountText.StartsWith("¥-")||r.AmountText.StartsWith("￥-")).Sum(r=>Math.Abs(r.Amount));
                var inSum=g.Where(r=>r.AmountText.StartsWith("+")||r.AmountText.StartsWith("¥+")||r.AmountText.StartsWith("￥+")).Sum(r=>Math.Abs(r.Amount));
                if(outSum==totals[0] && inSum==totals[1]){result.MatchedDays++; result.Totals[g.Key]=totals;}else result.UnmatchedDays++;
            }
            return result;
        }
        static int AuditLoaded() {
            var page=FindPage(FindWindow());
            var scroll=PageScroll(page);
            if(scroll.Current.VerticallyScrollable) scroll.SetScrollPercent(ScrollPattern.NoScroll,0);
            Thread.Sleep(650);
            page=FindPage(FindWindow());
            var lines=GetTextNodes(page);
            var ym=lines.Select(s=>YearMonth.Match(s)).FirstOrDefault(a=>a.Success);
            if(ym==null)throw new InvalidOperationException("无法确认顶部日期。");
            int y=int.Parse(ym.Groups[1].Value),m=int.Parse(ym.Groups[2].Value);
            var rows=ParseAnchored(lines,y,m);
            if(rows.Count==0)throw new InvalidOperationException("未取得可审计记录。");
            var q=CheckSnapshot(lines,rows,y,m);
            Thread.Sleep(650);
            var rows2=ParseAnchored(GetTextNodes(FindPage(FindWindow())),y,m);
            bool same=rows.Count==rows2.Count && Prefix(rows,rows2);
            Console.WriteLine("AUDIT_ROWS={0} TIME_LABELS={1} SAME_SNAPSHOT={2} DATE_ORDER={3} FULL_DAYS_CHECKED={4} MATCHED={5} MISMATCH={6} HEADER_MISSING={7} oldestDayExcluded=True",
                q.Rows,q.TimeLabels,same,DateOrder(rows),q.CheckedDays,q.MatchedDays,q.UnmatchedDays,q.MissingDayHeaders);
            return q.TimeLabels==q.Rows && same && DateOrder(rows) ? 0:3;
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
        static void Help() {
            Console.WriteLine("微信记账本范围采集器\n--7 / --14 / --month / --all : 范围\n--csv : 保存本地CSV\n--probe : 仅显示状态，不输出明细\n--cap2000 : 全量扫描2000条上限（不是完整历史）\n--audit-loaded : 审计当前已加载账单，不获取更早记录\n--self-test : 合成测试\n--help : 显示帮助");
        }

        [MTAThread]
        static int LegacyMain(string[] args) {
            Console.OutputEncoding = new UTF8Encoding(false);
            try {
                if(args.Contains("--help")) {Help();return 0;} if(args.Contains("--audit-loaded")) return AuditLoaded(); if(args.Contains("--self-test")) return RangeTests(); if(args.Contains("--all") || args.Contains("--7") || args.Contains("--14") || args.Contains("--month") || args.Contains("--test-ranges")) return RunRange(args); if(args.Contains("--diagnose")) return Diagnose(); if(args.Contains("--scroll-test")) return ScrollTest();
                bool probe=args.Contains("--probe");
                var rows=Read(args.Contains("--open-details"));
                Console.WriteLine("读取成功：当前已加载并可解析的 {0} 条记录（不是全月完整账单）。",rows.Count);
                Console.WriteLine("日期范围：{0} 至 {1}",rows.Min(r=>r.Date),rows.Max(r=>r.Date));
                if(!probe) {
                    Console.WriteLine("日期\t时间\t分类\t金额原文\t商户");
                    foreach(var r in rows) Console.WriteLine("{0}\t{1}\t{2}\t{3}\t{4}",r.Date,r.Time,r.Category,r.AmountText,r.Merchant);
                }
                return 0;
            } catch(Exception e) {
                // No dumps of document contents, UI trees, or financial information.
                Console.Error.WriteLine("读取未完成："+ (e is InvalidOperationException ? e.Message : e.GetType().Name + " (0x"+e.HResult.ToString("X8")+")"));
                return 2;
            }
        }
    }
}
