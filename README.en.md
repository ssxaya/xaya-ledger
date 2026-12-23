# Xaya's Ledger

[简体中文](README.md) | English

Xaya's Ledger is a Windows command-line tool for personal financial data, built with C# and SQLite. Collectors, the ledger core, generators and delivery adapters are separate components.

## Purpose

Personal statements from many payment platforms in mainland China require manual exports. Xaya's Ledger began as a way to bring this information into agent workflows. Rather than focusing on manual expense tracking, budgeting or a graphical interface, it provides a local, verifiable data foundation that scripts, agents and other applications can use.

WeChat Pay is the current platform adapter. Versioned, open JSON contracts allow independent developers to connect data sources from other countries and regions, including exports and supported APIs.

## Architecture

```text
             Collector EXE
                  │ Capture v2 (JSON)
                  ▼
       xledger · SQLite core
   orchestration / observations / matching
          verification / storage
                  │ Dataset v2 (JSON)
                  ▼
         ┌────────┴─────────┐
         │                  │
      Generators         Delivery adapters
      TXT/CSV/JSON       Email body/attachments
      XLSX/MD/HTML       SMTP/account configuration
```

Collectors retrieve data and report evidence about what was actually observed. The core decides initial and incremental sync, matching, retry scopes, conflicts, storage and reporting coverage. Generators and delivery adapters are peers consuming a read-only dataset or verified files. The local job runner orchestrates the workflow through Windows Task Scheduler.

Integrity comes before efficiency and features. Unknown fields remain unknown; repeated identical transactions retain their multiplicity. Unverified observations and conflicting records are stored separately rather than silently included in confirmed totals.

## Why a CLI?

The CLI gives scripts and agents explicit parameters, structured results and exit codes. Actual data processing runs in the program, while higher-level applications can control workflows or build their own interfaces. A collector executable can be supplied directly as an argument.

## Build

From the checkout in Windows PowerShell:

```powershell
.\build.cmd
cd dist
.\xledger.exe help
```

The build uses the Windows .NET Framework 4.8 compiler and system SQLite. The email build retrieves version- and SHA-256-pinned MailKit dependencies.

## Quick start

In WeChat for Windows, open WeChat Pay → My Bills → bookkeeping statistics → details. Use the official, unfiltered statement view.

```powershell
.\xledger.exe doctor xledger-wechat.exe
.\xledger.exe sync xledger-wechat.exe --source wechat:personal --days 7
.\xledger.exe sync xledger-wechat.exe --source wechat:personal
.\xledger.exe query wechat:personal --days 7
.\xledger.exe audit wechat:personal --days 7
.\xledger.exe conflicts list wechat:personal
```

Choose a date, quantity or all-history scope for the first sync; later runs can use the existing collector binding. The optional `--max-read` sets a separate conservative read budget. WeChat counts potential record text controls in bounded mode and stops before exceeding the budget or inspecting an unresolved/older date boundary.

Capture and ingest independently:

```powershell
.\xledger.exe capture xledger-wechat.exe --source wechat:personal --days 7 --out capture.json
.\xledger.exe ingest capture.json
```

Exit codes: 0 success, 2 failure or waiting, 3 partial coverage or conflict. Audit distinguishes historical coverage, the latest synchronization, and unassigned observations.

### Generate and deliver

```powershell
.\xledger.exe generate csv wechat:personal --month 2026-12 --out bills.csv
.\xledger.exe generate txt,csv,json,xlsx,md,report wechat:personal --month 2026-12 --out-dir reports
.\xledger.exe setup email
.\xledger.exe deliver email wechat:personal --month 2026-12 --format csv --to recipient@example.invalid
.\xledger.exe deliver email wechat:personal --from 2026-12-01 --until 2026-12-07 --format txt --as body --to recipient@example.invalid
```

In the delivery command, `--to` means recipient; use `--until` for the final report date. Generation and delivery do not implicitly sync. Each batch shares a frozen Dataset, manifest, SHA-256 hashes and coverage evidence. Confirm sender, recipients, content and attachments. Incomplete ledger delivery is blocked by default. Email supports Gmail, Outlook, QQ, 163, custom SMTP and local pickup, with current-Windows-user credential protection.

HTML reports default to English. Use `--lang zh` for Simplified Chinese, or `--lang en` explicitly. Dates, amounts and Dataset identity remain unchanged.

    .\xledger.exe generate report wechat:personal --month 2026-12 --lang zh --out-dir reports

### Local jobs

```powershell
.\xledger.exe job add daily --config job.json
.\xledger.exe job run daily --dry-run
.\xledger.exe job run daily
.\xledger.exe job resume daily --dry-run --confirm
.\xledger.exe job resume daily --confirm
.\xledger.exe job list
.\xledger.exe job pause daily
```

Example using a synthetic collector, without external delivery:

```json
{
  "collector": "C:/path/to/xledger-example-collector.exe",
  "source": "sample-file:demo",
  "account_fingerprint": "synthetic-sample-demo",
  "out_dir": "C:/path/to/reports",
  "format": "csv",
  "from": "2026-01-01",
  "to": "2026-01-01",
  "sync_all": true,
  "time": "08:30",
  "send": false
}
```

Use `days` instead of from/to for a rolling report window. Jobs start paused. Explicit activation registers the daily task. Runs use persistent logs, a hidden launcher and the logged-in user's session. Scheduled collection requires verifiable source-account evidence; if WeChat cannot supply that evidence or quiet execution preconditions are not met, collection is blocked or deferred. Recurring delivery requires explicit configuration and authorization for the sender, recipients and scope.

## Extending components

### Collectors

Implement one standalone executable with a `capture` operation, emitting Capture v2 JSON on stdout and progress on stderr. Use a file parser, supported API or source UI. The [minimal synthetic collector](tests/fixtures/SampleCollector.cs) illustrates the contract.

```powershell
.\xledger.exe sync your-collector.exe --all
```

See [Capture v2](protocol/CAPTURE.md) and its [JSON Schema](protocol/capture-v2.schema.json). The core owns initial/incremental synchronization, reconciliation and retry decisions. A collector can support optional range limits and source-account evidence, while remaining independent.

### Generators

Consume the read-only [Dataset v2](protocol/DATASET.md), generate a file, and return a JSON manifest containing dataset_id, generator, version, status, row_count, file, sha256 and warnings.

```powershell
.\xledger.exe dataset wechat:personal --month 2026-12 --out dataset.json
.\xledger-gen-basic.exe --input dataset.json --format csv --out ledger.csv
```

See the [sample generator](tests/fixtures/SampleGenerator.cs) and [plugin registry](tests/fixtures/plugin-registry.json). To register a trusted custom generator, pass `--plugins` to `xledger-output.exe`.

### Delivery adapters

Use the Dataset, verified generated artifacts or user-selected content to produce a target service's payload. Handle account setup, authorization, delivery state and duplicates independently. The [email adapter](delivery/email) is an example. New adapters should verify the external interface, permissions and data coverage.

## Validation

Synthetic regression covers date and missing-field cases, duplicate transactions, independent collectors, generators, local pickup, loopback SMTP/TLS, and temporary Windows scheduled tasks. Live quiet WeChat collection depends on the view, account identity and actual desktop conditions. Real email provider authorization and receipt must be verified for each account.

```powershell
.\tests\run.ps1
.\tests\output.ps1
.\tests\v2-workflow.ps1
.\delivery\email\test.ps1
.\delivery\email\test-upgrade.ps1
.\delivery\email\test-local-smtp.ps1
.\tests\benchmark-output.ps1
```

## License

[MIT](LICENSE)
