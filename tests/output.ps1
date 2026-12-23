[Console]::OutputEncoding=[Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root 'dist'
$base = Join-Path $root 'test-private'
$dir = Join-Path $base ("output-tests-"+[Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $dir | Out-Null
function Assert($ok,$name){ if(-not $ok){throw "FAIL: $name"} }
function Invoke-Case($exe,$arguments,$expected){
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $lines = & (Join-Path $bin $exe) @arguments 2>$null; $code=$LASTEXITCODE }
    finally {$ErrorActionPreference=$old}
    Assert ($code -eq $expected) "$exe expected $expected got $code"
    if($lines){return (($lines -join [Environment]::NewLine) | ConvertFrom-Json)}
}
function Write-Json($path,$value){
    [IO.File]::WriteAllText($path,($value | ConvertTo-Json -Depth 20 -Compress),(New-Object Text.UTF8Encoding($false)))
}
$fixture=Get-Content -LiteralPath (Join-Path $root 'tests\fixtures\example-bank.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$db=Join-Path $dir 'synthetic.sqlite'
$fixturePath=Join-Path $dir 'first.json'
$fixture.rows[0].merchant='=SUM(1,2)'
$fixture.rows[1].merchant='=SUM(1,2)'
Write-Json $fixturePath $fixture
Invoke-Case 'xledger.exe' @('ingest','--file',$fixturePath,'--db',$db) 0 | Out-Null
$fixture.provider='sample-other'
$fixture.currency='CNY'
$fixture.run_id='example-2'
$fixture.daily_totals[0].currency='CNY'
foreach($row in $fixture.rows){$row.currency='CNY';$row.category='餐饮';$row.merchant='<示例&商店>'}
$fixturePath=Join-Path $dir 'second.json';Write-Json $fixturePath $fixture
Invoke-Case 'xledger.exe' @('ingest','--file',$fixturePath,'--db',$db) 0 | Out-Null
$batch=Invoke-Case 'xledger-output.exe' @('generate','--all-sources','--from','2026-01-01','--to','2026-01-01','--db',$db,'--formats','txt,csv,json,xlsx,md,report','--out-dir',$dir) 0
Assert ($batch.row_count -eq 4 -and $batch.results.Count -eq 6) 'one-query six formats'
$ds=Get-Content -LiteralPath (Join-Path $batch.batch 'dataset.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Assert ($ds.rows.Count -eq 4 -and $ds.sources.Count -eq 2 -and $ds.complete) 'multi-provider data'
$totals=@($ds.aggregates|Where-Object dimension -eq total)
Assert ($totals.Count -eq 2 -and $totals[0].expense_minor -eq 240 -and $totals[1].expense_minor -eq 240 -and $totals[0].currency -ne $totals[1].currency) 'currency isolation, duplicate preservation'
$csv=Import-Csv -LiteralPath (Join-Path $batch.batch 'ledger.csv') -Encoding UTF8
Assert (@($csv).Count -eq 4 -and @($csv | Where-Object merchant -Like "'=*").Count -eq 2) 'CSV formula escaping'
$meta=Get-Content -LiteralPath (Join-Path $batch.batch 'ledger.csv.coverage.json') -Raw -Encoding UTF8|ConvertFrom-Json
Assert ($meta.dataset_id -eq $ds.dataset_id -and $meta.row_count -eq 4) 'CSV coverage'
$j=Get-Content -LiteralPath (Join-Path $batch.batch 'ledger.json') -Raw -Encoding UTF8|ConvertFrom-Json
Assert ($j.dataset_id -eq $ds.dataset_id -and $j.rows.Count -eq 4) 'JSON identity'
$report=Get-Content -LiteralPath (Join-Path $batch.batch 'ledger.html') -Raw -Encoding UTF8
Assert ($report -match '<html' -and $report -notmatch '<示例&商店>') 'HTML escaped markup'
$report=[Net.WebUtility]::HtmlDecode($report)
Assert ($report.Contains('<span class="num">¥2.40</span>') -and $report.Contains('<span class="num">$2.40</span>') -and $report.Contains('<td class="num">-¥2.40</td>') -and -not $report.Contains('<span class="num">240</span>')) 'Report chart and table use currency symbols and major units'
$zhReport=Invoke-Case 'xledger-output.exe' @('generate','--input',(Join-Path $batch.batch 'dataset.json'),'--formats','report','--lang','zh','--out-dir',$dir) 0
$zhHtml=Get-Content -LiteralPath (Join-Path $zhReport.batch 'ledger.zh.html') -Raw -Encoding UTF8
$zhHtml=[Net.WebUtility]::HtmlDecode($zhHtml)
Assert ($zhReport.dataset_id -eq $ds.dataset_id -and $zhHtml.Contains('<span class="num">¥2.40</span>') -and $zhHtml.Contains('<td class="num">-¥2.40</td>') -and $zhHtml.Contains('<span class="num">$2.40</span>') -and $zhHtml.Contains('人民币 (¥)') -and $zhHtml.Contains('美元 ($)')) 'Chinese report symbols, currency distinctions and unchanged dataset'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead((Join-Path $batch.batch 'ledger.xlsx'))
try{
    $parts=@($zip.Entries | Select-Object -ExpandProperty FullName)
    Assert ($parts -contains 'xl/workbook.xml' -and $parts -contains 'xl/worksheets/sheet1.xml') 'XLSX package'
    foreach($entry in $zip.Entries | Where-Object {$_.FullName -match '\.(xml|rels)$'}){
        $reader=New-Object IO.StreamReader($entry.Open());try{[xml]$parsed=$reader.ReadToEnd();Assert ($parsed.DocumentElement -ne $null) 'OOXML well formed'}finally{$reader.Dispose()}
    }
}finally{$zip.Dispose()}
$partial=Invoke-Case 'xledger-output.exe' @('generate','--all-sources','--from','2026-01-01','--to','2026-01-03','--db',$db,'--formats','txt,csv,json,xlsx,md,report','--out-dir',$dir) 3
Assert ($partial.row_count -eq 4 -and -not $partial.complete -and @($partial.results|Where-Object status -eq partial).Count -eq 6) 'partial output propagated'
$pd=Get-Content -LiteralPath (Join-Path $partial.batch 'dataset.json') -Raw -Encoding UTF8|ConvertFrom-Json
Assert (@($pd.sources|Where-Object {$_.unknown_days.Count -eq 2}).Count -eq 2) 'unknown dates not fabricated as zero'
$bad=Join-Path $dir 'tampered.json';$ds.rows[0].amount_minor=999;Write-Json $bad $ds
Invoke-Case 'xledger-gen-basic.exe' @('--input',$bad,'--format','txt','--out',(Join-Path $dir 'bad.txt')) 2|Out-Null
Assert (-not(Test-Path (Join-Path $dir 'bad.txt'))) 'tampered dataset rejected'
Invoke-Case 'xledger-gen-basic.exe' @('--input',(Join-Path $batch.batch 'dataset.json'),'--format','txt','--out',(Join-Path $batch.batch 'ledger.txt')) 2|Out-Null
Assert ((Get-FileHash (Join-Path $batch.batch 'ledger.txt') -Algorithm SHA256).Hash.ToLowerInvariant() -eq ($batch.results|Where-Object format -eq txt).sha256) 'no overwrite'
Write-Output "PASS: output integration, multi-source, currency, coverage, formula escape, XML package, tamper and no-overwrite; synthetic artifacts in $dir"
$global:LASTEXITCODE=0
