# Xaya's Ledger

[简体中文](README.md) | English

Xaya's Ledger is a Windows command-line tool built with C# and SQLite for collecting, verifying, and storing personal payment records, generating files and reports, and delivering them by email.

## About the project

The project began with the need to make personal spending records available to AI agents. Many payment services in mainland China require a manual export of transaction records, making recurring analysis cumbersome. Xaya's Ledger aims to simplify this process so transaction data can be used in automated workflows.

Xaya's Ledger starts with WeChat Pay and focuses on collecting and processing transaction records. While bookkeeping apps often focus on recording expenses, budgets, and graphical interfaces, this project provides a local ledger that other programs can use as a software component. Collected data is stored in SQLite and can be queried, exported, or delivered as needed. The components use open data protocols, so developers can write adapters for payment services in other countries and regions as well.

The WeChat collector currently reads the authorized transaction details in the official bookkeeping interface through Windows UI Automation. It supports historical collection and incremental sync. Changes to the interface may require collector maintenance, which is why source adapters are separate from the ledger core. Exported transaction files from other sources can also be adapted to the common protocol.

## Why a CLI?

The command-line interface gives scripts, agents, and other applications a common way to invoke the tool:

- Each operation has explicit arguments, results, and exit statuses.
- Collection, ingestion, audit, generation, and delivery can run independently or as part of a recurring workflow.
- Agents can read structured JSON, CSV, or reports, and applications can supply their own interfaces.

For example, an agent can sync the past seven days, check the ledger for missing records, and send you a CSV or report. The program handles the transaction data; the agent organizes the steps and analyzes the results.


## Layered architecture

```text
     Payment providers / Exported files
                    │
              Independent collectors
                    │ Capture v1 (JSON)
                    ▼
             xledger core · SQLite
            Ingest / Audit / Query
                    │ Dataset v1 (JSON)
            ┌───────┴────────┐
            ▼                ▼
        Generators        Delivery
    TXT / CSV / JSON      Email body / attachments
    XLSX / MD / HTML      Accounts / SMTP
            └── Generated files can feed delivery ──►
```

| Component | Responsibility |
| --- | --- |
| `xledger-wechat.exe` | WeChat bookkeeping collector; emits Capture v1 |
| `xledger.exe` | SQLite ledger core: ingestion, incremental sync, queries, audit, backup, and Dataset export |
| `xledger-gen-basic.exe` | Lightweight TXT, CSV, and JSON generation |
| `xledger-gen-document.exe` | XLSX and Markdown generation |
| `xledger-gen-report.exe` | Visual HTML reports |
| `xledger-output.exe` | Orchestrates multiple generators from one Dataset and produces a manifest |
| `xledger-mail.exe` | Independent email delivery, message composition, attachments, and sender-account management |
| [`protocol/`](protocol/) | Capture v1, Dataset v1, and validation |

**Collectors exchange data with the ledger core through the Capture protocol. Generators and delivery tools are peers at the same layer, consuming a read-only Dataset or existing files.** Data sources, output formats, and delivery methods can be developed and maintained independently.

### Data integrity

- Collect a date range, number of days, number of transactions, or visible history; incremental synchronization overlaps seven days by default.
- Verify transaction ordering, daily income and expense totals, and date coverage. Preserve distinct transactions that share identical values.
- Stage partial results and conflicts separately, with audit and coverage information.
- Keep accounts, currencies, and time zones separate. Amounts are integers in minor currency units; unknown days are distinct from zero-spending days.
- Produce a Dataset from a consistent read transaction and reuse it across output formats; generated files include verifiable manifests.

## Build

Requirements: Windows 10/11 x64, .NET Framework 4.8, and Windows SQLite (`winsqlite3.dll`).

```bat
build.cmd
cd dist
```

Executables are placed in `dist/`. The build script retrieves email dependencies from NuGet into `dist/mail-libs/`. The default database is `dist/data/ledger.sqlite`; specify another ledger with `--db`.

## Usage

Open WeChat on Windows, then navigate to WeChat Pay → My Bills → bookkeeping statistics, and open the latest month's unfiltered transaction details.

### Initialize a ledger

From the dist directory, specify an account label using `--source` and choose one of the following ranges:

```powershell
.\xledger.exe init --provider wechat --source my-wallet --days 30
.\xledger.exe init --provider wechat --source my-wallet --from 2026-01-01 --to 2026-01-31
.\xledger.exe init --provider wechat --source my-wallet --count 2000
.\xledger.exe init --provider wechat --source my-wallet --all
```

### Daily synchronization and auditing

```powershell
.\xledger.exe sync --provider wechat --source my-wallet
.\xledger.exe sync --provider wechat --source my-wallet --quiet
.\xledger.exe audit --provider wechat --source my-wallet --month 2026-01
```

The default overlap is seven days; adjust it using `--overlap-days`. Quiet mode requires the WeChat bookkeeping detail window to remain open, non-minimized, and in the background. Run `xledger-wechat.exe doctor` to check the conditions.

### Independent collection and ingestion

Run in Command Prompt:

```bat
xledger-wechat.exe capture --source my-wallet --days 7 > capture.json
xledger.exe ingest --file capture.json
```

### Manage the ledger

```powershell
.\xledger.exe status
.\xledger.exe query --month 2026-01 --json
.\xledger.exe summary --month 2026-01 --json
.\xledger.exe audit --month 2026-01
.\xledger.exe export --format csv --month 2026-01
.\xledger.exe staged
.\xledger.exe resolve --staging-id ID --confirm
.\xledger.exe backup --out backup.sqlite
.\xledger.exe restore --db backup.sqlite --out restored.sqlite
```

For multiple sources, select an account using `--provider` and `--source`. CSV exports include date coverage information.

## Generate transaction files and reports

```powershell
.\xledger-output.exe generate --provider wechat --source my-wallet --month 2026-12 --formats txt,csv,json,xlsx,md,report --out-dir exports
```

Supports `--all-sources`, `--from` / `--to`, `--month`, `--category`, and `--db`. Each run creates a unique batch containing the Dataset, generated files, and manifest.json. Excel workbooks contain transactions, category and daily summaries, coverage information, and a native chart; HTML reports can be viewed offline.

Individual generators can also be called directly:

```powershell
.\xledger.exe dataset --provider wechat --source my-wallet --month 2026-12 --out dataset.json
.\xledger-gen-basic.exe --input dataset.json --format csv --out ledger.csv
.\xledger-gen-document.exe --input dataset.json --format xlsx --out ledger.xlsx
.\xledger-gen-report.exe --input dataset.json --format html --out ledger.html
```

## Email delivery

Configure a sender account:

```powershell
.\xledger-mail.exe setup
```

Send data (using a transaction CSV as an example):

```powershell
# CSV content as the message body
.\xledger-mail.exe send --to recipient@example.invalid --text-file ledger.csv
# CSV as an attachment
.\xledger-mail.exe send --to recipient@example.invalid --attach ledger.csv
# Create an email-compatible HTML table from a dataset
.\xledger-mail.exe send --to recipient@example.invalid --input dataset.json --body html
```

Sender presets include Gmail, Outlook/Hotmail, QQ Mail, 163 Mail, and custom SMTP. Multiple sender accounts, default recipients, and preview are supported. OAuth2 uses a registered application client, and credentials are protected with Windows current-user DPAPI. See the [mail delivery guide](delivery/email/README.md) for configuration and authorized automation.

## Extend the project

Write components in whichever language you prefer, using the shared protocol for input and output. Run the examples below from the repository root; they use synthetic records.

### 1. Build a collector

A collector reads transactions from a source and converts them to Capture v1 JSON. An official transaction export is a good starting point for your own collector.

1. Choose a unique `provider` and an account identifier (`source_id`).
2. Convert transaction data into the protocol fields: date, time, merchant, category, amount, currency, direction, and source ordering. Include requested and observed ranges, verified/partial/unknown dates, daily totals, and the stop reason.
3. Implement a CLI that emits a single UTF-8 JSON response on stdout and progress and diagnostics on stderr. Return the appropriate exit status.
4. Pass the result to `xledger ingest` and verify it through queries and audit.

Try ingesting the included synthetic fixture:

```powershell
.\dist\xledger.exe ingest --file tests\fixtures\example-bank.json --db dist\example.sqlite
.\dist\xledger.exe audit --provider example-bank --source sample --from 2026-01-01 --to 2026-01-01 --db dist\example.sqlite
.\dist\xledger.exe query --provider example-bank --source sample --from 2026-01-01 --to 2026-01-01 --db dist\example.sqlite --json
```

To integrate with the core's init/sync commands, name an executable that implements the same invocation contract `xledger-<provider>.exe` and place it next to the core. For example, `xledger-example-bank.exe capture --source sample --from 2026-01-01 --to 2026-01-01`. Once supported date, count, visible-history, and applicable quiet options are implemented, invoke it with `--provider example-bank`. The collector returns a snapshot, and the core handles ingestion and verification.

References: [Capture v1 JSON Schema](protocol/capture-v1.schema.json) · [Synthetic transaction fixture](tests/fixtures/example-bank.json) · [WeChat collector source](providers/wechat/).

### 2. Build a generator

A generator reads a Dataset, writes a file at the requested path, and returns a JSON manifest. Use whatever text template, spreadsheet library, or report renderer fits the format.

Invocation contract:

```text
xledger-gen-<name>.exe --input dataset.json --format <name> --out FILE
```

The manifest includes dataset_id, generator, version, status, row_count, file, sha256, and warnings. Return only after the complete file is written and preserve coverage information.

The repository includes an independent generator example, [SampleGenerator.cs](tests/fixtures/SampleGenerator.cs), that can be compiled and invoked directly:

```powershell
.\dist\xledger.exe dataset --provider example-bank --source sample --from 2026-01-01 --to 2026-01-01 --db dist\example.sqlite --out dist\sample-dataset.json
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /r:System.Web.Extensions.dll /out:dist\xledger-gen-sample.exe tests\fixtures\SampleGenerator.cs output\common\OutputData.cs
.\dist\xledger-gen-sample.exe --input dist\sample-dataset.json --format sample --out dist\ledger.sample
```

Generators can run independently or participate in batch generation by declaring format, executable, and extension in a local JSON registry and passing it to `xledger-output generate --plugins`:

```powershell
.\dist\xledger-output.exe generate --input dist\sample-dataset.json --formats txt,sample --plugins tests\fixtures\plugin-registry.json --out-dir dist\example-exports
```

References: [Dataset v1 and generator plugin contract](protocol/DATASET.md) · [Example plugin registry](tests/fixtures/plugin-registry.json).

### 3. Build a delivery tool

A delivery tool sends a Dataset or generated files to a destination. Add another email service by writing an adapter in the mail tool, or write a separate CLI for a different delivery channel.

- Input: Dataset, body or attachment files, and explicit destination and delivery options.
- Output: a machine-readable delivery state, failure reason, and a deduplication identifier where appropriate.
- Preserve source data and coverage information; store credentials separately and account for validation failures, duplicate attempts, and uncertain delivery outcomes.
- For the mail adapter, see `IMailProvider` in [Transport.cs](delivery/email/Transport.cs), account configuration in [Accounts.cs](delivery/email/Accounts.cs), and composition and delivery in [Program.cs](delivery/email/Program.cs). Existing mail adapters are implemented within the program.

Test composition and delivery using local pickup mode without a real email account:

```powershell
$env:XLEDGER_MAIL_HOME = "$PWD\dist\example-mail"
.\dist\xledger-mail.exe setup --provider pickup --email sender@example.invalid --alias fixture --to recipient@example.invalid --pickup-directory "$PWD\dist\example-mail\pickup"
.\dist\xledger-mail.exe send --account fixture --input dist\sample-dataset.json --body html --confirm
Remove-Item Env:XLEDGER_MAIL_HOME
```

Pickup mode writes the message to a local directory. Once the local test passes, verify delivery using an authorized account.

## Protocols and exit codes

| Protocol | Purpose |
| --- | --- |
| [Capture v1](protocol/capture-v1.schema.json) | Collectors deliver transaction snapshots and date coverage to the ledger core |
| [Dataset v1](protocol/dataset-v1.schema.json) | The core provides a verifiable read-only snapshot for generators or delivery tools |

Collection, ingestion, and generation commands use the following common exit statuses; see individual component documentation for additional cases.

| Exit code | Status |
| --- | --- |
| `0` | Success / verified |
| `2` | Deferred or failed |
| `3` | Partial, conflicting, or uncertain result |

## Tests

```powershell
.\dist\xledger.exe self-test
.\dist\xledger-wechat.exe self-test
.\dist\xledger.exe benchmark --rows 2000
```

From the repository root, run `tests/run.ps1` and `tests/output.ps1` for CLI and output integration tests; `delivery/email/test.ps1`, `delivery/email/test-upgrade.ps1`, and `delivery/email/test-local-smtp.ps1` for mail workflows and local TLS SMTP; and `tests/benchmark-output.ps1` for output benchmarks.

## License

[MIT](LICENSE)
