using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
namespace XLedger.Output {
internal static class Basic {
    static string Csv(string s,bool text){s=s??"";if(text&&s.Length>0&&"=+-@\t\r\n".IndexOf(s.TrimStart(' ','\t').FirstOrDefault())>=0)s="'"+s;return "\""+s.Replace("\"","\"\"")+"\"";}
    static string Clean(string s){return (s??"").Replace("\r","\\r").Replace("\n","\\n").Replace("\t","\\t");}
    static int Main(string[] a){
        Console.OutputEncoding=OutputData.Utf8;
        try{
            if(a.Length==0||a[0]=="--help"||a[0]=="help"){Console.WriteLine("xledger-gen-basic --input dataset.json --format txt|csv|json --out FILE [--summary-only]");return 0;}
            string input=null,format=null,path=null;bool summary=false;
            for(int i=0;i<a.Length;i++){string k=a[i];if(k=="--summary-only"){if(summary)throw new ArgumentException("Duplicate option");summary=true;continue;}if(i+1>=a.Length)throw new ArgumentException("Missing value");string v=a[++i];if(k=="--input"&&input==null)input=v;else if(k=="--format"&&format==null)format=v;else if(k=="--out"&&path==null)path=v;else throw new ArgumentException("Invalid or duplicate option");}
            if(input==null||path==null||!new[]{"txt","csv","json"}.Contains(format)||summary&&format!="txt")throw new ArgumentException("Input/output/format required; summary-only is TXT only");
            var ds=OutputData.Load(input);
            if(format=="json")OutputData.WriteText(path,OutputData.Json(ds));
            else if(format=="txt")OutputData.WriteAtomic(path,s=>{using(var w=new StreamWriter(s,OutputData.Utf8,4096,true)){w.Write(OutputData.Summary(ds));if(!summary){w.WriteLine("Source | Date | Time | Category | Merchant | Amount (minor units) | Direction | Currency | Field status");foreach(var r in ds.rows)w.WriteLine(String.Join(" | ",new[]{Clean(r.source),Clean(r.date),Clean(r.time),Clean(r.category),Clean(r.merchant),r.amount_minor.ToString(CultureInfo.InvariantCulture),Clean(r.direction),Clean(r.currency),Clean(OutputData.FieldNotes(r))}));}}});
            else {
                string meta=path+".coverage.json";if(File.Exists(meta)||Directory.Exists(meta))throw new IOException("Coverage sidecar already exists");
                OutputData.WriteAtomic(path,s=>{using(var w=new StreamWriter(s,new UTF8Encoding(true,true),4096,true)){w.WriteLine("source,date,time,category,merchant,amount_minor,amount_text,direction,currency,provider_transaction_id,field_status");foreach(var r in ds.rows)w.WriteLine(String.Join(",",new[]{Csv(r.source,true),Csv(r.date,true),Csv(r.time,true),Csv(r.category,true),Csv(r.merchant,true),r.amount_minor.ToString(CultureInfo.InvariantCulture),Csv(r.amount_text,true),Csv(r.direction,true),Csv(r.currency,true),Csv(r.provider_transaction_id,true),Csv(OutputData.FieldNotes(r),true)}));}});
                try{OutputData.WriteText(meta,OutputData.Json(new{ds.dataset_id,ds.generated_at,ds.range,ds.filters,ds.sources,ds.historical_complete,ds.complete,ds.warnings,row_count=ds.rows.Length,sha256=OutputData.HashFile(path)}));}catch{File.Delete(Path.GetFullPath(path));throw;}
            }
            return OutputData.Manifest(ds,"basic",path);
        }catch(Exception e){Console.Error.WriteLine(OutputData.Json(new{status="failed",error=e is ArgumentException||e is InvalidDataException||e is IOException?e.Message:e.GetType().Name}));return 2;}
    }
}
}
