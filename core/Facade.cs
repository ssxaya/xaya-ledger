using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using XLedger.Output;
namespace XLedger {
internal static partial class Program {
    static string QuoteArg(string s){
        var b=new StringBuilder("\"");int n=0;
        foreach(char c in s){if(c=='\\'){n++;continue;}if(c=='"'){b.Append('\\',n*2+1);b.Append(c);}else{b.Append('\\',n);b.Append(c);}n=0;}
        b.Append('\\',n*2);return b.Append('"').ToString();
    }
    static int Component(string exe,IEnumerable<string> argv,bool redirect,out string stdout){
        var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,exe);Need(File.Exists(path),"component unavailable: "+exe);
        var psi=new ProcessStartInfo(path,String.Join(" ",argv.Select(QuoteArg))){UseShellExecute=false,CreateNoWindow=redirect,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,RedirectStandardOutput=redirect,RedirectStandardError=redirect};
        if(redirect){psi.StandardOutputEncoding=OutputData.Utf8;psi.StandardErrorEncoding=Encoding.UTF8;}
        using(var p=Process.Start(psi)){
            if(!redirect){p.WaitForExit();stdout="";return p.ExitCode;}
            var output=Task.Factory.StartNew(()=>ReadBounded(p.StandardOutput,2*1024*1024));var err=Task.Factory.StartNew(()=>ReadBounded(p.StandardError,1024*1024));
            var timer=Stopwatch.StartNew();while(!p.WaitForExit(100)){if(output.IsFaulted||err.IsFaulted||timer.Elapsed.TotalMinutes>40){p.Kill();p.WaitForExit();throw new IOException("Component timeout or output limit");}}
            if(!Task.WaitAll(new Task[]{output,err},10000))throw new IOException("Component streams did not close");
            stdout=output.Result;if(!String.IsNullOrEmpty(err.Result))Console.Error.Write(err.Result);return p.ExitCode;
        }
    }
    static List<string> QueryArgs(Args a,string source,bool delivery=false){
        var list=new List<string>();Need(!(source!=null&&(a.Has("--all-sources")||a.Has("--input")))&&!(a.Has("--all-sources")&&a.Has("--input")),"choose one input");
        if(source!=null){list.Add("--source");list.Add(source);}
        else if(a.Has("--all-sources"))list.Add("--all-sources");
        else if(a.Has("--input")){list.Add("--input");list.Add(Path.GetFullPath(a.Get("--input")));return list;}
        else throw new ArgumentException("Select a source, --all-sources or --input");
        foreach(var key in new[]{"--db","--from","--to","--month","--category"}){string actual=delivery&&key=="--to"?"--until":key;if(a.Has(actual)){list.Add(key);list.Add(key=="--db"?Path.GetFullPath(a.Get(actual)):a.Get(actual));}}
        if(a.Has("--days")){Need(!a.Has("--from")&&!a.Has("--month"),"range options conflict");list.Add("--from");list.Add(Iso(ParseDay(a.Get(delivery?"--until":"--to",Iso(ChinaToday()))).AddDays(1-a.Int("--days",0,1,40000))));}
        return list;
    }
    sealed class BatchResult {public string Folder,Dataset,Manifest,Status;public int Code;public Dictionary<string,string> Outputs;}
    static BatchResult GenerateBatch(List<string> query,string formats,string dir,string lang=null){
        Directory.CreateDirectory(dir);var list=new List<string>{"generate","--formats",formats,"--out-dir",Path.GetFullPath(dir)};list.AddRange(query);if(lang!=null)list.AddRange(new[]{"--lang",lang});
        string result;int code=Component("xledger-output.exe",list,true,out result);
        if(code!=0&&code!=3)throw new InvalidOperationException("Generation failed");
        var m=Obj(Serializer.DeserializeObject(result),"batch manifest");var folder=Path.GetFullPath(Str(m,"batch",4096));
        Need(folder.StartsWith(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"batch path");
        string manifest=Path.Combine(folder,"manifest.json"),dataset=Path.Combine(folder,"dataset.json");Need(File.Exists(manifest)&&File.Exists(dataset),"missing batch files");
        var b=new BatchResult{Folder=folder,Dataset=dataset,Manifest=manifest,Status=Str(m,"status"),Code=code,Outputs=new Dictionary<string,string>()};
        foreach(var raw in Arr(m,"results")){
            var item=Obj(raw,"result");if(Str(item,"status")=="failed")continue;string f=Str(item,"file");Need(Path.GetFileName(f)==f,"output path");string file=Path.Combine(folder,f);Need(File.Exists(file)&&OutputData.HashFile(file)==Str(item,"sha256"),"output digest");b.Outputs.Add(Str(item,"format"),file);
        }
        return b;
    }
    static int GenerateCli(Args a){
        a.Only("--input","--all-sources","--db","--from","--to","--days","--month","--category","--out","--out-dir","--lang");
        Need(a.Pos.Count>=1&&a.Pos.Count<=2,"generate FORMAT[,FORMAT] [SOURCE]");
        string format=a.Pos[0],source=a.Pos.Count==2?a.Pos[1]:null;
        Need(!(a.Has("--out")&&a.Has("--out-dir")),"choose output file or folder");Need(!a.Has("--out")||!format.Contains(","),"single format for --out");
        var b=GenerateBatch(QueryArgs(a,source),format,Path.GetFullPath(a.Get("--out-dir",Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"exports"))),a.Get("--lang"));
        if(a.Has("--out")){
            string target=Path.GetFullPath(a.Get("--out"));string file;Need(b.Outputs.TryGetValue(format,out file),"requested format not generated");
            if(File.Exists(target)||File.Exists(target+".coverage.json"))throw new IOException("Output already exists");
            OutputData.WriteAtomic(target,s=>{using(var f=File.OpenRead(file))f.CopyTo(s);});
            if(File.Exists(file+".coverage.json")){try{OutputData.WriteAtomic(target+".coverage.json",s=>{using(var f=File.OpenRead(file+".coverage.json"))f.CopyTo(s);});}catch{File.Delete(target);throw;}}
            Console.WriteLine(J(new{status=b.Status,file=target,batch=b.Folder,manifest=b.Manifest}));
        }else Console.WriteLine(File.ReadAllText(b.Manifest,OutputData.Utf8));
        return b.Code;
    }
    static int DeliverCli(Args a){
        a.Only("--file","--format","--as","--to","--account","--profile","--confirm","--allow-partial","--job-key","--out-dir","--subject","--db","--input","--all-sources","--from","--until","--days","--month","--category","--lang");
        Need(a.Pos.Count>=1&&a.Pos.Count<=2&&a.Pos[0]=="email","deliver email [SOURCE]");string source=a.Pos.Count==2?a.Pos[1]:null;
        var args=new List<string>{"send"};foreach(var k in new[]{"--to","--account","--subject","--job-key","--profile"})if(a.Has(k)){args.Add(k);args.Add(k=="--profile"?Path.GetFullPath(a.Get(k)):a.Get(k));}
        foreach(var k in new[]{"--confirm","--allow-partial"})if(a.Has(k))args.Add(k);
        if(a.Has("--file")){
            Need(source==null&&!a.Has("--input")&&!a.Has("--job-key"),"manual file input only");string file=Path.GetFullPath(a.Get("--file"));Need(File.Exists(file),"file");
            if(a.Get("--as","body")=="attachment"){args.AddRange(new[]{"--text","XLedger attachment","--attach",file});}else{Need(a.Get("--as","body")=="body","delivery mode");args.AddRange(new[]{"--text-file",file});}
        } else {
            string format=a.Get("--format","txt"),asMode=a.Get("--as",format=="txt"?"body":"attachment");
            Need(!format.Contains(",")&&new[]{"body","attachment"}.Contains(asMode),"delivery format/mode");
            if(asMode=="body")Need(new[]{"txt","csv","json","md"}.Contains(format),"file body must be text; use attachment for reports and XLSX");
            var b=GenerateBatch(QueryArgs(a,source,true),format,Path.GetFullPath(a.Get("--out-dir",Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"exports"))),a.Get("--lang"));
            if(b.Code!=0&&!a.Has("--allow-partial"))throw new InvalidOperationException("Incomplete ledger cannot be delivered");
            string file;Need(b.Outputs.TryGetValue(format,out file),"format missing");
            args.AddRange(new[]{"--input",b.Dataset,"--manifest",b.Manifest});
            if(asMode=="body")args.AddRange(new[]{"--body-file",file});else args.AddRange(new[]{"--attach",file});
        }
        string stdout;int code=Component("xledger-mail.exe",args,a.Has("--confirm"),out stdout);if(!String.IsNullOrEmpty(stdout))Console.Write(stdout);return code;
    }
}
}
