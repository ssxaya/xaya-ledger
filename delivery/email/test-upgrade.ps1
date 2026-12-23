param([string]$Exe=(Join-Path $PSScriptRoot '..\..\dist\xledger-mail.exe'))
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$OutputEncoding=[Text.Encoding]::UTF8
$Exe=(Resolve-Path -LiteralPath $Exe).Path
$base=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$tmp=Join-Path $base ('xledger-mail-upgrade-tests-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($tmp)|Out-Null
$oldHome=$env:XLEDGER_MAIL_HOME
$env:XLEDGER_MAIL_HOME=Join-Path $tmp 'accounts'
$utf=New-Object Text.UTF8Encoding($false)
function Set-Text($path,$value){[IO.File]::WriteAllText($path,$value,$utf)}
function Run-Mail([string[]]$Arguments,[int]$Expected=0){
 $old=$ErrorActionPreference
 try{$ErrorActionPreference='Continue';$out=& $Exe @Arguments 2> (Join-Path $tmp 'error.log');$code=$LASTEXITCODE}
 finally{$ErrorActionPreference=$old}
 if($code -ne $Expected){throw "Unexpected code $code expected $Expected for $($Arguments[0]); $([IO.File]::ReadAllText((Join-Path $tmp 'error.log')))"}
 if($out){return (($out -join [char]10)|ConvertFrom-Json)}
}
function Assert($condition,$label){if(!$condition){throw $label}}
try{
 $p1=Join-Path $tmp 'pickup1';$p2=Join-Path $tmp 'pickup2'
 $r=Run-Mail @('setup','--provider','pickup','--email','sender1@example.invalid','--alias','first','--to','recipient1@example.invalid','--pickup-directory',$p1)
 Assert ($r.account -eq 'first' -and $r.is_default) 'First account not default'
 $r=Run-Mail @('setup','--provider','pickup','--email','sender2@example.invalid','--alias','second','--to','recipient2@example.invalid','--pickup-directory',$p2)
 Assert (!$r.is_default) 'Second account stole default'
 $r=Run-Mail @('accounts','list')
 Assert ($r.default_account -eq 'first' -and $r.accounts.Length -eq 2) 'Account list wrong'
 $r=Run-Mail @('accounts','test','first')
 Assert (!$r.mail_sent -and (Test-Path -LiteralPath $p1) -eq $false) 'Account test created a message'
 $csv=Join-Path $tmp 'sample.csv'
 $content="date,merchant,amount_minor"+[char]10+("2026-01-01,中文 "+('x'*20000)+",1234"+[char]10)
 Set-Text $csv $content
 $a=Join-Path $tmp 'sample.xlsx';[IO.File]::WriteAllBytes($a,[byte[]](80,75,3,4,0,1,2,3))
 $draft=Join-Path $tmp 'body.json'
 Run-Mail @('draft','--text-file',$csv,'--attach',$a,'--out',$draft)|Out-Null
 $r=Run-Mail @('preview','--draft',$draft)
 Assert ($r.body -ceq $content -and $r.to[0] -eq 'recipient1@example.invalid' -and $r.attachments[0].bytes -eq 8) 'UTF-8 CSV or default preview mismatch'
 Run-Mail @('send','--text-file',$csv) 2|Out-Null
 Assert (!(Test-Path -LiteralPath $p1)) 'Unconfirmed direct send wrote email'
 $r=Run-Mail @('send','--text-file',$csv,'--attach',$a,'--confirm')
 Assert ($r.status -eq 'picked_up' -and @(Get-ChildItem -LiteralPath $p1 -Filter *.eml).Count -eq 1) 'Direct send failed'
 $r=Run-Mail @('send','--text-file',$csv,'--attach',$a,'--confirm')
 Assert ($r.status -eq 'duplicate') 'Duplicate direct send was not blocked'
 $r=Run-Mail @('send','--account','second','--to','override@example.invalid','--text','same content','--confirm')
 Assert ($r.status -eq 'picked_up' -and @(Get-ChildItem -LiteralPath $p2 -Filter *.eml).Count -eq 1) 'Account override failed'
 $mime=[IO.File]::ReadAllText((Get-ChildItem -LiteralPath $p2 -Filter *.eml)[0].FullName)
 Assert ($mime.Contains('sender2@example.invalid') -and $mime.Contains('override@example.invalid') -and !$mime.Contains('recipient2@example.invalid')) 'Incorrect envelope'
 Run-Mail @('accounts','default','second')|Out-Null
 $r=Run-Mail @('accounts','list');Assert ($r.default_account -eq 'second') 'Default switch failed'
 $json=Join-Path $tmp 'content.json';$jsonText='{"merchant":"中文","amount_minor":1234}';Set-Text $json $jsonText
 $dj=Join-Path $tmp 'json-draft.json';Run-Mail @('draft','--text-file',$json,'--out',$dj)|Out-Null
 $r=Run-Mail @('preview','--draft',$dj);Assert ($r.body -ceq $jsonText) 'JSON raw body changed'
 $html=Join-Path $tmp 'safe.html';Set-Text $html '<h1 style="color: #123456">报告</h1><table><tr><td>支出</td><td>1234</td></tr></table>'
 $hd=Join-Path $tmp 'html.eml';Run-Mail @('draft','--html-file',$html,'--out',$hd)|Out-Null
 $r=Run-Mail @('preview','--draft',$hd);Assert ($r.html_body -match '<h1' -and $r.body.Contains('报告') -and $r.body.Contains('1234')) 'HTML alternative missing'
 $mime=[IO.File]::ReadAllText($hd);Assert ($mime.Contains('text/html') -and $mime.Contains('text/plain')) 'HTML MIME alternatives missing'
 $bad=Join-Path $tmp 'bad.html';Set-Text $bad '<img src="https://example.invalid/track"><script>alert(1)</script>'
 Run-Mail @('draft','--html-file',$bad,'--out',(Join-Path $tmp 'blocked.json')) 2|Out-Null
 Assert (!(Test-Path -LiteralPath (Join-Path $tmp 'blocked.json'))) 'Unsafe HTML was emitted'
 Run-Mail @('draft','--text-file',$a,'--out',(Join-Path $tmp 'binary.json')) 2|Out-Null
 $repo=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
 $core=Join-Path $repo 'dist\xledger.exe'
 $fixture=Join-Path $repo 'tests\fixtures\example-bank.json'
 $db=Join-Path $tmp 'synthetic.sqlite'
 & $core ingest --file $fixture --db $db | Out-Null
 Assert ($LASTEXITCODE -eq 0) 'Synthetic fixture ingest failed'
 $dataset=Join-Path $tmp 'dataset.json'
 & $core dataset --all-sources --from 2026-01-01 --to 2026-01-01 --db $db --out $dataset | Out-Null
 Assert ($LASTEXITCODE -eq 0) 'Synthetic dataset creation failed'
 $mailTable=Join-Path $tmp 'dataset-table.json'
 Run-Mail @('draft','--input',$dataset,'--body','html','--out',$mailTable)|Out-Null
 $r=Run-Mail @('preview','--draft',$mailTable)
 $rows=([IO.File]::ReadAllText($dataset)|ConvertFrom-Json).rows
 Assert ($r.html_body.Contains('<table') -and $r.html_body.Contains('Amount (minor units)') -and ([regex]::Matches($r.html_body,'<tbody>.*?</tbody>','Singleline')).Count -eq 1 -and ([regex]::Matches($r.html_body,'<tr>').Count-1) -eq $rows.Count) 'Dataset email table did not retain every row'
 foreach($row in $rows){Assert ($r.body.Contains([string]$row.amount_minor)) 'Amount missing in HTML plain text fallback'}
 $partial=[IO.File]::ReadAllText($dj)|ConvertFrom-Json;$partial.complete=$false
 $part=Join-Path $tmp 'partial.json';Set-Text $part ($partial|ConvertTo-Json -Compress -Depth 12)
 Run-Mail @('send','--draft',$part,'--confirm') 2|Out-Null
 Run-Mail @('send','--draft',$part,'--confirm','--allow-partial') 2|Out-Null
 $partialData=Join-Path $tmp 'partial-dataset.json'
 & $core dataset --all-sources --from 2026-01-01 --to 2026-01-02 --db $db --out $partialData | Out-Null
 Assert ($LASTEXITCODE -eq 3) 'Partial dataset must be explicit'
 Run-Mail @('send','--input',$partialData,'--confirm') 2|Out-Null
 Run-Mail @('send','--input',$partialData,'--confirm','--allow-partial')|Out-Null
 $regenerated=Join-Path $tmp 'regenerated';New-Item -ItemType Directory -Path $regenerated|Out-Null
 $sameName=Join-Path $regenerated 'dataset.json';$copy=[IO.File]::ReadAllText($dataset);Set-Text $sameName ([regex]::Replace($copy,'"generated_at":"[^"]+"' ,'"generated_at":"2026-01-03T01:02:03Z"',1))
 $r=Run-Mail @('send','--input',$dataset,'--attach',$dataset,'--job-key','synthetic-period','--confirm')
 Assert ($r.status -eq 'picked_up') 'First business delivery failed'
 $r=Run-Mail @('send','--input',$sameName,'--attach',$sameName,'--job-key','synthetic-period','--confirm')
 Assert ($r.status -eq 'duplicate') 'Regenerated dataset was sent twice'
 Run-Mail @('accounts','remove','first','--confirm')|Out-Null
 $r=Run-Mail @('accounts','list');Assert ($r.accounts.Length -eq 1 -and $r.default_account -eq 'second') 'Remove account wrong'
 Write-Output 'PASS: multiple/default accounts, direct confirmed send, explicit recipient, raw UTF-8 CSV/JSON, long text, binary exclusion, HTML MIME/safety, partial opt-in, duplicate suppression.'
}finally{
 $env:XLEDGER_MAIL_HOME=$oldHome
 $target=[IO.Path]::GetFullPath($tmp)
 if($target.StartsWith($base,[StringComparison]::OrdinalIgnoreCase) -and ([IO.Path]::GetFileName($target) -match '^xledger-mail-upgrade-tests-[0-9a-f]{32}$')){
  Remove-Item -LiteralPath $target -Recurse -Force
 }
}
$global:LASTEXITCODE=0
