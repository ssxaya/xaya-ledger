param([int[]]$Rows=@(2000,10000))
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$root=Split-Path -Parent $PSScriptRoot
$bin=Join-Path $root 'dist'
$base=Join-Path $root ('test-private\bench-output-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $base|Out-Null
function Run-Bench($exe,$arg,$name){
    $stdout=Join-Path $base ($name+'.json')
    $stderr=Join-Path $base ($name+'.log')
    $watch=[Diagnostics.Stopwatch]::StartNew()
    # Each native argument is quoted; the fixture paths contain no embedded quotes.
    $cmd=($arg|ForEach-Object {'"'+$_+'"'}) -join ' '
    $psi=New-Object Diagnostics.ProcessStartInfo
    $psi.FileName=Join-Path $bin $exe
    $psi.Arguments=$cmd
    $psi.UseShellExecute=$false
    $psi.CreateNoWindow=$true
    $psi.RedirectStandardOutput=$true
    $psi.RedirectStandardError=$true
    $psi.StandardOutputEncoding=[Text.Encoding]::UTF8
    $psi.StandardErrorEncoding=[Text.Encoding]::UTF8
    $p=[Diagnostics.Process]::Start($psi)
    $outTask=$p.StandardOutput.ReadToEndAsync()
    $errTask=$p.StandardError.ReadToEndAsync()
    $peak=0L;while(-not $p.HasExited){try{$p.Refresh();$peak=[Math]::Max($peak,$p.PeakWorkingSet64)}catch{};Start-Sleep -Milliseconds 10}
    $p.WaitForExit();$code=$p.ExitCode;try{$peak=[Math]::Max($peak,$p.PeakWorkingSet64)}catch{}
    [IO.File]::WriteAllText($stdout,$outTask.GetAwaiter().GetResult(),[Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($stderr,$errTask.GetAwaiter().GetResult(),[Text.UTF8Encoding]::new($false))
    $p.Dispose()
    $watch.Stop()
    if($code -ne 0){throw "$name exited $code"}
    [pscustomobject]@{ms=$watch.ElapsedMilliseconds;peak_bytes=$peak;result=(Get-Content $stdout -Raw -Encoding UTF8|ConvertFrom-Json)}
}
foreach($n in $Rows) {
    if($n -lt 10 -or $n -gt 10000 -or $n % 10 -ne 0){throw 'Rows must be a multiple of 10 in 10..10000'}
    $from=[DateTime]'2020-01-01';$to=$from.AddDays(($n/10)-1)
    $dates=New-Object 'System.Collections.Generic.List[string]'
    $data=New-Object 'System.Collections.Generic.List[object]'
    $totals=New-Object 'System.Collections.Generic.List[object]'
    for($d=$to;$d -ge $from;$d=$d.AddDays(-1)){
        $day=$d.ToString('yyyy-MM-dd');$dates.Add($day)
        $totals.Add(@{date=$day;currency='CNY';income_minor=0;expense_minor=1200;evidence='synthetic fixture'})
        for($i=0;$i -lt 10;$i++){
            $data.Add(@{date=$day;time='09:30';merchant=('Synthetic shop '+($i%4));category=('Category '+($i%3));amount_minor=-120;amount_text='-1.20';direction='expense';currency='CNY';provider_transaction_id=$null;source_ordinal=$data.Count+1})
        }
    }
    $fromText=$from.ToString('yyyy-MM-dd');$toText=$to.ToString('yyyy-MM-dd')
    $c=@{schema_version=1;provider='synthetic';source_id=('bench'+$n);run_id='bench-run';started_at='2026-01-01T00:00:00Z';finished_at='2026-01-01T00:00:01Z';timezone='UTC';currency='CNY';request=@{mode='date';from=$fromText;to=$toText;count=$null};observed=@{oldest=$fromText;newest=$toText;loaded_count=$n;returned_count=$n};status='complete';stop_reason='synthetic fixture';source_end_confirmed=$false;coverage=@{verified_days=$dates.ToArray();partial_days=@();unknown_days=@()};daily_totals=$totals.ToArray();rows=$data.ToArray()}
    $cap=Join-Path $base ("capture-$n.json");$db=Join-Path $base ("bench-$n.sqlite")
    [IO.File]::WriteAllText($cap,($c|ConvertTo-Json -Depth 20 -Compress),(New-Object Text.UTF8Encoding($false)))
    $ing=Run-Bench 'xledger.exe' @('ingest','--file',$cap,'--db',$db) ("ingest-$n")
    $out=Join-Path $base ("dataset-$n.json")
    $ds=Run-Bench 'xledger.exe' @('dataset','--provider','synthetic','--source',('bench'+$n),'--from',$fromText,'--to',$toText,'--db',$db,'--out',$out) ("dataset-result-$n")
    if($ds.result.row_count -ne $n){throw 'row count mismatch'}
    $timings=@{}
    foreach($format in @('txt','csv','json','xlsx','md','html')){
        $exe=if($format -in 'txt','csv','json'){'xledger-gen-basic.exe'}elseif($format -in 'xlsx','md'){'xledger-gen-document.exe'}else{'xledger-gen-report.exe'}
        $dest=Join-Path $base ("ledger-$n.$format")
        $r=Run-Bench $exe @('--input',$out,'--format',$format,'--out',$dest) ("$format-$n")
        if($r.result.row_count -ne $n -or $r.result.dataset_id -ne $ds.result.dataset_id){throw 'generator mismatch'}
        $timings[$format]=@{ms=$r.ms;peak_bytes=$r.peak_bytes;bytes=(Get-Item -LiteralPath $dest).Length}
    }
    [pscustomobject]@{rows=$n;ingest_ms=$ing.ms;dataset_ms=$ds.ms;dataset_peak_bytes=$ds.peak_bytes;dataset_bytes=(Get-Item -LiteralPath $out).Length;formats=$timings}|ConvertTo-Json -Depth 5 -Compress
}
