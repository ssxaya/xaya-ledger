using System;
using System.Collections.Generic;
using System.Linq;
namespace XLedger {
internal static partial class Program {
    sealed class PriorRow {public string Id;public Row Row;}
    static List<PriorRow> PriorRows(Db d,string snapshot) {
        return d.Run("SELECT * FROM transactions WHERE snapshot_id=? ORDER BY source_ordinal",snapshot).Select(x=>new PriorRow{Id=TextVal(x,"record_id"),Row=new Row{Date=TextVal(x,"date"),Time=TextVal(x,"time"),Merchant=TextVal(x,"merchant"),Category=TextVal(x,"source_category"),AmountText=TextVal(x,"amount_text"),Amount=Num(x,"amount_minor")/100m,ExplicitDirection=TextVal(x,"direction"),Currency=TextVal(x,"currency"),ProviderId=TextVal(x,"provider_transaction_id")}}).ToList();
    }
    static bool Compatible(Row a,Row b){
        if(a.Date!=b.Date||Fen(a.Amount)!=Fen(b.Amount)||a.Currency!=b.Currency||Direction(a)!=Direction(b))return false;
        if(a.ProviderId!=null&&b.ProviderId!=null)return a.ProviderId==b.ProviderId;
        if(a.ProviderId!=null&&b.ProviderId==null)return false;
        int shared=0;
        foreach(var pair in new[]{new[]{a.Time,b.Time},new[]{a.Merchant,b.Merchant},new[]{a.Category,b.Category}}){
            if(pair[0]!=null&&pair[1]!=null){if(pair[0]!=pair[1])return false;shared++;}
        }
        return shared>=2;
    }
    static bool MatchPrior(List<PriorRow> old,List<Row> next,bool stable,out Dictionary<int,string> links){
        links=new Dictionary<int,string>();var used=new HashSet<int>();var accounted=new HashSet<int>();
        var a=Enumerable.Range(0,old.Count).GroupBy(i=>Finger(old[i].Row)).ToDictionary(g=>g.Key,g=>g.ToArray());
        var b=Enumerable.Range(0,next.Count).GroupBy(i=>Finger(next[i])).ToDictionary(g=>g.Key,g=>g.ToArray());
        var anchors=new List<KeyValuePair<int,int>>();
        foreach(var pair in a){
            int[] found;if(!b.TryGetValue(pair.Key,out found))continue;
            int n=Math.Min(pair.Value.Length,found.Length);
            for(int k=0;k<n;k++){accounted.Add(pair.Value[k]);used.Add(found[k]);}
            if(pair.Value.Length==1&&found.Length==1){links[found[0]]=old[pair.Value[0]].Id;anchors.Add(new KeyValuePair<int,int>(pair.Value[0],found[0]));}
        }
        anchors=anchors.OrderBy(x=>x.Key).ToList();if(anchors.Zip(anchors.Skip(1),(a1,b1)=>a1.Value<b1.Value).Any(x=>!x))stable=false;
        var missing=Enumerable.Range(0,old.Count).Where(i=>!accounted.Contains(i)).ToArray();var free=Enumerable.Range(0,next.Count).Where(i=>!used.Contains(i)).ToArray();
        if((long)missing.Length*free.Length>1000000)return false;
        var candidates=new Dictionary<int,List<int>>();
        foreach(int i in missing){
            int lo=-1,hi=next.Count;
            if(stable){foreach(var x in anchors){if(x.Key<i)lo=x.Value;else if(x.Key>i){hi=x.Value;break;}}}
            candidates[i]=free.Where(j=>j>lo&&j<hi&&Compatible(old[i].Row,next[j])).ToList();
        }
        // A unique, mutually exclusive match alone is eligible; ties stay unresolved.
        foreach(int i in missing){
            var set=candidates[i];if(set.Count!=1||candidates.Values.Count(v=>v.Contains(set[0]))!=1)return false;
            links[set[0]]=old[i].Id;
        }
        return true;
    }
    static void ResolvePendingDay(Db d,string source,string run,string day,List<Row> confirmed){
        var counts=confirmed.GroupBy(Finger).ToDictionary(g=>g.Key,g=>g.Count());
        var old=d.Run("SELECT observation_id,run_id,payload_json FROM observations WHERE source_id=? AND day=? AND state='pending' AND run_id<>?",source,day,run);
        foreach(var batch in old.GroupBy(x=>TextVal(x,"run_id"))){
            var remaining=new Dictionary<string,int>(counts);
            foreach(var item in batch){
                var p=Obj(Serializer.DeserializeObject(TextVal(item,"payload_json")),"pending observation");var amt=OptInt(p,"amount_minor",-9000000000000L,9000000000000L);if(!amt.HasValue)continue;
                var r=new Row{Date=day,Time=OptStr(p,"time",8),Category=OptStr(p,"category",1024),Merchant=OptStr(p,"merchant",4096),AmountText=OptStr(p,"amount_text"),Amount=amt.Value/100m,ExplicitDirection=OptStr(p,"direction")??"unknown",Currency=OptStr(p,"currency",3)??confirmed.Select(x=>x.Currency).FirstOrDefault(),ProviderId=OptStr(p,"provider_transaction_id")};
                string fp=Finger(r);int n;if(remaining.TryGetValue(fp,out n)&&n>0){remaining[fp]=n-1;d.Run("UPDATE observations SET state='resolved' WHERE observation_id=?",TextVal(item,"observation_id"));}
            }
        }
    }
    static void ResolveUndatedByID(Db d,RangeResult batch,string run,string source){
        if(batch.Version!=2)return;var metadata=Obj(Serializer.DeserializeObject(batch.Metadata),"metadata");
        string account=OptStr(metadata,"account_fingerprint");if(account==null)return;
        foreach(var o in batch.Observations.Where(x=>x.Day==null)){
            var raw=Obj(Serializer.DeserializeObject(o.Json),"observation");
            string id=OptStr(raw,"provider_transaction_id"),currency=OptStr(raw,"currency",3)??batch.Currency,direction=OptStr(raw,"direction"),merchant=OptStr(raw,"merchant",4096),time=OptStr(raw,"time",8);
            var amount=OptInt(raw,"amount_minor",-9000000000000L,9000000000000L);
            if(id==null||!amount.HasValue||currency==null||direction==null)continue;
            var matches=d.Run("SELECT t.*,cd.metadata_json FROM transactions t JOIN daily_snapshots s ON s.snapshot_id=t.snapshot_id JOIN capture_details cd ON cd.run_id=s.run_id WHERE s.source_id=? AND s.is_current=1 AND t.provider_transaction_id=?",source,id);
            if(matches.Count!=1)continue;var prior=matches[0];var md=Obj(Serializer.DeserializeObject(TextVal(prior,"metadata_json")),"prior metadata");
            if(OptStr(md,"account_fingerprint")!=account||Num(prior,"amount_minor")!=amount.Value||TextVal(prior,"currency")!=currency||TextVal(prior,"direction")!=direction||(merchant!=null&&TextVal(prior,"merchant")!=merchant)||(time!=null&&TextVal(prior,"time")!=time))continue;
            var date=TextVal(prior,"date");var dt=ParseDay(date);var y=OptInt(raw,"year",2000,2100);var m=OptInt(raw,"month",1,12);var day=OptInt(raw,"day",1,31);
            if(y.HasValue&&dt.Year!=y||m.HasValue&&dt.Month!=m||day.HasValue&&dt.Day!=day)continue;
            string oid=Hash(run+":"+o.Ordinal);d.Run("INSERT INTO observation_resolutions VALUES(?,?,?,?,?)",Id(),oid,date,"unique prior provider ID and matching source account/known facts",Stamp());d.Run("UPDATE observations SET day=?,state='resolved' WHERE observation_id=?",date,oid);d.Run("INSERT OR IGNORE INTO observation_links VALUES(?,?)",oid,TextVal(prior,"record_id"));
        }
    }
}
}
