using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using XLedger.Output;
namespace XLedger {
internal static partial class Program {
    static Dictionary<string,string> DatasetFieldStatus(Dictionary<string,object> row,Dictionary<string,string> evidence){
        var states=new Dictionary<string,string>();string raw;Dictionary<string,object> fields=null;
        if(evidence.TryGetValue(TextVal(row,"record_id"),out raw)){var o=Obj(Serializer.DeserializeObject(raw),"observation");if(o.ContainsKey("field_status"))fields=Obj(o["field_status"],"field status");}
        foreach(var key in new[]{"date","time","category","merchant","amount_minor","amount_text","direction","currency","provider_transaction_id"}){
            string value=TextVal(row,key);if(value!=null&&!(key=="direction"&&value=="unknown"))states[key]="known";
            else states[key]=fields!=null&&fields.ContainsKey(key)?Convert.ToString(fields[key],CultureInfo.InvariantCulture):"unknown";
        }
        return states;
    }
    static int DatasetCommand(Args a){
        a.Only("--db","--provider","--source","--all-sources","--from","--to","--month","--category","--out");
        if(a.Has("--all-sources")&&(a.Has("--provider")||a.Has("--source")))throw new ArgumentException("Choose one source or --all-sources");
        if(a.Has("--month")&&(a.Has("--from")||a.Has("--to")))throw new ArgumentException("Choose month or dates");
        DateTime end=ParseDay(a.Get("--to",Iso(ChinaToday()))),start=ParseDay(a.Get("--from",Iso(end.AddDays(-29))));
        if(a.Has("--month")){start=ParseDay(a.Get("--month")+"-01");end=start.AddMonths(1).AddDays(-1);}
        if(start>end)throw new ArgumentException("Invalid range");
        string from=Iso(start),to=Iso(end);var output=a.Get("--out");
        var ds=new Dataset{schema_version=2,generated_at=Stamp(),range=new XLedger.Output.Range{from=from,to=to},filters=new Filters{category=a.Get("--category"),source_mode=a.Has("--all-sources")?"all":"single"}};
        var sources=new List<SourceInfo>();var rows=new List<Tx>();var warnings=new List<string>();
        using(var d=new Db(PathFor(a),false)){
            RequireSchema(d);d.Run("BEGIN");
            try{
                var selected=a.Has("--all-sources")?d.Run("SELECT DISTINCT source_id FROM capture_receipts ORDER BY source_id").Select(x=>TextVal(x,"source_id")).ToArray():new[]{Source(d,a,false)};
                if(selected.Length==0)throw new InvalidOperationException("No initialized source");if((long)selected.Length*((end-start).Days+1)>1000000)throw new InvalidOperationException("Too many source-days; split range");
                foreach(var source in selected){
                    int split=source.IndexOf(':');if(split<=0)throw new InvalidOperationException("Source has no versioned provider identity");
                    var meta=d.Run("SELECT DISTINCT currency,timezone FROM capture_receipts WHERE source_id=?",source);if(meta.Count==0)throw new InvalidOperationException("Source metadata unavailable");var currencies=meta.Select(x=>TextVal(x,"currency")).Where(x=>x!=null).Distinct().ToArray();var zones=meta.Select(x=>TextVal(x,"timezone")).Where(x=>x!=null&&x!="unknown").Distinct().ToArray();if(currencies.Length>1||zones.Length>1)throw new InvalidOperationException("Source metadata inconsistent");
                    var info=new SourceInfo{source=source,provider=source.Substring(0,split),source_id=source.Substring(split+1),currency=currencies.FirstOrDefault(),timezone=zones.FirstOrDefault()??"unknown"};
                    var snaps=d.Run("SELECT day,snapshot_id,observed_at,row_count,content_hash,source_income_minor,source_expense_minor FROM daily_snapshots WHERE source_id=? AND is_current=1 AND day BETWEEN ? AND ? ORDER BY day",source,from,to);
                    info.verified_days=snaps.Select(x=>TextVal(x,"day")).ToArray();info.snapshot_ids=snaps.Select(x=>TextVal(x,"snapshot_id")).ToArray();
                    var verification=d.Run("SELECT verified_at FROM day_verifications WHERE source_id=? AND day BETWEEN ? AND ?",source,from,to);info.as_of=verification.Count==0?snaps.Count==0?null:snaps.Select(x=>TextVal(x,"observed_at")).OrderBy(x=>x,StringComparer.Ordinal).Last():verification.Select(x=>TextVal(x,"verified_at")).OrderBy(x=>x,StringComparer.Ordinal).Last();
                    var latest=d.Run("SELECT status,finished_at FROM sync_runs WHERE source_id=? AND COALESCE(requested_from,observed_from,'0000-01-01')<=? AND COALESCE(requested_to,observed_to,'9999-12-31')>=? ORDER BY started_at DESC,rowid DESC LIMIT 1",source,to,from);info.latest_sync_status=latest.Count==0?"unknown":TextVal(latest[0],"status");info.latest_sync_at=latest.Count==0?null:TextVal(latest[0],"finished_at");info.pending_count=d.Count("SELECT count(*) AS n FROM observations WHERE source_id=? AND state='pending' AND (day IS NULL OR day BETWEEN ? AND ?)",source,from,to);
                    var staged=d.Run("SELECT day,state,observed_at FROM staged_snapshots WHERE source_id=? AND day BETWEEN ? AND ? AND state IN('partial','conflict') ORDER BY day",source,from,to);
                    info.freshness_complete=info.latest_sync_status=="complete"&&staged.Count==0&&info.pending_count==0;var v=new HashSet<string>(info.verified_days);
                    info.conflict_days=staged.Where(x=>TextVal(x,"state")=="conflict").Select(x=>TextVal(x,"day")).Distinct().OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                    info.partial_days=staged.Select(x=>TextVal(x,"day")).Where(x=>!v.Contains(x)).Distinct().OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                    var partial=new HashSet<string>(info.partial_days);var unknown=new List<string>();for(var day=start;day<=end;day=day.AddDays(1)){string k=Iso(day);if(!v.Contains(k)&&!partial.Contains(k))unknown.Add(k);}info.unknown_days=unknown.ToArray();
                    if(info.partial_days.Length>0||info.unknown_days.Length>0||info.conflict_days.Length>0)warnings.Add(source+": date coverage incomplete or conflict");
                    if(staged.Any(x=>TextVal(x,"state")=="partial"&&v.Contains(TextVal(x,"day"))))warnings.Add(source+": staged partial snapshots coexist with verified versions; current verified records retained");
                    if(!info.freshness_complete)warnings.Add(source+": latest relevant synchronization is incomplete or has unresolved observations ("+info.pending_count+")");
                    var n=d.Count("SELECT count(*) AS n FROM transactions t JOIN daily_snapshots s ON t.snapshot_id=s.snapshot_id WHERE s.is_current=1 AND s.source_id=? AND t.date BETWEEN ? AND ?",source,from,to);
                    if(n>100000-rows.Count)throw new InvalidOperationException("Too many rows; split date ranges");
                    var sourceRows=QueryRows(d,source,from,to,null);
                    if(sourceRows.Count!=n||snaps.Sum(x=>Num(x,"row_count"))!=n)throw new InvalidOperationException("Snapshot row count mismatch");
                    var grouped=sourceRows.GroupBy(x=>TextVal(x,"date")).ToDictionary(g=>g.Key,g=>g.ToList());
                    foreach(var snap in snaps){
                        List<Dictionary<string,object>> dayRows;if(!grouped.TryGetValue(TextVal(snap,"day"),out dayRows))dayRows=new List<Dictionary<string,object>>();
                        var actual=dayRows.Select(x=>new Row{Date=TextVal(x,"date"),Time=TextVal(x,"time"),Category=TextVal(x,"category"),Merchant=TextVal(x,"merchant"),AmountText=TextVal(x,"amount_text"),Amount=Num(x,"amount_minor")/100m,ExplicitDirection=TextVal(x,"direction"),Currency=TextVal(x,"currency"),ProviderId=TextVal(x,"provider_transaction_id")}).ToList();
                        if(actual.Count!=Num(snap,"row_count")||DayHash(actual)!=TextVal(snap,"content_hash")||!Reconciles(actual,new decimal[]{Num(snap,"source_expense_minor")/100m,Num(snap,"source_income_minor")/100m}))throw new InvalidOperationException("Snapshot reconciliation mismatch");
                    }
                    var evidence=d.Run("SELECT t.record_id,o.payload_json FROM transactions t JOIN daily_snapshots s ON s.snapshot_id=t.snapshot_id JOIN observation_links ol ON ol.record_id=t.record_id JOIN observations o ON o.observation_id=ol.observation_id WHERE s.is_current=1 AND s.source_id=? AND t.date BETWEEN ? AND ?",source,from,to).GroupBy(x=>TextVal(x,"record_id")).ToDictionary(g=>g.Key,g=>TextVal(g.First(),"payload_json"));
                    foreach(var x in sourceRows.Where(x=>ds.filters.category==null||TextVal(x,"category")==ds.filters.category))rows.Add(new Tx{source=source,date=TextVal(x,"date"),time=TextVal(x,"time"),category=TextVal(x,"category"),merchant=TextVal(x,"merchant"),amount_text=TextVal(x,"amount_text"),direction=TextVal(x,"direction"),currency=TextVal(x,"currency"),provider_transaction_id=TextVal(x,"provider_transaction_id"),amount_minor=Num(x,"amount_minor"),field_status=DatasetFieldStatus(x,evidence)});
                    var missing=rows.Where(r=>r.source==source).SelectMany(r=>r.field_status.Where(x=>x.Value!="known")).GroupBy(x=>x.Key+"="+x.Value).Select(g=>g.Key+": "+g.Count()).ToArray();if(missing.Length>0)warnings.Add(source+": field availability "+String.Join("; ",missing));sources.Add(info);
                }
                d.Run("COMMIT");
            }catch{d.Run("ROLLBACK");throw;}
        }
        if(ds.filters.category!=null)warnings.Add("Filtered category: "+ds.filters.category+"; coverage refers to full source snapshots");ds.sources=sources.ToArray();ds.rows=rows.ToArray();ds.warnings=warnings.ToArray();ds.historical_complete=ds.sources.All(s=>s.partial_days.Length==0&&s.unknown_days.Length==0&&s.conflict_days.Length==0);ds.complete=ds.historical_complete&&ds.sources.All(s=>s.freshness_complete);
        ds.aggregates=OutputData.Compute(ds);ds.dataset_id=OutputData.DatasetId(ds);OutputData.Validate(ds);
        string data=OutputData.Json(ds);if(OutputData.Utf8.GetByteCount(data)>OutputData.Limit)throw new InvalidOperationException("Dataset size exceeds 32 MiB; split date ranges");
        if(output==null)Console.WriteLine(data);else {OutputData.WriteText(output,data);Console.WriteLine(OutputData.Json(new{status=ds.complete?"complete":"partial",dataset_id=ds.dataset_id,row_count=ds.rows.Length,file=Path.GetFullPath(output)}));}
        return ds.complete?0:3;
    }
}
}
