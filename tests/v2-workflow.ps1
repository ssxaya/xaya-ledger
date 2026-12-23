$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$root=Split-Path -Parent $PSScriptRoot
$bin=Join-Path $root 'dist'
$fr=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$exe=Join-Path $bin 'xledger.exe'
$collector=Join-Path $bin 'xledger-example-collector.exe'
& (Join-Path $fr 'csc.exe') /nologo /target:exe /platform:x64 "/out:$collector" "/r:$fr\System.Web.Extensions.dll" (Join-Path $PSScriptRoot 'fixtures\SampleCollector.cs')
if($LASTEXITCODE -ne 0){throw 'Independent collector compile failed'}
$base=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$tmp=Join-Path $base ('xledger-v2-tests-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp|Out-Null
$db=Join-Path $tmp 'ledger.sqlite'
$envOld=$env:XLEDGER_MAIL_HOME;$env:XLEDGER_MAIL_HOME=Join-Path $tmp 'mail-home'
function Run-X([string[]]$Argv,[int]$Expected=0){
 $old=$ErrorActionPreference;try{$ErrorActionPreference='Continue';$raw=& $exe @Argv 2> (Join-Path $tmp 'stderr.log');$code=$LASTEXITCODE}finally{$ErrorActionPreference=$old}
 if($code -ne $Expected){throw "Unexpected $code expected $Expected ($($Argv[0])): $([IO.File]::ReadAllText((Join-Path $tmp 'stderr.log')))"}
 if($raw){return ($raw -join [char]10)|ConvertFrom-Json}
}
function Assert($c,$m){if(!$c){throw $m}}
function Write-Json($p,$o){[IO.File]::WriteAllText($p,($o|ConvertTo-Json -Depth 20 -Compress),[Text.UTF8Encoding]::new($false))}
try {
 $r=Run-X @('sync',$collector,'--source','sample-file:demo','--all','--db',$db)
 Assert ($r.attempts[0].stats.added_rows -eq 2) 'Initial independent capture'
 $r=Run-X @('sync',$collector,'--db',$db)
 Assert ($r.attempts[0].stats.added_rows -eq 0) 'Incremental repeat'
 Run-X @('audit','sample-file:demo','--from','2026-01-01','--to','2026-01-01','--db',$db)|Out-Null
 $ds=Run-X @('dataset','sample-file:demo','--from','2026-01-01','--to','2026-01-01','--db',$db)
 Assert ($ds.schema_version -eq 2 -and $ds.complete -and $ds.rows.Count -eq 2 -and $ds.rows[0].field_status.merchant -eq 'unsupported') 'Optional field fidelity'
 $reports=Join-Path $tmp 'reports'
 $r=Run-X @('generate','txt,csv,json,xlsx,md,report','sample-file:demo','--from','2026-01-01','--to','2026-01-01','--db',$db,'--out-dir',$reports)
 Assert ($r.results.Count -eq 6 -and $r.status -eq 'complete') 'Six format batch'
 $enReport=Join-Path $r.batch (($r.results|Where-Object format -eq 'report').file)
 $enHtml=[IO.File]::ReadAllText($enReport)
 Assert ($enHtml.Contains('<html lang="en">') -and $enHtml.Contains('Cash flow report')) 'English must be default'
 $zh=Run-X @('generate','report','sample-file:demo','--from','2026-01-01','--to','2026-01-01','--db',$db,'--out-dir',$reports,'--lang','zh')
 $zhHtml=[IO.File]::ReadAllText((Join-Path $zh.batch $zh.results[0].file))
 Assert ($zh.dataset_id -eq $r.dataset_id -and $zh.row_count -eq $r.row_count -and $zhHtml.Contains('<html lang="zh-CN">') -and $zhHtml.Contains('账单收支报告') -and $zhHtml.Contains('每日收支') -and $zhHtml.Contains('分类收支')) 'Chinese report localization or data identity'
 Run-X @('generate','report','sample-file:demo','--from','2026-01-01','--to','2026-01-01','--db',$db,'--out-dir',$reports,'--lang','fr') 2|Out-Null
 $tamper=Join-Path $bin 'xledger-gen-tamper.exe'
 & (Join-Path $fr 'csc.exe') /nologo /target:exe /platform:x64 "/out:$tamper" "/r:$fr\System.Web.Extensions.dll" (Join-Path $PSScriptRoot 'fixtures\TamperGenerator.cs') (Join-Path $root 'output\common\OutputData.cs')
 if($LASTEXITCODE -ne 0){throw 'Adversarial generator compile failed'}
 $registry=Join-Path $tmp 'plugins.json';Write-Json $registry @(@{format='tamper';executable='xledger-gen-tamper.exe';extension='tamp'})
 # Preserve a JSON array for a one-item registry on both PowerShell versions.
 [IO.File]::WriteAllText($registry,'[{"format":"tamper","executable":"xledger-gen-tamper.exe","extension":"tamp"}]',[Text.UTF8Encoding]::new($false))
 $old=$ErrorActionPreference;try{$ErrorActionPreference='Continue';$badBatch=& (Join-Path $bin 'xledger-output.exe') generate --source sample-file:demo --from 2026-01-01 --to 2026-01-01 --db $db --formats csv,tamper --out-dir $reports --plugins $registry 2>(Join-Path $tmp 'stderr.log');$badCode=$LASTEXITCODE}finally{$ErrorActionPreference=$old}
 Assert ($badCode -eq 2) 'Prior output modification must fail entire batch'
 $badResult=($badBatch -join [char]10)|ConvertFrom-Json
 Assert ($badResult.status -eq 'failed') 'Tampered batch falsely completed'
 if(Test-Path -LiteralPath $tamper){Remove-Item -LiteralPath $tamper}
 # Duplicate JSON object keys cannot silently overwrite an earlier property.
 $raw='{"schema_version":1,"schema_version":2}'
 $bad=Join-Path $tmp 'duplicate.json';[IO.File]::WriteAllText($bad,$raw,[Text.UTF8Encoding]::new($false))
 Run-X @('ingest',$bad,'--db',$db) 2|Out-Null
 $unknown=@{schema_version=2;provider='synthetic';source_id='undated';run_id='u1';started_at='2026-01-01T00:00:00Z';finished_at='2026-01-01T00:00:01Z';currency='USD';timezone='UTC';status='partial';rows=@(@{source_ordinal=5;date=$null;month=1;day=1;date_precision='month_day';raw_date='01-01';amount_minor=-100;direction='expense';field_status=@{year='unsupported'}})}
 $p=Join-Path $tmp 'unknown.json';Write-Json $p $unknown
 Run-X @('ingest',$p,'--db',$db) 3|Out-Null
 $r=Run-X @('conflicts','list','synthetic:undated','--db',$db) 3
 Assert ($r.pending.Count -eq 1 -and $null -eq $r.pending[0].day -and $r.pending[0].ordinal -eq 5) 'Undated source record retained'
 $oid=$r.pending[0].observation_id
 Run-X @('conflicts','resolve',$oid,'--date','2026-01-02','--confirm','--db',$db) 2|Out-Null
 Run-X @('conflicts','resolve',$oid,'--date','2026-01-01','--confirm','--db',$db) 3|Out-Null
 $r=Run-X @('conflicts','show',$oid,'--db',$db)
 Assert ($r.observation.day -eq '2026-01-01') 'Auditable date confirmation'
 $delta=@{schema_version=2;provider='synthetic';source_id='events';run_id='evt1';started_at='2026-01-01T00:00:00Z';finished_at='2026-01-01T00:00:01Z';currency='USD';timezone='UTC';status='partial';semantics='delta';rows=@(@{source_ordinal=1;date='2026-01-01';amount_minor=-300;direction='expense';provider_transaction_id='event-1'})}
 $event=Join-Path $tmp 'delta.json';Write-Json $event $delta
 Run-X @('ingest',$event,'--db',$db) 3|Out-Null
 $delta.run_id='evt2';Write-Json $event $delta
 Run-X @('ingest',$event,'--db',$db) 3|Out-Null
 $r=Run-X @('conflicts','list','synthetic:events','--db',$db) 3
 Assert ($r.confirmed_events.Count -eq 1) 'Delta deduplicated, never full coverage'
 $r=Run-X @('audit','synthetic:events','--days','7','--db',$db) 3
 Assert (!$r.complete) 'Audit unknown coverage not complete'
 & (Join-Path $bin 'xledger-mail.exe') setup --provider pickup --email sender@example.invalid --alias fixture --to recipient@example.invalid --pickup-directory (Join-Path $tmp 'pickup')|Out-Null
 if($LASTEXITCODE -ne 0){throw 'Fixture pickup setup failed'}
 $job=@{collector=$collector;source='sample-file:demo';account_fingerprint='synthetic-sample-demo';out_dir=$reports;format='csv';as_mode='body';from='2026-01-01';to='2026-01-01';time='08:30';sync_all=$true;send=$true;mail_account='fixture';recipients=@('recipient@example.invalid')}
 $config=Join-Path $tmp 'job.json';Write-Json $config $job
 Run-X @('job','add','demo','--config',$config,'--db',$db) 2|Out-Null
 Run-X @('job','add','demo','--config',$config,'--db',$db,'--confirm')|Out-Null
 Run-X @('job','run','demo','--db',$db,'--dry-run')|Out-Null
 Run-X @('job','resume','demo','--db',$db,'--dry-run','--confirm')|Out-Null
 Run-X @('job','run','demo','--db',$db)|Out-Null
 Run-X @('job','run','demo','--db',$db)|Out-Null
 Assert (@(Get-ChildItem -LiteralPath (Join-Path $tmp 'pickup') -Filter *.eml).Count -eq 1) 'Scheduled business idempotency'
 Assert (@(Get-ChildItem -LiteralPath (Join-Path $tmp 'jobs/logs/demo') -Filter *.json).Count -eq 2) 'Independent run logs'
 # A failed authorization or collector account mismatch must not publish data.
 Run-X @('sync',$collector,'--source','sample-file:demo','--all','--account-fingerprint','other-account','--db',$db) 2|Out-Null
 Write-Output 'PASS: Capture v2 independent exe, repeat sync, optional fields, all 6 outputs, strict JSON, date conflict, delta events, audit, authorized job dry-run and pickup idempotency, account mismatch.'
}finally{
 $env:XLEDGER_MAIL_HOME=$envOld
 $target=[IO.Path]::GetFullPath($tmp)
 if($target.StartsWith($base.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase) -and ([IO.Path]::GetFileName($target) -match '^xledger-v2-tests-[0-9a-f]{32}$')){Remove-Item -LiteralPath $target -Recurse -Force}
}
$global:LASTEXITCODE=0
