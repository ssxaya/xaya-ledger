using System;
using System.Linq;
using System.Web.Script.Serialization;
internal static class SampleCollector {
    public static int Main(string[] args) {
        if(args.Length==0||args[0]!="capture")return 2;
        int i=Array.IndexOf(args,"--source");string source=i>=0&&i+1<args.Length?args[i+1]:"default";
        Console.WriteLine(new JavaScriptSerializer().Serialize(new{schema_version=2,provider="sample-file",source_id=source,account_fingerprint="synthetic-sample-"+source,run_id=Guid.NewGuid().ToString("N"),started_at=DateTimeOffset.UtcNow.ToString("o"),finished_at=DateTimeOffset.UtcNow.ToString("o"),currency="USD",timezone="UTC",status="complete",semantics="snapshot",ordering="unordered",source_end_confirmed=true,coverage=new{verified_days=new[]{"2026-01-01"}},coverage_evidence=new[]{new{date="2026-01-01",kind="complete_export",record_count=2,evidence="Synthetic standalone file row count"}},rows=Enumerable.Range(1,2).Select(j=>new{source_ordinal=j,date="2026-01-01",amount_minor=-120,direction="expense",merchant=(string)null,field_status=new{merchant="unsupported"}}).ToArray()}));
        return 0;
    }
}