using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
namespace XLedger {
internal static partial class Program {
    static string OptStr(Dictionary<string,object> d,string k,int max=256){return d.ContainsKey(k)?Str(d,k,max,true):null;}
    static long? OptInt(Dictionary<string,object> d,string k,long lo,long hi){return !d.ContainsKey(k)||d[k]==null?(long?)null:Integer(d,k,lo,hi);}
    static string OptDay(Dictionary<string,object> d,string key){var s=OptStr(d,key,10);if(s!=null)ParseDay(s);return s;}
    static void FieldStates(Dictionary<string,object> row){
        if(!row.ContainsKey("field_status"))return;
        var states=Obj(row["field_status"],"field_status");var allowed=new[]{"known","unsupported","unknown","not_applicable","disabled"};
        foreach(var st in states){
            Need(new[]{"date","year","month","day","time","merchant","category","amount_minor","amount_text","direction","currency","provider_transaction_id"}.Contains(st.Key),"field_status key");
            Need(st.Value is string&&allowed.Contains((string)st.Value),"field_status value");
            bool has=row.ContainsKey(st.Key)&&row[st.Key]!=null;
            Need(has==((string)st.Value=="known"),"field_status conflicts with value");
        }
    }
    static void DateParts(Dictionary<string,object> t,string date){
        var y=OptInt(t,"year",2000,2100);var m=OptInt(t,"month",1,12);var d=OptInt(t,"day",1,31);string precision=OptStr(t,"date_precision");
        if(date!=null){var dt=ParseDay(date);Need((!y.HasValue||dt.Year==y)&&(!m.HasValue||dt.Month==m)&&(!d.HasValue||dt.Day==d),"date components");Need(precision==null||precision=="day","date precision");}
        else {Need(!(y.HasValue&&m.HasValue&&d.HasValue),"full date must be explicit");
            string inferred=y.HasValue?(m.HasValue?"year_month":"year"):m.HasValue?(d.HasValue?"month_day":"month"):"unknown";
            Need(precision==null||precision==inferred,"partial date precision");if(m.HasValue&&d.HasValue)Need(d<=DateTime.DaysInMonth(y.HasValue?(int)y:2000,(int)m),"partial day");
        }
    }
    static RangeResult ParseV2(Dictionary<string,object> d){
        Keys(d,"schema_version provider source_id run_id started_at finished_at status rows","timezone currency request observed semantics ordering coverage daily_totals coverage_evidence stop_reason source_end_confirmed field_capabilities account_fingerprint quiet foreground_unchanged max_read");
        Need(Integer(d,"schema_version",2,2)==2,"v2 version");
        var r=new RangeResult{Version=2,Provider=Label(Str(d,"provider")),Source=Label(Str(d,"source_id")),Run=Label(Str(d,"run_id")),Started=Str(d,"started_at"),Finished=Str(d,"finished_at"),Timezone=OptStr(d,"timezone")??"unknown",Currency=OptStr(d,"currency",3),Status=Str(d,"status"),Reason=OptStr(d,"stop_reason",1024)??"",Semantics=OptStr(d,"semantics")??"unknown",Ordering=OptStr(d,"ordering")??"unknown",Mode="observed"};
        Need(StampValue(r.Finished)>=StampValue(r.Started),"timestamp order");
        Need(r.Currency==null||RegexCurrency(r.Currency),"currency");
        Need(r.Timezone=="unknown"||Regex.IsMatch(r.Timezone,@"^(?:UTC|[A-Za-z_]+(?:/[A-Za-z0-9_+-]+)+)$"),"timezone");
        Need(new[]{"snapshot","delta","unknown"}.Contains(r.Semantics)&&new[]{"stable","unstable","unordered","unknown"}.Contains(r.Ordering),"result semantics");
        Need(new[]{"complete","partial","waiting","failed"}.Contains(r.Status),"status");
        if(d.ContainsKey("source_end_confirmed"))r.EndConfirmed=Bool(d,"source_end_confirmed");
        if(d.ContainsKey("quiet"))Bool(d,"quiet");
        bool foreground=!d.ContainsKey("foreground_unchanged")||Bool(d,"foreground_unchanged");
        if(d.ContainsKey("request")){
            var req=Obj(d["request"],"request");Keys(req,"","mode from to count");
            r.Mode=OptStr(req,"mode")??"observed";r.From=OptDay(req,"from");r.To=OptDay(req,"to");r.Count=(int)(OptInt(req,"count",1,100000)??0);
            Need(new[]{"observed","date","count","all"}.Contains(r.Mode),"mode");Need(r.From==null||r.To==null||String.CompareOrdinal(r.From,r.To)<=0,"range");
        }
        var rawRows=Arr(d,"rows");Need(rawRows.Length<=100000,"row limit");r.Loaded=rawRows.Length;
        if(r.Currency==null){var currencies=rawRows.Select(x=>OptStr(Obj(x,"row"),"currency",3)).Where(x=>x!=null).Distinct().ToArray();if(currencies.Length==1)r.Currency=currencies[0];}
        if(d.ContainsKey("observed")){
            var o=Obj(d["observed"],"observed");Keys(o,"","oldest newest loaded_count returned_count read_controls");
            var l=OptInt(o,"loaded_count",0,1000000);if(l.HasValue){Need(l>=rawRows.Length,"loaded count");r.Loaded=(int)l;}
            var returned=OptInt(o,"returned_count",0,100000);Need(!returned.HasValue||returned==rawRows.Length,"returned count");
            OptDay(o,"oldest");OptDay(o,"newest");OptInt(o,"read_controls",0,1000000);
        }
        var ordinals=new HashSet<int>();var extIds=new Dictionary<string,string>();var conflictedDays=new HashSet<string>();bool undated=false;
        int lastOrdinal=0;foreach(var item in rawRows){
            var t=Obj(item,"row");Keys(t,"source_ordinal","provider_transaction_id date raw_date year month day date_precision date_evidence time merchant category amount_minor amount_text direction currency field_status");
            int ordinal=(int)Integer(t,"source_ordinal",1,1000000);Need(ordinals.Add(ordinal)&&ordinal>lastOrdinal,"ordered observation positions");lastOrdinal=ordinal;
            string date=OptDay(t,"date");DateParts(t,date);FieldStates(t);OptStr(t,"raw_date",256);OptStr(t,"date_evidence",1024);
            string time=OptStr(t,"time",8);Need(ValidTime(time),"time");string merchant=OptStr(t,"merchant",4096),category=OptStr(t,"category",1024),amountText=OptStr(t,"amount_text",256),direction=OptStr(t,"direction")??"unknown",currency=OptStr(t,"currency",3)??r.Currency,id=OptStr(t,"provider_transaction_id",256);
            var amount=OptInt(t,"amount_minor",-9000000000000L,9000000000000L);
            Need(currency==null||RegexCurrency(currency),"row currency");
            Need(new[]{"income","expense","transfer","unknown"}.Contains(direction),"direction");
            Need(!amount.HasValue||(direction!="income"||amount>=0)&&(direction!="expense"||amount<=0),"sign");
            bool duplicateId=id!=null&&extIds.ContainsKey(id);if(duplicateId&&extIds[id]!=null)conflictedDays.Add(extIds[id]);else if(id!=null)extIds[id]=date;
            var o=new Observation{Ordinal=ordinal,Day=date,Json=J(t)};r.Observations.Add(o);
            if(date==null){undated=true;continue;}
            if(duplicateId||!amount.HasValue||currency==null||currency!=r.Currency){conflictedDays.Add(date);continue;}
            if(r.From!=null&&String.CompareOrdinal(date,r.From)<0||r.To!=null&&String.CompareOrdinal(date,r.To)>0)continue;
            var row=new Row{Date=date,Time=time,Merchant=merchant,Category=category,AmountText=amountText,ExplicitDirection=direction,Currency=currency,ProviderId=id,OriginalOrdinal=ordinal,Amount=amount.Value/100m};
            o.Row=row;r.Rows.Add(row);
        }
        string maxDay=r.Observations.Where(x=>x.Day!=null).Select(x=>x.Day).OrderBy(x=>x,StringComparer.Ordinal).LastOrDefault();
        r.To=r.To??maxDay??Iso(ChinaToday());
        Dictionary<string,object> cov=d.ContainsKey("coverage")?Obj(d["coverage"],"coverage"):null;
        if(cov!=null){Keys(cov,"","verified_days partial_days unknown_days");if(cov.ContainsKey("verified_days"))r.Verified=DaySet(cov,"verified_days",r.From,r.To);if(cov.ContainsKey("partial_days"))r.Partial=DaySet(cov,"partial_days",r.From,r.To);if(cov.ContainsKey("unknown_days"))r.Unknown=DaySet(cov,"unknown_days",r.From,r.To);}
        Need(!r.Verified.Overlaps(r.Partial)&&!r.Verified.Overlaps(r.Unknown)&&!r.Partial.Overlaps(r.Unknown),"disjoint coverage");
        var totals=new Dictionary<string,decimal[]>();
        if(d.ContainsKey("daily_totals"))foreach(var raw in Arr(d,"daily_totals")){
            var t=Obj(raw,"daily total");Keys(t,"date currency income_minor expense_minor evidence");
            string day=Date(t,"date");Need(!totals.ContainsKey(day)&&Str(t,"currency",3,true)==r.Currency&&!String.IsNullOrWhiteSpace(Str(t,"evidence",256)),"total evidence");
            totals.Add(day,new[]{Integer(t,"expense_minor",0,9000000000000000L)/100m,Integer(t,"income_minor",0,9000000000000000L)/100m});
        }
        var groups=r.Rows.GroupBy(x=>x.Date).ToDictionary(g=>g.Key,g=>g.ToList());
        var counts=new Dictionary<string,int>();if(d.ContainsKey("coverage_evidence"))foreach(var raw in Arr(d,"coverage_evidence")){
            var e=Obj(raw,"coverage evidence");Keys(e,"date kind record_count evidence");string day=Date(e,"date"),kind=Str(e,"kind");
            Need(new[]{"complete_export","official_count"}.Contains(kind)&&!counts.ContainsKey(day)&&!String.IsNullOrWhiteSpace(Str(e,"evidence",512)),"coverage evidence kind");
            counts.Add(day,(int)Integer(e,"record_count",0,100000));
        }
        // A declaration is not proof: verify consistency with independent source evidence.
        foreach(var day in r.Verified.ToArray()){
            List<Row> rows;if(!groups.TryGetValue(day,out rows))rows=new List<Row>();
            decimal[] t;int n;bool ok=false;
            if(totals.TryGetValue(day,out t))ok=Reconciles(rows,t)&&(!counts.ContainsKey(day)||counts[day]==rows.Count);
            else if(counts.TryGetValue(day,out n)&&n==rows.Count&&rows.All(x=>Direction(x)!="unknown"&&Direction(x)!="transfer")){
                t=new[]{rows.Where(x=>Direction(x)=="expense").Sum(x=>Math.Abs(x.Amount)),rows.Where(x=>Direction(x)=="income").Sum(x=>Math.Abs(x.Amount))};ok=true;
            }
            if(ok&&foreground&&!undated&&!conflictedDays.Contains(day)&&r.Semantics=="snapshot")r.Totals.Add(day,t);
            else {r.Verified.Remove(day);r.Partial.Add(day);}
        }
        foreach(var day in groups.Keys.Concat(conflictedDays).Distinct())if((r.From==null||String.CompareOrdinal(day,r.From)>=0)&&String.CompareOrdinal(day,r.To)<=0&&!r.Verified.Contains(day)){r.Unknown.Remove(day);r.Partial.Add(day);}
        if(r.From!=null){var a=ParseDay(r.From);var b=ParseDay(r.To);Need(a<=b&&(b-a).Days<40000,"date budget");for(var dt=a;dt<=b;dt=dt.AddDays(1)){string day=Iso(dt);if(!r.Verified.Contains(day)&&!r.Partial.Contains(day))r.Unknown.Add(day);}}
        if(r.From==null&&r.Semantics=="snapshot"&&r.EndConfirmed){
            string earliest=r.Verified.Concat(r.Partial).Concat(r.Unknown).Concat(groups.Keys).OrderBy(x=>x,StringComparer.Ordinal).FirstOrDefault();
            if(earliest!=null){var start=ParseDay(earliest);var finish=ParseDay(r.To);Need((finish-start).Days<40000,"observed range budget");for(var dt=start;dt<=finish;dt=dt.AddDays(1)){string day=Iso(dt);if(!r.Verified.Contains(day)&&!r.Partial.Contains(day))r.Unknown.Add(day);}}
        }
        r.Complete=r.Status=="complete"&&r.Semantics=="snapshot"&&foreground&&!undated&&conflictedDays.Count==0&&r.Verified.Count>0&&r.Partial.Count==0&&r.Unknown.Count==0&&(r.From!=null||r.EndConfirmed);
        if(!r.Complete&&r.Status=="complete")r.Status="partial";
        if(r.Observations.Count>0&&(r.Status=="waiting"||r.Status=="failed"))r.Status="partial";
        OptInt(d,"max_read",1,1000000);var fingerprint=OptStr(d,"account_fingerprint",256);if(fingerprint!=null)Need(Regex.IsMatch(fingerprint,@"^[A-Za-z0-9._:-]{1,256}$"),"account identity");r.Hash=Hash(J(d));r.Metadata=J(d.Where(x=>x.Key!="rows").ToDictionary(x=>x.Key,x=>x.Value));return r;
    }
}
}
