using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace XLedger.Output {
internal static class ReportProgram {
    const int ChartLimit = 48;
    static string T(string s){return ReportLocale.Text(s);}
    static string E(string value) { return WebUtility.HtmlEncode((value??"").Replace("\0","\uFFFD")); }
    static string N(long n) { return n.ToString("N0",CultureInfo.InvariantCulture); }
    static string F(decimal n) { return n.ToString("0.####",CultureInfo.InvariantCulture); }
    static string Width(long value,long maximum) {
        if(maximum<=0||value<=0) return "0";
        return F(Math.Min(100m,100m*(decimal)value/maximum));
    }
    // Display policy belongs to the report generator, never the captured Dataset.
    sealed class CurrencyDisplay {internal string Symbol,Name;internal int Scale,Decimals;}
    static readonly Dictionary<string,CurrencyDisplay> CurrencyDisplays=new Dictionary<string,CurrencyDisplay>(StringComparer.Ordinal){
        {"CNY",new CurrencyDisplay{Symbol="¥",Name="Chinese yuan",Scale=100,Decimals=2}},
        {"USD",new CurrencyDisplay{Symbol="$",Name="US dollar",Scale=100,Decimals=2}}
    };
    static CurrencyDisplay CurrencyStyle(string currency){CurrencyDisplay style;return currency!=null&&CurrencyDisplays.TryGetValue(currency,out style)?style:null;}
    static string Currency(string currency) {
        var style=CurrencyStyle(currency);return style!=null?T(style.Name)+" ("+style.Symbol+")":currency??T("Unknown currency");
    }
    static void Write(TextWriter w,string line) { w.WriteLine(line); }
    static void LabelValue(TextWriter w,string label,string value) {
        Write(w,"<div class=\"metric\"><dt>"+E(T(label))+"</dt><dd>"+E(value)+"</dd></div>");
    }
    static string DisplayMoney(long minor,string currency) {
        var style=CurrencyStyle(currency);
        if(style==null)return N(minor)+" "+Currency(currency)+" "+T("minor units");
        return (minor<0?"-":"")+style.Symbol+(Math.Abs((decimal)minor)/style.Scale).ToString("N"+style.Decimals,CultureInfo.InvariantCulture);
    }
    static string MoneyCell(long value,string currency){return "<td class=\"num\">"+E(DisplayMoney(value,currency))+"</td>";}
    static void MoneyMetric(TextWriter w,string label,long value,string currency,bool available) {
        Write(w,"<div class=\"metric\"><dt>"+E(T(label))+"</dt><dd>"+(available?E(DisplayMoney(value,currency)):"—")+(available?"":"<span class=\"unit\">"+T("No verified data")+"</span>")+"</dd></div>");
    }
    static string Cell(string value) {return "<td>"+E(value)+"</td>";}
    static string Number(long value) {return "<td class=\"num\">"+N(value)+"</td>";}
    static string Category(string cat) {return String.IsNullOrEmpty(cat)?T("Uncategorized"):cat;}
    static string Bar(long amount,long maximum,string style) {
        return "<div class=\"bar-track\" aria-hidden=\"true\"><span class=\"bar "+style+"\" style=\"width:"+Width(amount,maximum)+"%\"></span></div>";
    }
    static void PlotRow(TextWriter w,string label,long income,long expense,long maximum,string detail,bool available,string currency) {
        Write(w,"<tr><th scope=\"row\">"+E(label)+"<span class=\"muted sub\">"+E(detail)+"</span></th>");
        if(available) {
            Write(w,"<td class=\"plot income-col\"><span class=\"num\">"+E(DisplayMoney(income,currency))+"</span>"+Bar(income,maximum,"income")+"</td>");
            Write(w,"<td class=\"plot expense-col\"><span class=\"num\">"+E(DisplayMoney(expense,currency))+"</span>"+Bar(expense,maximum,"expense")+"</td></tr>");
        } else Write(w,"<td class=\"gap\" colspan=\"2\">— &nbsp; "+T("No verified data")+"</td></tr>");
    }
    static void ChartHead(TextWriter w,string caption) {
        Write(w,"<div class=\"table-wrap\"><table class=\"chart\"><caption>"+E(T(caption))+"</caption><thead><tr><th scope=\"col\">"+T("Period / category")+"</th><th scope=\"col\">"+T("Income")+"</th><th scope=\"col\">"+T("Expense")+"</th></tr></thead><tbody>");
    }
    static void ChartEnd(TextWriter w) {Write(w,"</tbody></table></div>");}
    static void Warnings(TextWriter w,Dataset ds) {
        if(!ds.complete) {
            Write(w,"<aside class=\"alert\"><strong>"+T("Coverage is incomplete or has conflicts.")+"</strong> "+T("The figures below include verified snapshot rows only. Partial and unknown periods are not treated as zero; an existing verified snapshot may still have a conflict.")+"</aside>");
        }
        if(ds.warnings.Length>0) {
            Write(w,"<details open class=\"alert\"><summary>"+T("Data notices")+" ("+ds.warnings.Length.ToString(CultureInfo.InvariantCulture)+")</summary><ul>");
            foreach(string warning in ds.warnings)Write(w,"<li>"+E(ReportLocale.Warning(warning))+"</li>");
            Write(w,"</ul></details>");
        }
    }
    static void Coverage(TextWriter w,SourceInfo src,Range range) {
        long all=(OutputData.Day(range.to)-OutputData.Day(range.from)).Days+1;
        var parts=new[]{new{label="Verified",style="verified",n=src.verified_days.Length},new{label="Partial",style="partial",n=src.partial_days.Length},new{label="Unknown",style="unknown",n=src.unknown_days.Length}};
        Write(w,"<h3>"+T("Coverage")+"</h3><div class=\"coverage-bar\" aria-hidden=\"true\">");
        foreach(var p in parts)Write(w,"<span class=\""+p.style+"\" style=\"width:"+Width(p.n,all)+"%\"></span>");
        Write(w,"</div><ul class=\"legend\">");
        foreach(var p in parts)Write(w,"<li><span class=\"dot "+p.style+"\" aria-hidden=\"true\"></span>"+E(T(p.label))+": <strong>"+N(p.n)+"</strong></li>");
        Write(w,"<li><span class=\"dot conflict\" aria-hidden=\"true\"></span>"+T("Conflicts")+": <strong>"+N(src.conflict_days.Length)+"</strong> <span class=\"muted\">"+T("(overlap possible)")+"</span></li></ul>");
        Write(w,"<p class=\"muted\">"+T("Snapshot as of")+": "+E(src.as_of??T("unknown"))+". "+T("Time zone")+": "+E(src.timezone)+".</p>");
        if(src.conflict_days.Length>0)
            Write(w,"<p class=\"alert small\">"+T("Conflict days can overlap verified, partial, or unknown coverage. A verified day with a conflict still contributes its current verified snapshot to the totals.")+"</p>");
    }
    sealed class Bucket {
        internal DateTime start,end;
        internal int verified,partial,unknown,conflicts;
        internal long income,expense;
    }
    static string State(string day,Dictionary<string,string> status,HashSet<string> conflict) {
        string state=status[day];
        return conflict.Contains(day)?T(state)+T(" + conflict"):T(state);
    }
    static void Daily(TextWriter w,SourceInfo src,Range range,Dictionary<string,Aggregate> daily) {
        var status=new Dictionary<string,string>();var conflict=new HashSet<string>(src.conflict_days);
        foreach(string d in src.verified_days)status.Add(d,"Verified");
        foreach(string d in src.partial_days)status.Add(d,"Partial");
        foreach(string d in src.unknown_days)status.Add(d,"Unknown");
        DateTime start=OutputData.Day(range.from),end=OutputData.Day(range.to);
        int days=(end-start).Days+1, step=Math.Max(1,(days+ChartLimit-1)/ChartLimit);
        var buckets=new List<Bucket>();
        for(int i=0;i<days;) {
            int len=Math.Min(step,days-i);
            var bucket=new Bucket{start=start.AddDays(i),end=start.AddDays(i+len-1)};
            for(int j=0;j<len;j++) {
                string date=OutputData.Iso(start.AddDays(i+j));
                switch(status[date]) {
                    case "Verified":
                        bucket.verified++;
                        checked{bucket.income+=daily[date].income_minor;bucket.expense+=daily[date].expense_minor;}
                        break;
                    case "Partial":bucket.partial++;break;
                    default:bucket.unknown++;break;
                }
                if(conflict.Contains(date))bucket.conflicts++;
            }
            buckets.Add(bucket);i+=len;
        }
        long maximum=buckets.Max(x=>Math.Max(x.income,x.expense));
        Write(w,"<h3>"+T("Daily cash flow")+"</h3><p class=\"muted\">"+(step>1?T("Periods are combined into up to ")+ChartLimit.ToString(CultureInfo.InvariantCulture)+T(" fixed-width date buckets; only verified days are summed."):T("Each row represents one calendar day."))+T(" Bars share a common scale for this source.")+"</p>");
        ChartHead(w,"Income and expense by date");
        foreach(var b in buckets) {
            string label=OutputData.Iso(b.start)+(b.start==b.end?"":" – "+OutputData.Iso(b.end));
            string coverage;
            if(step==1)coverage=State(OutputData.Iso(b.start),status,conflict);
            else coverage=N(b.verified)+T(" verified")+" · "+N(b.partial)+T(" partial")+" · "+N(b.unknown)+T(" unknown")+(b.conflicts>0?" · "+N(b.conflicts)+T(" conflicts"):"");
            PlotRow(w,label,b.income,b.expense,maximum,coverage,b.verified>0,src.currency);
        }
        ChartEnd(w);
        Write(w,"<details><summary>"+T("Daily figures and verification status")+" ("+N(days)+T(" days")+")</summary><div class=\"table-wrap\"><table><caption>"+T("Daily monetary figures")+"</caption><thead><tr><th scope=\"col\">"+T("Date")+"</th><th scope=\"col\">"+T("Coverage")+"</th><th scope=\"col\">"+T("Transactions")+"</th><th scope=\"col\">"+T("Income")+"</th><th scope=\"col\">"+T("Expense")+"</th><th scope=\"col\">"+T("Net")+"</th><th scope=\"col\">"+T("Transfer (signed)")+"</th><th scope=\"col\">"+T("Unknown (signed)")+"</th></tr></thead><tbody>");
        for(int i=0;i<days;i++) {
            string day=OutputData.Iso(start.AddDays(i)),state=status[day];
            Write(w,"<tr><th scope=\"row\">"+E(day)+"</th>"+Cell(State(day,status,conflict)));
            Aggregate row;
            if(daily.TryGetValue(day,out row))Write(w,Number(row.count)+MoneyCell(row.income_minor,src.currency)+MoneyCell(row.expense_minor,src.currency)+MoneyCell(row.net_minor,src.currency)+MoneyCell(row.transfer_minor,src.currency)+MoneyCell(row.unknown_minor,src.currency)+"</tr>");
            else Write(w,"<td class=\"gap\" colspan=\"6\">— &nbsp; "+T("No verified data")+"</td></tr>");
        }
        Write(w,"</tbody></table></div></details>");
    }
    static void Categories(TextWriter w,Aggregate[] cats,string currency) {
        Write(w,"<h3>"+T("Cash flow by category")+"</h3>");
        if(cats.Length==0) {
            Write(w,"<p class=\"muted\">"+T("No category records in verified rows.")+"</p>");return;
        }
        long maximum=cats.Max(x=>Math.Max(x.income_minor,x.expense_minor));
        // The visual preview is bounded; the expandable table retains every category.
        var top=cats.OrderByDescending(x=>Math.Max(x.income_minor,x.expense_minor)).ThenBy(x=>x.category,StringComparer.Ordinal).Take(ChartLimit).ToArray();
        Write(w,"<p class=\"muted\">"+(cats.Length>ChartLimit?T("Largest ")+ChartLimit.ToString(CultureInfo.InvariantCulture)+T(" categories by income or expense shown. All categories are listed below. "):"")+T("Bar lengths use the same scale.")+"</p>");
        ChartHead(w,"Income and expense by category");
        foreach(var a in top)PlotRow(w,Category(a.category),a.income_minor,a.expense_minor,maximum,N(a.count)+T(" records"),true,currency);
        ChartEnd(w);
        Write(w,"<details><summary>"+T("All category figures")+" ("+N(cats.Length)+")</summary><div class=\"table-wrap\"><table><caption>"+T("Category monetary figures")+"</caption><thead><tr><th scope=\"col\">"+T("Category")+"</th><th scope=\"col\">"+T("Transactions")+"</th><th scope=\"col\">"+T("Income")+"</th><th scope=\"col\">"+T("Expense")+"</th><th scope=\"col\">"+T("Net")+"</th><th scope=\"col\">"+T("Transfer (signed)")+"</th><th scope=\"col\">"+T("Unknown (signed)")+"</th></tr></thead><tbody>");
        foreach(var a in cats.OrderBy(x=>x.category,StringComparer.Ordinal))Write(w,"<tr><th scope=\"row\">"+E(Category(a.category))+"</th>"+Number(a.count)+MoneyCell(a.income_minor,currency)+MoneyCell(a.expense_minor,currency)+MoneyCell(a.net_minor,currency)+MoneyCell(a.transfer_minor,currency)+MoneyCell(a.unknown_minor,currency)+"</tr>");
        Write(w,"</tbody></table></div></details>");
    }
    static void Section(TextWriter w,SourceInfo src,Dataset ds,Aggregate[] aggregates,int index) {
        var total=aggregates.Single(x=>x.dimension=="total");
        string currency=src.currency;
        bool verified=src.partial_days.Length==0&&src.unknown_days.Length==0&&src.conflict_days.Length==0&&(ds.schema_version==1||src.freshness_complete);
        Write(w,"<section class=\"source\" id=\"source-"+index.ToString(CultureInfo.InvariantCulture)+"\"><header class=\"source-head\"><div><span class=\"eyebrow\">"+T("SOURCE / ")+E(Currency(currency))+"</span><h2>"+E(src.source)+"</h2></div><span class=\"badge "+(verified?"good":"warn")+"\">"+(verified?T("Verified coverage"):T("Check coverage"))+"</span></header>");
        Write(w,"<dl class=\"metrics\">");
        bool hasVerified=src.verified_days.Length>0;
        MoneyMetric(w,"Income",total.income_minor,currency,hasVerified);MoneyMetric(w,"Expenses",total.expense_minor,currency,hasVerified);
        MoneyMetric(w,"Net (income − expense)",total.net_minor,currency,hasVerified);LabelValue(w,"Verified transaction records",N(total.count));
        MoneyMetric(w,"Transfers (signed)",total.transfer_minor,currency,hasVerified);MoneyMetric(w,"Unknown direction (signed)",total.unknown_minor,currency,hasVerified);
        Write(w,"</dl><p class=\"muted\">"+T("Amounts are shown in currency units when the conversion is known; otherwise explicitly labeled minor units. Net means income minus expense only; it is not an account balance. Transfers and unknown-direction amounts are displayed separately. No sources or currencies are combined.")+"</p>");
        if(src.verified_days.Length==0)Write(w,"<p class=\"alert small\">"+T("There are no verified days for this source. Cash flow is unknown, not an observed zero balance or zero cash flow over the requested dates.")+"</p>");
        Coverage(w,src,ds.range);if(ds.schema_version==2)Write(w,"<p class=\"muted\">"+T("Latest sync")+": "+E(T(src.latest_sync_status??"unknown"))+" · "+T("Pending observations")+": "+N(src.pending_count)+" · "+T(src.freshness_complete?"fresh":"stale")+"</p>");
        Daily(w,src,ds.range,aggregates.Where(a=>a.dimension=="day").ToDictionary(a=>a.date));
        Categories(w,aggregates.Where(a=>a.dimension=="category").ToArray(),currency);
        Write(w,"</section>");
    }
    static void Generate(TextWriter w,Dataset ds) {
        Write(w,"<!doctype html><html lang=\""+(ReportLocale.Chinese?"zh-CN":"en")+"\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\"><title>Xaya's Ledger | "+E(ds.range.from)+" – "+E(ds.range.to)+"</title><style>");
        Write(w,@"*{box-sizing:border-box}html{color-scheme:light}body{margin:0;color:#162639;background:#eef3f8;font:15px/1.55 system-ui,-apple-system,'Segoe UI',sans-serif}main{max-width:1200px;margin:auto;padding:22px}.hero{background:#13263b;color:#fff;padding:clamp(22px,4vw,46px);border-radius:22px;margin-bottom:22px;box-shadow:0 12px 32px #172e481e}.hero h1{font-size:clamp(2rem,5.5vw,3.6rem);line-height:1.1;margin:8px 0;letter-spacing:-.035em}.hero p{color:#d5e4f2;margin:8px 0}.eyebrow{font-size:.76rem;letter-spacing:.11em;font-weight:700;text-transform:uppercase}.hero .eyebrow{color:#a8d4e3}.hero-stats{display:flex;flex-wrap:wrap;gap:12px;margin-top:22px}.hero-stats span{border:1px solid #b6d4e444;border-radius:10px;padding:10px 14px;background:#ffffff12}.source{margin:20px 0;background:#fff;border:1px solid #dce5ee;border-radius:18px;padding:clamp(16px,3vw,30px);box-shadow:0 8px 18px #172e4809;overflow:hidden}.source-head{display:flex;justify-content:space-between;align-items:start;gap:16px;flex-wrap:wrap}.source-head .eyebrow{color:#366d8a}.source h2{font-size:clamp(1.25rem,3vw,1.8rem);margin:4px 0 14px;overflow-wrap:anywhere}.source h3{margin:30px 0 6px;font-size:1.13rem}.badge{font-size:.82rem;font-weight:700;padding:5px 10px;border-radius:99px}.good{background:#e1f3ee;color:#126750}.warn{background:#fff0d4;color:#875800}.metrics{margin:0;display:grid;grid-template-columns:repeat(auto-fit,minmax(178px,1fr));gap:12px}.metric{border:1px solid #e2ebf1;border-radius:12px;padding:15px;background:#f7fafc;min-width:0}.metric dt{color:#4c6070;font-size:.83rem;font-weight:600}.metric dd{margin:3px 0 0;font-size:clamp(1.12rem,2.6vw,1.72rem);line-height:1.25;font-weight:700;overflow-wrap:anywhere;font-variant-numeric:tabular-nums}.unit{display:block;color:#52687a;font-weight:500;font-size:.71rem;margin-top:4px}.muted{color:#52687a;font-size:.88rem;overflow-wrap:anywhere}.sub{display:block;font-weight:normal}.coverage-bar{height:14px;overflow:hidden;border:1px solid #d8e3ea;border-radius:30px;background:#e8ecef;display:flex}.coverage-bar span{height:100%;display:block}.verified{background:#27846d}.partial{background:#d48a24}.unknown{background:#99a6b2}.conflict{background:#a44767}.legend{list-style:none;padding:0;display:flex;flex-wrap:wrap;gap:10px 20px}.dot{display:inline-block;width:10px;height:10px;border-radius:50%;margin-right:6px}.alert{background:#fff7e8;border:1px solid #efd6a4;border-left:4px solid #be811d;color:#654716;border-radius:10px;padding:14px 16px;margin:12px 0;overflow-wrap:anywhere}.small{font-size:.9rem}.table-wrap{overflow:auto;margin:10px 0}.table-wrap table{border-collapse:collapse;width:100%;font-size:.87rem;text-align:left}.table-wrap caption{text-align:left;font-weight:700;color:#486273;padding:6px 0}.table-wrap thead{background:#edf3f7}.table-wrap th,.table-wrap td{border-bottom:1px solid #e2e9ef;padding:8px 10px;vertical-align:top;overflow-wrap:anywhere}.table-wrap tbody tr:nth-child(even){background:#fafbfc}.table-wrap th{font-weight:600}.num{text-align:right;white-space:nowrap;font-variant-numeric:tabular-nums}.chart th:first-child{width:38%}.chart td{width:31%;min-width:100px;vertical-align:middle}.plot .num{display:block;text-align:left;font-size:.8rem;line-height:1.2}.bar-track{height:9px;background:#edf1f4;border-radius:8px;overflow:hidden;margin:4px 0 3px}.bar{height:100%;display:block;border-radius:8px}.income{background:#288e74}.expense{background:#cc7841}.gap{color:#576b7d;background:#edf1f4!important;font-style:italic;text-align:center}.income-col .num{color:#146c56}.expense-col .num{color:#924d24}details{border:1px solid #e1e9ef;border-radius:10px;padding:10px 13px;margin:14px 0}summary{cursor:pointer;font-weight:650;color:#334e63}nav{background:#fff;border:1px solid #dce5ee;border-radius:10px;padding:12px 16px}nav ul{list-style:none;display:flex;flex-wrap:wrap;gap:8px 15px;margin:4px 0;padding:0}a{color:#22617b;text-decoration:underline;overflow-wrap:anywhere}footer{padding:14px;color:#52687a;font-size:.82rem;overflow-wrap:anywhere}abbr{text-decoration:none}code{overflow-wrap:anywhere}@media(max-width:540px){main{padding:10px}.hero{padding:20px;border-radius:14px}.metrics{grid-template-columns:repeat(2,minmax(0,1fr));gap:8px}.metric{padding:10px}.metric dd{font-size:1.1rem}.chart th:first-child{min-width:110px}.chart td{min-width:82px}.table-wrap th,.table-wrap td{padding:7px 5px}.source{padding:14px;border-radius:13px}}@media print{body{background:#fff}.hero{background:#fff;color:#162639;border:1px solid #ddd;box-shadow:none}.hero p,.hero .eyebrow{color:#162639}.source{box-shadow:none;break-inside:auto}.bar,.dot,.coverage-bar span{print-color-adjust:exact;-webkit-print-color-adjust:exact}.table-wrap{overflow:visible}nav{display:none}}");
        Write(w,"</style></head><body><main><header class=\"hero\"><span class=\"eyebrow\">"+T("XAYA'S LEDGER / LOCAL REPORT")+"</span><h1>"+T("Cash flow report")+"</h1><p>"+E(ds.range.from)+" – "+E(ds.range.to)+"</p><div class=\"hero-stats\"><span>"+N(ds.sources.Length)+T(" sources")+"</span><span>"+N(ds.rows.Length)+T(" verified records")+"</span><span>"+(ds.complete?T("Verified coverage"):T("Partial / conflict coverage"))+"</span></div></header>");
        Warnings(w,ds);
        var grouped=ds.aggregates.GroupBy(a=>a.source).ToDictionary(g=>g.Key,g=>g.ToArray());
        var sources=ds.sources.OrderBy(x=>x.source,StringComparer.Ordinal).ToArray();
        if(sources.Length>1) {
            Write(w,"<nav aria-label=\""+T("Report sources")+"\"><strong>"+T("Jump to source")+"</strong><ul>");
            for(int i=0;i<sources.Length;i++)Write(w,"<li><a href=\"#source-"+i.ToString(CultureInfo.InvariantCulture)+"\">"+E(sources[i].source)+" ("+E(Currency(sources[i].currency))+")</a></li>");
            Write(w,"</ul></nav>");
        }
        for(int i=0;i<sources.Length;i++)Section(w,sources[i],ds,grouped[sources[i].source],i);
        Write(w,"<footer>"+T("Dataset")+": <code>"+E(ds.dataset_id)+"</code><br>"+T("Snapshot export timestamp")+": "+E(ds.generated_at)+"<br>"+T("Generated by xledger-gen-report 0.6.0 · All charts are local and use verified data.")+"</footer></main></body></html>");
    }
    static int Main(string[] args) {
        Console.OutputEncoding=OutputData.Utf8;
        if(args.Length==1&&(args[0]=="--help"||args[0]=="-h")){Console.WriteLine("xledger-gen-report --input dataset.json --format html --out REPORT.html [--lang en|zh]");return 0;}
        try {
            var opts=new Dictionary<string,string>(StringComparer.Ordinal);
            for(int i=0;i<args.Length;i+=2) {
                if(i+1>=args.Length||!new[]{"--input","--format","--out","--lang"}.Contains(args[i])||opts.ContainsKey(args[i]))throw new ArgumentException("Invalid or duplicate CLI option.");
                opts.Add(args[i],args[i+1]);
            }
            if(!opts.ContainsKey("--input")||!opts.ContainsKey("--format")||!opts.ContainsKey("--out")||opts["--format"]!="html"||String.IsNullOrWhiteSpace(opts["--input"])||String.IsNullOrWhiteSpace(opts["--out"]))throw new ArgumentException("Expected --input DATASET --format html --out FILE.");
            string lang=opts.ContainsKey("--lang")?opts["--lang"].ToLowerInvariant():"en";if(lang!="en"&&lang!="zh")throw new ArgumentException("Language must be en or zh.");ReportLocale.Chinese=lang=="zh";string path=opts["--out"];
            var ds=OutputData.Load(opts["--input"]);
            OutputData.WriteAtomic(path,stream=>{using(var writer=new StreamWriter(stream,OutputData.Utf8,65536,true))Generate(writer,ds);});
            return OutputData.Manifest(ds,"report",path);
        } catch(ArgumentException ex){Console.Error.WriteLine(ex.Message);return 2;}
          catch(InvalidDataException ex){Console.Error.WriteLine(ex.Message);return 2;}
          catch(Exception ex){Console.Error.WriteLine("Report generation failed: "+ex.GetType().Name);return 2;}
    }
}
}
