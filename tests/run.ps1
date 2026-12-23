$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    & cmd.exe /c build.cmd
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    & .\dist\xledger-wechat.exe self-test
    if ($LASTEXITCODE -ne 0) { throw 'Provider tests failed' }
    & .\dist\xledger.exe self-test
    if ($LASTEXITCODE -ne 0) { throw 'Core tests failed' }
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("xledger-fixture-"+[Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    $db=Join-Path $tmp 'fixture.sqlite'
    try {
        & .\dist\xledger.exe ingest --file tests\fixtures\example-bank.json --db $db
        if ($LASTEXITCODE -ne 0) { throw 'Fixture ingest failed' }
        $repeat = & .\dist\xledger.exe ingest --file tests\fixtures\example-bank.json --db $db | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or -not $repeat.duplicate_run -or $repeat.added_rows -ne 0) { throw 'Duplicate ingest failed' }
        $a = & .\dist\xledger.exe audit --db $db --provider example-bank --source sample --from 2026-01-01 --to 2026-01-01 | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or $a.mismatched_days -ne 0 -or $a.checked_days -ne 1) { throw 'Audit failed' }
        $q = & .\dist\xledger.exe query --db $db --provider example-bank --source sample --from 2026-01-01 --to 2026-01-01 | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or @($q.rows).Count -ne 2 -or $q.rows[0].currency -ne 'USD') { throw 'Query failed' }
        "PASS: independent fixture CLI ingest, idempotency, audit, query"
    } finally {
        foreach($file in @($db,"$db-wal","$db-shm","$db.sync.lock")) {
            if(Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
        }
        if((Get-ChildItem -LiteralPath $tmp -Force | Measure-Object).Count -eq 0) { Remove-Item -LiteralPath $tmp }
    }
} finally { Pop-Location }
