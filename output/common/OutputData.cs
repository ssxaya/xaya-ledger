using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
namespace XLedger.Output {
// Fields are populated by JavaScriptSerializer.
#pragma warning disable 0649
internal sealed class Range {public string from,to;}
internal sealed class Filters {public string category,source_mode;}
internal sealed class SourceInfo {
    public string source,provider,source_id,currency,timezone,as_of;
    public string[] verified_days,partial_days,unknown_days,conflict_days,snapshot_ids; public string latest_sync_status,latest_sync_at; public long pending_count; public bool freshness_complete;
}
internal sealed class Tx {
    public string source,date,time,category,merchant,amount_text,direction,currency,provider_transaction_id;
    public long amount_minor;public Dictionary<string,string> field_status;
}
internal sealed class Aggregate {
    public string dimension,source,currency,category,date;
    public long income_minor,expense_minor,transfer_minor,unknown_minor,count,net_minor;
}
internal sealed class Dataset {
    public int schema_version;
    public string dataset_id,generated_at; public Range range; public Filters filters; public SourceInfo[] sources; public Tx[] rows;
    public Aggregate[] aggregates; public bool complete,historical_complete; public string[] warnings;
}
#pragma warning restore 0649
internal static class OutputData {
    internal static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    internal const int Limit=32*1024*1024;
    static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=Limit,RecursionLimit=32};}
    internal static string Json(object o){var d=o as Dataset;if(d!=null&&d.schema_version==1)return Serializer().Serialize(new{d.schema_version,d.dataset_id,d.generated_at,d.range,d.filters,sources=d.sources.Select(s=>new{s.source,s.provider,s.source_id,s.currency,s.timezone,s.as_of,s.verified_days,s.partial_days,s.unknown_days,s.conflict_days,s.snapshot_ids}).ToArray(),rows=d.rows.Select(x=>new{x.source,x.date,x.time,x.category,x.merchant,x.amount_text,x.direction,x.currency,x.provider_transaction_id,x.amount_minor}).ToArray(),d.aggregates,d.complete,d.warnings});return Serializer().Serialize(o);}
    internal static string HashFile(string path){using(var f=File.OpenRead(path))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").ToLowerInvariant();}
    internal static string HashText(string s){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(s))).Replace("-","").ToLowerInvariant();}
    internal static void Need(bool yes,string field){if(!yes)throw new InvalidDataException("Invalid Dataset: "+field);}
    internal static DateTime Day(string s){DateTime d;Need(DateTime.TryParseExact(s,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out d)&&d.Year>=2000&&d.Year<=2100,"date");return d;}
    internal static string Iso(DateTime d){return d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}
    internal static Aggregate[] Compute(Dataset ds){
        var r=new List<Aggregate>();
        Action<string,string,string,string,string,IEnumerable<Tx>> add=(dim,src,cur,cat,day,rows)=>{
            var a=new Aggregate{dimension=dim,source=src,currency=cur,category=cat,date=day};
            checked {foreach(var row in rows){a.count++;switch(row.direction){case "income":a.income_minor+=row.amount_minor;break;case "expense":a.expense_minor-=row.amount_minor;break;case "transfer":a.transfer_minor+=row.amount_minor;break;default:a.unknown_minor+=row.amount_minor;break;}}a.net_minor=a.income_minor-a.expense_minor;}r.Add(a);
        };
        var grouped=ds.rows.GroupBy(x=>x.source).ToDictionary(g=>g.Key,g=>g.ToArray());
        foreach(var s in ds.sources.OrderBy(x=>x.source,StringComparer.Ordinal)){
            Tx[] rows;if(!grouped.TryGetValue(s.source,out rows))rows=new Tx[0];
            add("total",s.source,s.currency,null,null,rows);
            foreach(var g in rows.GroupBy(x=>x.category).OrderBy(x=>x.Key,StringComparer.Ordinal))add("category",s.source,s.currency,g.Key,null,g);
            var daily=rows.GroupBy(x=>x.date).ToDictionary(g=>g.Key,g=>g.ToArray());
            foreach(var day in s.verified_days.OrderBy(x=>x,StringComparer.Ordinal)){Tx[] dr;if(!daily.TryGetValue(day,out dr))dr=new Tx[0];add("day",s.source,s.currency,null,day,dr);}
        }
        return r.ToArray();
    }
    // Canonical field order is explicit; reflection enumeration order can vary between executables.
    internal static string DatasetId(Dataset d){
        var sources=d.sources.Select(s=>new object[]{s.source,s.provider,s.source_id,s.currency,s.timezone,s.as_of,s.verified_days,s.partial_days,s.unknown_days,s.conflict_days,s.snapshot_ids}).ToArray();
        var rows=d.rows.Select(x=>new object[]{x.source,x.date,x.time,x.category,x.merchant,x.amount_text,x.direction,x.currency,x.provider_transaction_id,x.amount_minor}).ToArray();
        if(d.schema_version==2)return HashText(Json(new object[]{d.schema_version,d.range.from,d.range.to,d.filters.category,d.filters.source_mode,sources,rows,d.rows.Select(x=>x.field_status==null?null:x.field_status.OrderBy(k=>k.Key,StringComparer.Ordinal).Select(k=>new[]{k.Key,k.Value}).ToArray()).ToArray(),d.historical_complete,d.sources.Select(s=>new object[]{s.latest_sync_status,s.latest_sync_at,s.pending_count,s.freshness_complete}).ToArray(),d.complete,d.warnings}));
        return HashText(Json(new object[]{d.schema_version,d.range.from,d.range.to,d.filters.category,d.filters.source_mode,sources,rows,d.complete,d.warnings}));
    }

    internal static string ContentId(Dataset d){
        var s=d.sources.Select(x=>new object[]{x.source,x.currency,x.timezone,x.verified_days,x.partial_days,x.unknown_days,x.conflict_days,x.snapshot_ids}).ToArray();
        var r=d.rows.Select(x=>new object[]{x.source,x.date,x.time,x.category,x.merchant,x.amount_text,x.direction,x.currency,x.provider_transaction_id,x.amount_minor}).ToArray();
        return HashText(Json(new object[]{d.range.from,d.range.to,d.filters.category,d.filters.source_mode,s,r,d.rows.Select(x=>x.field_status==null?null:x.field_status.OrderBy(k=>k.Key,StringComparer.Ordinal).Select(k=>new[]{k.Key,k.Value}).ToArray()).ToArray(),d.complete}));
    }
    static HashSet<string> Days(string[] a,Range range){Need(a!=null,"coverage");var set=new HashSet<string>();foreach(var d in a){Need(Day(d)>=Day(range.from)&&Day(d)<=Day(range.to)&&set.Add(d),"covered day");}return set;}
    internal static void Validate(Dataset d){
        Need(d!=null&&(d.schema_version==1||d.schema_version==2)&&d.range!=null&&d.filters!=null&&d.sources!=null&&d.sources.Length>0&&d.sources.Length<=1000&&d.rows!=null&&d.rows.Length<=100000&&d.aggregates!=null&&d.warnings!=null,"root");
        Need(new[]{"single","all"}.Contains(d.filters.source_mode)&&(d.filters.source_mode!="single"||d.sources.Length==1),"source mode");var from=Day(d.range.from);var to=Day(d.range.to);Need(from<=to&&(to-from).Days<40000,"range");
        DateTimeOffset generated;Need(d.generated_at!=null&&Regex.IsMatch(d.generated_at,@"^\d{4}-\d{2}-\d{2}T.*(?:Z|[+-]\d{2}:\d{2})$")&&DateTimeOffset.TryParse(d.generated_at,CultureInfo.InvariantCulture,DateTimeStyles.None,out generated),"generated_at");
        var bySource=new Dictionary<string,SourceInfo>();var verified=new Dictionary<string,HashSet<string>>();
        bool complete=true;
        foreach(var s in d.sources){
            Need(s!=null&&s.source!=null&&s.provider!=null&&s.source_id!=null&&s.source==s.provider+":"+s.source_id&&!bySource.ContainsKey(s.source),"source");
            Need(s.currency==null||Regex.IsMatch(s.currency,@"^[A-Z]{3}$"),"currency");
            Need(!String.IsNullOrWhiteSpace(s.timezone)&&s.snapshot_ids!=null,"source metadata");
            var v=Days(s.verified_days,d.range);var p=Days(s.partial_days,d.range);var u=Days(s.unknown_days,d.range);var c=Days(s.conflict_days,d.range);
            Need(!v.Overlaps(p)&&!v.Overlaps(u)&&!p.Overlaps(u)&&v.Count+p.Count+u.Count==(to-from).Days+1,"coverage partition");
            Need(s.snapshot_ids.Length==v.Count&&s.snapshot_ids.All(x=>!String.IsNullOrWhiteSpace(x))&&s.snapshot_ids.Distinct().Count()==v.Count,"snapshot list");
            complete&=p.Count==0&&u.Count==0&&c.Count==0;verified.Add(s.source,v);bySource.Add(s.source,s);
        }
        var ids=new HashSet<string>();
        foreach(var x in d.rows){Need(x!=null&&x.source!=null&&bySource.ContainsKey(x.source),"row source");
            Need(d.filters.category==null||x.category==d.filters.category,"category filter");Need(x.date!=null&&verified[x.source].Contains(x.date)&&x.currency==bySource[x.source].currency,"row coverage or currency");
            Need(x.time==null||Regex.IsMatch(x.time,@"^(?:[01]\d|2[0-3]):[0-5]\d(?::[0-5]\d)?$"),"time");
            Need((d.schema_version==2||!String.IsNullOrEmpty(x.merchant)&&!String.IsNullOrEmpty(x.amount_text))&&x.amount_minor>=-9000000000000L&&x.amount_minor<=9000000000000L,"row fields");
            Need(new[]{"income","expense","transfer","unknown"}.Contains(x.direction),"direction");
            Need((x.direction!="income"||x.amount_minor>=0)&&(x.direction!="expense"||x.amount_minor<=0),"sign");
            if(x.provider_transaction_id!=null)Need(ids.Add(x.source+"\0"+x.provider_transaction_id),"transaction ID");if(d.schema_version==2)Need(x.field_status!=null&&x.field_status.All(k=>new[]{"known","unsupported","unknown","not_applicable","disabled"}.Contains(k.Value)),"field statuses");
        }
        if(d.schema_version==2){Need(d.historical_complete==complete,"historical coverage");foreach(var s in d.sources)Need(s.pending_count>=0&&new[]{"complete","partial","waiting","failed","running","unknown"}.Contains(s.latest_sync_status)&&(!s.freshness_complete||s.latest_sync_status=="complete"&&s.pending_count==0),"freshness");complete&=d.sources.All(s=>s.freshness_complete);}Need(d.complete==complete,"complete flag");foreach(var ag in d.aggregates)Need(new[]{ag.income_minor,ag.expense_minor,ag.transfer_minor,ag.unknown_minor,ag.net_minor}.All(n=>n>=-9007199254740991L&&n<=9007199254740991L),"aggregate exceeds exact cross-language integer range; split report");var computed=Compute(d);Need(d.aggregates.Length==computed.Length&&d.aggregates.Zip(computed,(a,b)=>a!=null&&a.dimension==b.dimension&&a.source==b.source&&a.currency==b.currency&&a.category==b.category&&a.date==b.date&&a.income_minor==b.income_minor&&a.expense_minor==b.expense_minor&&a.transfer_minor==b.transfer_minor&&a.unknown_minor==b.unknown_minor&&a.count==b.count&&a.net_minor==b.net_minor).All(x=>x),"aggregates mismatch");Need(d.dataset_id==DatasetId(d),"dataset identity");
    }
    static Dictionary<string,object> Shape(object value,string fields){
        var d=value as Dictionary<string,object>;var names=fields.Split(' ');Need(d!=null&&d.Count==names.Length&&names.All(d.ContainsKey),"fields");return d;
    }
    static object[] ListValue(Dictionary<string,object> d,string name){var a=d[name] as object[];Need(a!=null,name);return a;}
    static void Strings(Dictionary<string,object> d,string names,bool nullable=false){foreach(var name in names.Split(' '))Need(d[name] is string||nullable&&d[name]==null,name);}
    static void Integers(Dictionary<string,object> d,string names){foreach(var name in names.Split(' '))Need(d[name] is int||d[name] is long,name);}
    static void StringArrays(Dictionary<string,object> d,string names){foreach(var k in names.Split(' '))Need(ListValue(d,k).All(x=>x is string),k);}
    static void CheckShape(Dictionary<string,object> root){
        bool v2=Convert.ToInt32(root["schema_version"])==2;Shape(root,"schema_version dataset_id generated_at range filters sources rows aggregates complete warnings"+(v2?" historical_complete":""));if(v2)Need(root["historical_complete"] is bool,"historical_complete");
        Integers(root,"schema_version");Strings(root,"dataset_id generated_at");Need(root["complete"] is bool,"complete");StringArrays(root,"warnings");
        Strings(Shape(root["range"],"from to"),"from to");var f=Shape(root["filters"],"category source_mode");Strings(f,"category",true);Strings(f,"source_mode");
        foreach(var raw in ListValue(root,"sources")){
            var s=Shape(raw,"source provider source_id currency timezone as_of verified_days partial_days unknown_days conflict_days snapshot_ids"+(v2?" latest_sync_status latest_sync_at pending_count freshness_complete":""));Strings(s,"source provider source_id timezone");Strings(s,"currency as_of",true);StringArrays(s,"verified_days partial_days unknown_days conflict_days snapshot_ids");if(v2){Strings(s,"latest_sync_status");Strings(s,"latest_sync_at",true);Integers(s,"pending_count");Need(s["freshness_complete"] is bool,"freshness flag");}
        }
        foreach(var raw in ListValue(root,"rows")){
            var s=Shape(raw,"source date time category merchant amount_text direction currency provider_transaction_id amount_minor"+(v2?" field_status":""));if(v2){var states=s["field_status"] as Dictionary<string,object>;Need(states!=null&&states.Values.All(x=>x is string),"field statuses");}Strings(s,"source date direction");Strings(s,"merchant amount_text",v2);Strings(s,"time category currency provider_transaction_id",true);Integers(s,"amount_minor");
        }
        foreach(var raw in ListValue(root,"aggregates")){
            var s=Shape(raw,"dimension source currency category date income_minor expense_minor transfer_minor unknown_minor count net_minor");Strings(s,"dimension source");Strings(s,"currency category date",true);Integers(s,"income_minor expense_minor transfer_minor unknown_minor count net_minor");
        }
    }

    internal static void RejectDuplicateKeys(string raw){
        var stack=new Stack<HashSet<string>>();
        for(int i=0;i<raw.Length;i++){
            char c=raw[i];if(c=='{'||c=='['){Need(stack.Count<64,"JSON nesting");stack.Push(c=='{'?new HashSet<string>():null);}
            else if(c=='}'||c==']'){Need(stack.Count>0&&(stack.Peek()!=null)==(c=='}'),"JSON structure");stack.Pop();}
            else if(c=='"'){
                int start=i++;while(i<raw.Length&&raw[i]!='"'){if(raw[i]=='\\')i++;i++;}
                Need(i<raw.Length,"unterminated string");int j=i+1;while(j<raw.Length&&Char.IsWhiteSpace(raw[j]))j++;
                if(j<raw.Length&&raw[j]==':'&&stack.Count>0&&stack.Peek()!=null){
                    string name=Serializer().Deserialize<string>(raw.Substring(start,i-start+1));Need(stack.Peek().Add(name),"duplicate property: "+name);
                }
            }
        }
        Need(stack.Count==0,"JSON structure");
    }
    internal static Dataset Load(string path){
        var fi=new FileInfo(path);Need(fi.Exists&&fi.Length<=Limit,"file size");
        string raw=File.ReadAllText(path,Utf8);RejectDuplicateKeys(raw);var ser=Serializer();var root=ser.DeserializeObject(raw) as Dictionary<string,object>;
        Need(root!=null&&root.ContainsKey("schema_version")&&root["schema_version"] is int&&new[]{1,2}.Contains((int)root["schema_version"])&&root.ContainsKey("rows"),"schema");
        var arr=root["rows"] as object[];Need(arr!=null&&arr.Length<=100000,"rows");
        foreach(var item in arr){var row=item as Dictionary<string,object>;Need(row!=null&&row.ContainsKey("amount_minor")&&(row["amount_minor"] is int||row["amount_minor"] is long),"integer amount");}
        CheckShape(root);var ds=ser.Deserialize<Dataset>(raw);Validate(ds);return ds;
    }
    internal static void WriteAtomic(string path,Action<Stream> writer){
        path=Path.GetFullPath(path);var parent=Path.GetDirectoryName(path);Directory.CreateDirectory(parent);
        if(File.Exists(path)||Directory.Exists(path))throw new IOException("Output already exists");
        var temp=Path.Combine(parent,".xledger-"+Guid.NewGuid().ToString("N")+".tmp");
        try{using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){writer(f);f.Flush(true);}File.Move(temp,path);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static void WriteText(string path,string content,bool bom=false){WriteAtomic(path,s=>{var enc=new UTF8Encoding(bom,true);var pre=enc.GetPreamble();s.Write(pre,0,pre.Length);var data=enc.GetBytes(content);s.Write(data,0,data.Length);});}
    internal static string FieldNotes(Tx r){return r.field_status==null?"":String.Join("; ",r.field_status.Where(x=>x.Value!="known").OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>x.Key+":"+x.Value));}
    internal static string Unit(string currency){return currency??"unknown currency";}
    internal static string Major(long minor,string currency){return currency=="CNY"||currency=="USD"?(minor/100m).ToString("N2",CultureInfo.InvariantCulture)+" "+currency:null;}
    internal static string Money(long minor,string currency){string raw=minor.ToString(CultureInfo.InvariantCulture)+" "+Unit(currency)+" minor units";var major=Major(minor,currency);return major==null?raw:major+" ("+raw+")";}
    internal static string Summary(Dataset ds){
        var b=new StringBuilder();b.AppendLine("Xaya's Ledger | "+ds.range.from+" – "+ds.range.to);b.AppendLine("Dataset: "+ds.dataset_id);b.AppendLine("Coverage: "+(ds.complete?"verified":"partial"));
        foreach(var s in ds.sources){var a=ds.aggregates.Single(x=>x.dimension=="total"&&x.source==s.source);
            b.AppendLine(s.source+" | "+Unit(s.currency)+" | rows: "+a.count);
            if(s.verified_days.Length==0)b.AppendLine("Amounts: unknown (no verified dates)");else {b.AppendLine("Income: "+Money(a.income_minor,s.currency)+" | Expense: "+Money(a.expense_minor,s.currency)+" | Net: "+Money(a.net_minor,s.currency));
            b.AppendLine("Transfer (signed): "+Money(a.transfer_minor,s.currency)+" | Unknown (signed): "+Money(a.unknown_minor,s.currency));}
            if(ds.schema_version==2)b.AppendLine("Latest sync: "+s.latest_sync_status+" | pending observations: "+s.pending_count+" | fresh: "+s.freshness_complete);
            b.AppendLine("Verified: "+s.verified_days.Length+" | Partial: "+s.partial_days.Length+" | Unknown: "+s.unknown_days.Length+" | Conflicts: "+s.conflict_days.Length+" | As of: "+(s.as_of??"unknown"));
        }
        foreach(var warning in ds.warnings)b.AppendLine("Note: "+warning);return b.ToString();
    }
    internal static int Manifest(Dataset ds,string generator,string path){Console.WriteLine(Json(new{dataset_id=ds.dataset_id,generator,version="0.6.0",status=ds.complete?"complete":"partial",row_count=ds.rows.Length,file=Path.GetFullPath(path),sha256=HashFile(path),warnings=ds.warnings}));return ds.complete?0:3;}
}
}
