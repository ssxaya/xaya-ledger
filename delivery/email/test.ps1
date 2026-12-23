param([string]$Exe = (Join-Path $PSScriptRoot '..\..\dist\xledger-deliver-mail.exe'))
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$OutputEncoding=[Text.Encoding]::UTF8
$Exe = (Resolve-Path -LiteralPath $Exe).Path
$base = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$tmp = Join-Path $base ('xledger-mail-tests-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($tmp) | Out-Null
$utf = New-Object Text.UTF8Encoding($false)
function Set-Utf8([string]$Path,[string]$Text) { [IO.File]::WriteAllText($Path,$Text,$utf) }
function Invoke-Case([string[]]$Arguments,[int]$Expected) {
    $old=$ErrorActionPreference
    try {
        $ErrorActionPreference='Continue'
        $stdout=& $Exe @Arguments 2> (Join-Path $tmp 'stderr.txt')
        $code=$LASTEXITCODE
    } finally { $ErrorActionPreference=$old }
    if($code -ne $Expected){ throw "Unexpected exit $code, expected $Expected" }
    if($stdout){ return ($stdout -join [char]10 | ConvertFrom-Json) }
    return $null
}
function Assert-True([bool]$Condition,[string]$Label) { if(-not $Condition){throw $Label} }
try {
    $profile=Join-Path $tmp 'profile.json'
    $draft=Join-Path $tmp 'draft.eml'
    $csv=Join-Path $tmp 'sample.csv'
    Set-Utf8 $csv ("date,amount_minor"+[char]10+"2026-01-01,1200")
    Set-Utf8 $profile (@{mode='pickup';from='sender@example.invalid';to=@('recipient@example.invalid');pickup_directory='pickup';state_directory='state'} | ConvertTo-Json)
    $r=Invoke-Case @('draft','--text','Synthetic body 管理','--subject','Fixture report','--attach',$csv,'--out',$draft) 0
    Assert-True ($r.status -eq 'draft' -and $r.attachments -eq 1) 'Draft missing attachment'
    Assert-True ((Test-Path -LiteralPath $draft) -and (Test-Path -LiteralPath ($draft+'.draft.json'))) 'EML or sidecar missing'
    Set-Utf8 $csv 'changed after draft'
    $r=Invoke-Case @('preview','--draft',$draft,'--profile',$profile) 0
    Assert-True ($r.body -eq 'Synthetic body 管理' -and $r.attachments.Count -eq 1 -and $r.attachments[0].name -eq 'sample.csv' -and $r.to[0] -eq 'recipient@example.invalid') 'Preview differs'
    Invoke-Case @('send','--draft',$draft,'--profile',$profile) 2 | Out-Null
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $tmp 'pickup'))) 'Send without confirmation created pickup'
    $r=Invoke-Case @('send','--draft',$draft,'--profile',$profile,'--confirm') 0
    Assert-True ($r.status -eq 'picked_up') 'Mock delivery failed'
    $pickup = Get-ChildItem -LiteralPath (Join-Path $tmp 'pickup') -Filter *.eml -File
    Assert-True (@($pickup).Count -eq 1) 'Expected one MIME file'
    $mime = [IO.File]::ReadAllText($pickup[0].FullName)
    Assert-True ($mime -match 'recipient@example\.invalid' -and $mime -match 'sample\.csv') 'MIME recipient/attachment missing'
    $r=Invoke-Case @('send','--draft',$draft,'--profile',$profile,'--confirm') 0
    Assert-True ($r.status -eq 'duplicate') 'Repeated send was not deduplicated'
    Assert-True (@(Get-ChildItem -LiteralPath (Join-Path $tmp 'pickup') -Filter *.eml -File).Count -eq 1) 'Duplicate MIME file'
    $textDraft=Join-Path $tmp 'direct.json'
    $r=Invoke-Case @('draft','--text','Direct plain text','--out',$textDraft) 0
    Assert-True ($r.attachments -eq 0) 'Unexpected attachment'
    $r=Invoke-Case @('send','--draft',$textDraft,'--profile',$profile,'--confirm') 0
    Assert-True ($r.status -eq 'picked_up') 'Plain text send failed'
    $broken=Join-Path $tmp 'broken'
    Set-Utf8 $broken 'not a directory'
    $badProfile=Join-Path $tmp 'bad-profile.json'
    Set-Utf8 $badProfile (@{mode='pickup';from='sender@example.invalid';to=@('recipient@example.invalid');pickup_directory='broken';state_directory='bad-state'} | ConvertTo-Json)
    Invoke-Case @('send','--draft',$textDraft,'--profile',$badProfile,'--confirm') 2 | Out-Null
    Assert-True (@(Get-ChildItem -LiteralPath (Join-Path $tmp 'bad-state') -Filter *.pending).Count -eq 0) 'Definite local failure created a pending delivery'
    Remove-Item -LiteralPath $broken
    $r=Invoke-Case @('send','--draft',$textDraft,'--profile',$badProfile,'--confirm') 0
    Assert-True ($r.status -eq 'picked_up') 'Corrected pickup destination could not be retried'
    $sent=Join-Path (Join-Path $tmp 'bad-state') ($r.delivery_id+'.sent')
    Move-Item -LiteralPath $sent -Destination (Join-Path (Join-Path $tmp 'bad-state') ($r.delivery_id+'.pending'))
    Invoke-Case @('send','--draft',$textDraft,'--profile',$badProfile,'--confirm') 3 | Out-Null
    Assert-True (@(Get-ChildItem -LiteralPath (Join-Path $tmp 'broken') -Filter *.eml).Count -eq 1) 'Uncertain pending delivery was retried'
    $metaPath=$draft+'.draft.json'
    $original=[IO.File]::ReadAllText($metaPath)
    $modified=$original | ConvertFrom-Json
    $modified.body='tampered metadata'
    Set-Utf8 $metaPath ($modified | ConvertTo-Json -Depth 10 -Compress)
    Invoke-Case @('preview','--draft',$draft) 2 | Out-Null
    Set-Utf8 $metaPath $original
    Add-Content -LiteralPath $draft -Value 'tampered'
    Invoke-Case @('preview','--draft',$draft) 2 | Out-Null
    Write-Output 'PASS: mail draft, preview, frozen attachments, explicit confirmation, pickup, text-only, deduplication, uncertain delivery, tamper detection.'
} finally {
    $target=[IO.Path]::GetFullPath($tmp)
    if($target.StartsWith($base,[StringComparison]::OrdinalIgnoreCase) -and ([IO.Path]::GetFileName($target) -match '^xledger-mail-tests-[0-9a-f]{32}$')){
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
$global:LASTEXITCODE=0
