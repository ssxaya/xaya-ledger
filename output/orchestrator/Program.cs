using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
namespace XLedger.Output {
internal static class Orchestrator {
    static string Quote(string s){
        if(s==null)throw new ArgumentNullException();
        var b=new StringBuilder("\"");int slashes=0;
        foreach(char c in s){if(c=='\\'){slashes++;continue;}if(c=='"'){b.Append('\\',slashes*2+1);b.Append(c);}else{b.Append('\\',slashes);b.Append(c);}slashes=0;}
        b.Append('\\',slashes*2);b.Append('"');return b.ToString();
    }
    sealed class Result {public int code; public string output;}
    static string Bounded(StreamReader r,int limit){var b=new StringBuilder();var buf=new char[4096];int n;while((n=r.Read(buf,0,buf.Length))>0){if(b.Length+n>limit)throw new IOException("Child output exceeds limit");b.Append(buf,0,n);}return b.ToString();}
    static Result Run(string executable,IEnumerable<string> args){
        var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,executable);if(!File.Exists(path))throw new IOException("Component missing: "+executable);
        var psi=new ProcessStartInfo(path,String.Join(" ",args.Select(Quote))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=OutputData.Utf8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory};
        using(var proc=Process.Start(psi)){var output=Task.Factory.StartNew(()=>Bounded(proc.StandardOutput,1024*1024));var err=Task.Factory.StartNew(()=>Bounded(proc.StandardError,256*1024));var timer=Stopwatch.StartNew();
            while(!proc.WaitForExit(100)){if(output.IsFaulted||err.IsFaulted||timer.Elapsed.TotalMinutes>5){proc.Kill();proc.WaitForExit();throw new IOException("Component timeout/output failure: "+executable);}}
            if(!Task.WaitAll(new Task[]{output,err},10000))throw new IOException("Child streams did not close");return new Result{code=proc.ExitCode,output=output.Result};
        }
    }
    sealed class Format {public string exe,extension,option;public Format(string e,string x,string f){exe=e;extension=x;option=f;}}
    static readonly Dictionary<string,Format> Formats=new Dictionary<string,Format>{
        {"txt",new Format("xledger-gen-basic.exe","txt","txt")},{"csv",new Format("xledger-gen-basic.exe","csv","csv")},{"json",new Format("xledger-gen-basic.exe","json","json")},
        {"xlsx",new Format("xledger-gen-document.exe","xlsx","xlsx")},{"md",new Format("xledger-gen-document.exe","md","md")},{"report",new Format("xledger-gen-report.exe","html","html")}
    };
    static void Register(string path){
        var fi=new FileInfo(path);if(!fi.Exists||fi.Length>65536)throw new ArgumentException("Plugin registry missing or too large");
        var plugins=new JavaScriptSerializer().DeserializeObject(File.ReadAllText(fi.FullName,OutputData.Utf8)) as object[];
        if(plugins==null||plugins.Length>32)throw new ArgumentException("Expected plugin array (max 32)");
        foreach(var item in plugins){
            var d=item as Dictionary<string,object>;
            if(d==null||d.Count!=3||!d.ContainsKey("format")||!d.ContainsKey("executable")||!d.ContainsKey("extension"))throw new ArgumentException("Plugin registry fields: format, executable, extension");
            string name=d["format"] as string,exe=d["executable"] as string,ext=d["extension"] as string;
            if(name==null||exe==null||ext==null||!Regex.IsMatch(name,@"^[a-z][a-z0-9-]{0,31}$")||!Regex.IsMatch(exe,@"^xledger-gen-[a-z][a-z0-9-]{0,31}\.exe$")||!Regex.IsMatch(ext,@"^[a-z0-9]{1,10}$")||Formats.ContainsKey(name)||Formats.Values.Any(x=>x.extension==ext))throw new ArgumentException("Invalid or conflicting plugin registration");
            Formats.Add(name,new Format(exe,ext,name));
        }
    }
    static int Main(string[] argv){
        Console.OutputEncoding=OutputData.Utf8;
        try{
            if(argv.Length==0||argv[0]=="help"||argv[0]=="--help"){Console.WriteLine("xledger-output generate [--input dataset.json | --db PATH --provider NAME --source ID | --all-sources] [--month YYYY-MM | --from DATE --to DATE] --formats txt,csv,json,xlsx,md,report --out-dir DIR [--lang en|zh] [--plugins registry.json]");return 0;}
            if(argv[0]!="generate")throw new ArgumentException("Unknown command");
            var map=new Dictionary<string,string>();var valid=new HashSet<string>{"--input","--db","--provider","--source","--all-sources","--month","--from","--to","--category","--formats","--out-dir","--plugins","--lang"};
            for(int i=1;i<argv.Length;i++){string k=argv[i];if(!valid.Contains(k)||map.ContainsKey(k))throw new ArgumentException("Invalid or duplicate option: "+k);if(k=="--all-sources")map.Add(k,"true");else{if(i+1>=argv.Length)throw new ArgumentException("Missing option value");map.Add(k,argv[++i]);}}
            if(!map.ContainsKey("--formats")||!map.ContainsKey("--out-dir"))throw new ArgumentException("Specify formats and output directory");
            if(map.ContainsKey("--plugins"))Register(map["--plugins"]);
            var formats=map["--formats"].Split(',');if(formats.Length==0||formats.Distinct().Count()!=formats.Length||formats.Any(x=>!Formats.ContainsKey(x)))throw new ArgumentException("Unknown or duplicate format");
            string lang="en";if(map.ContainsKey("--lang")){lang=map["--lang"].ToLowerInvariant();if((lang!="en"&&lang!="zh")||!formats.Contains("report"))throw new ArgumentException("--lang en|zh applies to report generation");}
            string[] queryOptions={"--db","--provider","--source","--all-sources","--month","--from","--to","--category"};
            if(map.ContainsKey("--input")&&queryOptions.Any(map.ContainsKey))throw new ArgumentException("Use either input dataset or ledger query");
            string baseDir=Path.GetFullPath(map["--out-dir"]);Directory.CreateDirectory(baseDir);
            string batch=Path.Combine(baseDir,"batch-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));Directory.CreateDirectory(batch);
            string input=Path.Combine(batch,"dataset.json");Dataset ds;
            if(map.ContainsKey("--input")){ds=OutputData.Load(map["--input"]);OutputData.WriteText(input,OutputData.Json(ds));}
            else{
                var args=new List<string>{"dataset","--out",input};foreach(var k in queryOptions)if(map.ContainsKey(k)){args.Add(k);if(k!="--all-sources")args.Add(k=="--db"?Path.GetFullPath(map[k]):map[k]);}
                var r=Run("xledger.exe",args);if(r.code!=0&&r.code!=3)throw new InvalidOperationException("Ledger query failed (exit "+r.code+")");
                ds=OutputData.Load(input);if(r.code!=(ds.complete?0:3))throw new InvalidDataException("Ledger coverage exit code mismatch");
            }
            var results=new List<object>();int failed=0;var frozen=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);frozen.Add(input,OutputData.HashFile(input));
            foreach(var name in formats){
                var f=Formats[name];var path=Path.Combine(batch,name=="report"&&lang=="zh"?"ledger.zh.html":"ledger."+f.extension);
                try{
                    var argv2=new List<string>{"--input",input,"--format",f.option,"--out",path};if(name=="report")argv2.AddRange(new[]{"--lang",lang});var r=Run(f.exe,argv2);
                    if(r.code!=0&&r.code!=3)throw new InvalidOperationException("Generator failed (exit "+r.code+")");
                    OutputData.RejectDuplicateKeys(r.output);var m=new JavaScriptSerializer().DeserializeObject(r.output) as Dictionary<string,object>;
                    if(m==null||!m.ContainsKey("dataset_id")||Convert.ToString(m["dataset_id"])!=ds.dataset_id||!m.ContainsKey("sha256")||!File.Exists(path)||Convert.ToString(m["sha256"])!=OutputData.HashFile(path)||!m.ContainsKey("row_count")||Convert.ToInt64(m["row_count"])!=ds.rows.Length||r.code!=(ds.complete?0:3))throw new InvalidDataException("Invalid generator manifest");
                    string expectedGenerator=Path.GetFileNameWithoutExtension(f.exe).Substring("xledger-gen-".Length);
                    if(m.Count!=8||!m.ContainsKey("generator")||Convert.ToString(m["generator"])!=expectedGenerator||!m.ContainsKey("version")||!Regex.IsMatch(Convert.ToString(m["version"]),@"^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$")||!m.ContainsKey("status")||Convert.ToString(m["status"])!=(ds.complete?"complete":"partial")||!m.ContainsKey("file")||!String.Equals(Path.GetFullPath(Convert.ToString(m["file"])),path,StringComparison.OrdinalIgnoreCase)||!m.ContainsKey("warnings")||OutputData.Json(m["warnings"])!=OutputData.Json(ds.warnings))throw new InvalidDataException("Invalid generator identity, version, status or output path");
                    frozen.Add(path,OutputData.HashFile(path));
                    if(name=="csv"){
                        string side=path+".coverage.json";if(!File.Exists(side))throw new InvalidDataException("CSV coverage sidecar missing");
                        string content=File.ReadAllText(side,OutputData.Utf8);OutputData.RejectDuplicateKeys(content);
                        var metadata=new JavaScriptSerializer().DeserializeObject(content) as Dictionary<string,object>;
                        if(metadata==null||!metadata.ContainsKey("dataset_id")||Convert.ToString(metadata["dataset_id"])!=ds.dataset_id||!metadata.ContainsKey("sha256")||Convert.ToString(metadata["sha256"])!=frozen[path]||!metadata.ContainsKey("complete")||!Object.Equals(metadata["complete"],ds.complete)||!metadata.ContainsKey("filters")||OutputData.Json(metadata["filters"])!=OutputData.Json(ds.filters)||!metadata.ContainsKey("range")||OutputData.Json(metadata["range"])!=OutputData.Json(ds.range)||!metadata.ContainsKey("row_count")||Convert.ToInt64(metadata["row_count"])!=ds.rows.Length||!metadata.ContainsKey("sources")||OutputData.Json(metadata["sources"])!=OutputData.Json(ds.sources))throw new InvalidDataException("CSV sidecar evidence mismatch");
                        frozen.Add(side,OutputData.HashFile(side));
                    }
                    results.Add(new{format=name,status=ds.complete?"complete":"partial",file=Path.GetFileName(path),sha256=OutputData.HashFile(path)});
                }catch(Exception e){failed++;results.Add(new{format=name,status="failed",error=e is InvalidOperationException||e is InvalidDataException||e is IOException?e.Message:e.GetType().Name});}
            }
            bool changed=frozen.Any(x=>!File.Exists(x.Key)||OutputData.HashFile(x.Key)!=x.Value);string status=changed||failed==formats.Length?"failed":failed>0||!ds.complete?"partial":"complete";if(changed)results.Add(new{status="failed",error="A frozen Dataset or prior output was changed by a component"});
            var manifest=new{status,ds.dataset_id,dataset_sha256=frozen[input],content_id=OutputData.ContentId(ds),ds.complete,row_count=ds.rows.Length,batch,results,warnings=ds.warnings};OutputData.WriteText(Path.Combine(batch,"manifest.json"),OutputData.Json(manifest));Console.WriteLine(OutputData.Json(manifest));return status=="complete"?0:status=="partial"?3:2;
        }catch(Exception e){Console.Error.WriteLine(OutputData.Json(new{status="failed",error=e is ArgumentException||e is InvalidOperationException||e is InvalidDataException||e is IOException?e.Message:e.GetType().Name}));return 2;}
    }
}
}
