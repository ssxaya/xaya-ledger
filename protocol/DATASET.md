# Dataset v1 & output plugins

The ledger core exports a read-only, versioned UTF-8 JSON snapshot:

    xledger dataset --provider wechat --source my-wallet --month 2026-12 --out dataset.json
    xledger dataset --all-sources --from 2026-01-01 --to 2026-01-31 --out dataset.json

Add --category to select a category. See [dataset-v1.schema.json](dataset-v1.schema.json).
One SQLite read transaction collects current verified snapshots and reconciles their row counts, hashes and income/expense totals. Source account and currency remain separate; missing days are not zero.
The snapshot contains coverage, source identity, range, filters, rows, aggregates and warnings. Dataset identity excludes generated_at and aggregates (which are independently computed and checked); it hashes the explicit ordered JSON arrays in OutputData.DatasetId. Treat dataset_id as opaque when writing a non-C# renderer. Monetary values are signed integers in currency minor units; income is positive and expense negative. Aggregate expense is positive, and net is income minus expense. Transfers and unknown direction are separate signed totals.

## Generator interface

A trusted local component receives:

    xledger-gen-NAME.exe --input dataset.json --format NAME --out FILE

UTF-8 stdout contains one JSON manifest with dataset_id, generator, version, status, row_count, file, sha256 and warnings. Exit 0 for verified, 3 for partial coverage, 2 for failure. Use stderr for progress. The output path is supplied by the caller, and existing paths are not overwritten. Do not change Dataset or source database. Atomically produce complete files; for multi-file formats declare sidecars in your own docs.

An example independent generator uses the shared DTO/validator:

    C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:exe /platform:x64 /r:System.Web.Extensions.dll /out:dist\xledger-gen-sample.exe tests\fixtures\SampleGenerator.cs output\common\OutputData.cs

Register the example in a local JSON file using [plugin-registry.json](../tests/fixtures/plugin-registry.json):

    dist\xledger-output.exe generate --input dataset.json --formats txt,sample --plugins tests\fixtures\plugin-registry.json --out-dir exports

Registry fields: format, executable, extension. Custom format and extension must be unique. Executable must be a named xledger-gen-*.exe installed beside the output orchestrator; no shell commands or arbitrary paths. Register only trusted programs. Generators can also be called independently with a valid Dataset. A failed generator does not stop other selected formats.

## Limits

Maximum Dataset size 32 MiB, 100,000 rows, 1,000 sources, and 40,000 calendar days. For large histories split the date range. The core exposes verified current records; partial and conflicting data are represented as coverage metadata, not merged as verified rows. Report generation does not change the ledger.

## Tests

    powershell -ExecutionPolicy Bypass -File tests/output.ps1
    powershell -ExecutionPolicy Bypass -File delivery/email/test.ps1
    powershell -ExecutionPolicy Bypass -File tests/benchmark-output.ps1

All regression test fixtures are synthetic; generated test artifacts are in ignored test-private folders.
