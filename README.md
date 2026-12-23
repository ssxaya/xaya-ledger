# Xaya's Ledger

简体中文 | [English](README.en.md)

Xaya's Ledger 是一款基于 C# 与 SQLite 的 Windows 命令行工具，支持个人支付账单的自动采集、核验、存储、文件与报告生成及邮件投递。

## 项目简介

项目源于将个人消费记录接入 AI Agent 的需求。中国大陆不少支付平台的个人账单需要手动导出，定期分析收支时往往要重复操作。Xaya's Ledger 希望简化这一过程，使账单数据能够持续用于自动化分析。

Xaya's Ledger 从微信支付开始，关注的是账单的获取和处理。相比以记录消费、预算和图形界面为主的记账软件，它将本地账本作为可供其他程序调用的底层组件：采集后的数据统一保存在 SQLite 中，需要时可以查询、生成文件或投递。各模块使用公开协议，开发者也可以接入不同国家或地区的支付渠道。

目前微信采集器通过 Windows UI Automation 读取官方记账本中已授权的明细，支持历史记录和增量同步。界面改变时可能需要维护采集器，所以数据来源与账本核心分开，其他来源还可以通过账单导出文件接入。

## 为什么用 CLI？

CLI 便于脚本和 Agent 直接调用，也为其他应用提供统一的操作入口：

- 每个操作有明确的参数、返回结果与退出状态。
- 采集、入库、审计、生成和投递既能分别执行，也能串起来定期运行。
- Agent 可以读取结构化 JSON、CSV 或报告，上层应用也可以自行设计界面。

例如，让 Agent 同步最近七天的账单，检查是否有遗漏，再把 CSV 或报告发送给你。实际数据处理由程序完成，Agent 负责安排步骤和分析结果。


## 分层架构

```text
      支付渠道 / 合法导出文件
                  │
             独立采集器
                  │ Capture v1 (JSON)
                  ▼
        xledger 主程序 · SQLite
           入库 / 审计 / 查询
                  │ Dataset v1 (JSON)
                  ▼
      ┌───────────┴───────────┐
      │                       │
    生成器                  投递器
    TXT / CSV / JSON         邮件正文 / 附件
    XLSX / MD / HTML         发件账户 / SMTP
      └─── 生成物可作为投递输入 ──►
```

| 组件 | 职责 |
| --- | --- |
| `xledger-wechat.exe` | 微信记账本采集，输出 Capture v1 |
| `xledger.exe` | SQLite 账本核心：入库、增量同步、查询、审计、备份、输出 Dataset |
| `xledger-gen-basic.exe` | 轻量 TXT、CSV、JSON 生成 |
| `xledger-gen-document.exe` | XLSX、Markdown 生成 |
| `xledger-gen-report.exe` | HTML 可视化报告 |
| `xledger-output.exe` | 一次读取 Dataset，编排多个生成器及清单 |
| `xledger-mail.exe` | 独立邮件投递、正文与附件编排、发件账户管理 |
| [`protocol/`](protocol/) | Capture v1、Dataset v1 及协议校验 |

**采集器与主程序通过 Capture 协议交换数据；生成器与投递器处于同一层级，使用只读 Dataset 或现成文件。** 数据渠道、输出格式与发送方式可以分别开发和维护。

### 数据完整性

- 日期范围、天数、记录数量或可见历史采集，增量默认重叠 7 天。
- 校验记录顺序、每日收支小计和日期覆盖；保留实际存在的同值重复交易。
- 部分结果及冲突单独暂存，可通过审计和覆盖状态检查。
- 账户、币种、时区独立；金额以最小货币单位整数保存，未知日期不视为零消费。
- 从一次一致性读取生成 Dataset，供多种格式复用；生成结果提供可核验清单。

## 构建

环境：Windows 10/11 x64、.NET Framework 4.8、Windows SQLite (`winsqlite3.dll`)。

```bat
build.cmd
cd dist
```

生成的 EXE 位于 `dist/`。邮件依赖由构建脚本从 NuGet 获取，保存在 `dist/mail-libs/`。默认数据库为 `dist/data/ledger.sqlite`，可使用 `--db` 选择账本文件。

## 使用

打开电脑版微信的微信支付 → 我的账单 → 记账统计，进入最新月份的全部明细。

### 初始化

在 dist 目录执行，指定账户标签 `--source`，选择以下一种范围：

```powershell
.\xledger.exe init --provider wechat --source my-wallet --days 30
.\xledger.exe init --provider wechat --source my-wallet --from 2026-01-01 --to 2026-01-31
.\xledger.exe init --provider wechat --source my-wallet --count 2000
.\xledger.exe init --provider wechat --source my-wallet --all
```

### 日常同步与审计

```powershell
.\xledger.exe sync --provider wechat --source my-wallet
.\xledger.exe sync --provider wechat --source my-wallet --quiet
.\xledger.exe audit --provider wechat --source my-wallet --month 2026-01
```

默认重叠 7 天，可用 `--overlap-days` 调整。静默模式需要微信记账本明细窗口已打开、未最小化并处于后台；可用 `xledger-wechat.exe doctor` 检查条件。

### 独立采集与入库

在 CMD 中执行：

```bat
xledger-wechat.exe capture --source my-wallet --days 7 > capture.json
xledger.exe ingest --file capture.json
```

### 账本管理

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

多个来源时使用 `--provider` 和 `--source` 选择账户。CSV 导出带有日期覆盖信息。

## 生成账单

```powershell
.\xledger-output.exe generate --provider wechat --source my-wallet --month 2026-12 --formats txt,csv,json,xlsx,md,report --out-dir exports
```

支持 `--all-sources`、`--from` / `--to`、`--month`、`--category`、`--db`。每次生成唯一批次，包含 Dataset、输出文件和 manifest.json。Excel 包含交易、分类、日汇总、覆盖信息与原生图表；HTML 报告可离线查看。

也可直接调用单个生成器：

```powershell
.\xledger.exe dataset --provider wechat --source my-wallet --month 2026-12 --out dataset.json
.\xledger-gen-basic.exe --input dataset.json --format csv --out ledger.csv
.\xledger-gen-document.exe --input dataset.json --format xlsx --out ledger.xlsx
.\xledger-gen-report.exe --input dataset.json --format html --out ledger.html
```

## 邮件投递

首次配置发件邮箱：

```powershell
.\xledger-mail.exe setup
```

日常发送（以账单 CSV 为例）：

```powershell
# CSV 内容作为正文
.\xledger-mail.exe send --to recipient@example.invalid --text-file ledger.csv
# CSV 作为附件
.\xledger-mail.exe send --to recipient@example.invalid --attach ledger.csv
# 从 Dataset 生成邮件兼容的 HTML 表格
.\xledger-mail.exe send --to recipient@example.invalid --input dataset.json --body html
```

提供 Gmail、Outlook/Hotmail、QQ、163 及自定义 SMTP 配置预设，支持多发件账户、默认收件人及预览。OAuth2 使用已注册的应用客户端，账号凭据由 Windows 当前用户 DPAPI 保护。详细配置与自动化授权见[投递器使用说明](delivery/email/README.md)。


## 如何扩展

各组件可以用你熟悉的语言编写，按协议接收和输出数据。下面的示例在仓库根目录运行，使用合成账单。

### 1. 制作采集器

采集器负责从一个来源取出交易记录，并转换成 Capture v1 JSON。可以从官方导出的账单文件开始写一个采集器。

1. 选择独立的 `provider` 与账户标识 `source_id`。
2. 将交易转换为协议字段：日期、时间、商户、分类、金额、币种、方向和来源顺序；记录采集范围、已核验/部分/未知日期、每日收支总额及停止原因。
3. 实现 CLI，stdout 输出单个 UTF-8 JSON，stderr 输出进度与诊断；按照状态返回退出码。
4. 将采集结果交给 `xledger ingest`，通过查询及审计验证。

先用现有合成数据体验协议入库：

```powershell
.\dist\xledger.exe ingest --file tests\fixtures\example-bank.json --db dist\example.sqlite
.\dist\xledger.exe audit --provider example-bank --source sample --from 2026-01-01 --to 2026-01-01 --db dist\example.sqlite
.\dist\xledger.exe query --provider example-bank --source sample --from 2026-01-01 --to 2026-01-01 --db dist\example.sqlite --json
```

如需接入主程序的 init/sync，将实现相同调用约定的采集器命名为 `xledger-<provider>.exe`，放在主程序旁边。例如 `xledger-example-bank.exe capture --source sample --from 2026-01-01 --to 2026-01-01`；实现日期、数量、可见历史以及适用的静默选项后，即可通过 `--provider example-bank` 调用。采集器只输出数据快照，主程序统一入库与核验。

参考：[Capture v1 JSON Schema](protocol/capture-v1.schema.json) · [合成账单示例](tests/fixtures/example-bank.json) · [微信采集器源码](providers/wechat/)。

### 2. 制作生成器

生成器读取 Dataset，按给定路径写出文件，并返回 JSON 清单。可以用所需的文本模板、表格库或报告渲染器。

接口约定：

```text
xledger-gen-<name>.exe --input dataset.json --format <name> --out FILE
```

清单包含 dataset_id、generator、version、status、row_count、file、sha256、warnings。写出完整文件后再返回结果，保留数据覆盖状态。

仓库提供一个独立生成器示例 [SampleGenerator.cs](tests/fixtures/SampleGenerator.cs)，可直接编译和调用：

```powershell
.\dist\xledger.exe dataset --provider example-bank --source sample --from 2026-01-01 --to 2026-01-01 --db dist\example.sqlite --out dist\sample-dataset.json
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /r:System.Web.Extensions.dll /out:dist\xledger-gen-sample.exe tests\fixtures\SampleGenerator.cs output\common\OutputData.cs
.\dist\xledger-gen-sample.exe --input dist\sample-dataset.json --format sample --out dist\ledger.sample
```

生成器可单独使用，也可在本地 JSON 注册表中声明 format、executable、extension，然后通过 `xledger-output --plugins` 参与批量生成：

```powershell
.\dist\xledger-output.exe generate --input dist\sample-dataset.json --formats txt,sample --plugins tests\fixtures\plugin-registry.json --out-dir dist\example-exports
```

参考：[Dataset v1 与生成器插件协议](protocol/DATASET.md) · [插件注册示例](tests/fixtures/plugin-registry.json)。

### 3. 制作投递器

投递器把 Dataset 或生成好的文件发送出去。新增邮件服务时，可以在现有投递器里添加适配；其他渠道可以单独写一个 CLI。

- 输入：Dataset、正文或附件文件，以及明确的目标和发送参数。
- 输出：可判定的发送状态、失败原因、必要的去重标识。
- 始终保留源数据和覆盖状态，凭据单独存储；处理验证失败、重复发送和结果不确定的情况。
- 邮件适配参考 [Transport.cs](delivery/email/Transport.cs) 中的 `IMailProvider`、[Accounts.cs](delivery/email/Accounts.cs) 的账户配置与 [Program.cs](delivery/email/Program.cs) 的正文及投递流程。现有邮件适配通过程序内部实现。

用 pickup 模式测试邮件编排与投递结果，不需要真实账户：

```powershell
$env:XLEDGER_MAIL_HOME = "$PWD\dist\example-mail"
.\dist\xledger-mail.exe setup --provider pickup --email sender@example.invalid --alias fixture --to recipient@example.invalid --pickup-directory "$PWD\dist\example-mail\pickup"
.\dist\xledger-mail.exe send --account fixture --input dist\sample-dataset.json --body html --confirm
Remove-Item Env:XLEDGER_MAIL_HOME
```

pickup 将邮件写到本地目录。本地模拟通过后，再使用获授权的实际账号测试投递。

## 协议与退出状态

| 协议 | 用途 |
| --- | --- |
| [Capture v1](protocol/capture-v1.schema.json) | 采集器向账本核心交付账单快照与覆盖信息 |
| [Dataset v1](protocol/dataset-v1.schema.json) | 核心向生成器或投递器提供可核验的只读数据集 |

采集、入库与生成命令使用以下常见退出状态；各组件的特殊状态见其文档。

| 退出码 | 状态 |
| --- | --- |
| `0` | 成功、已核验 |
| `2` | 等待或失败 |
| `3` | 部分结果、冲突或不确定状态 |

## 测试

```powershell
.\dist\xledger.exe self-test
.\dist\xledger-wechat.exe self-test
.\dist\xledger.exe benchmark --rows 2000
```

在仓库根目录运行 `tests/run.ps1`、`tests/output.ps1` 执行 CLI 与输出集成测试；`delivery/email/test.ps1`、`delivery/email/test-upgrade.ps1`、`delivery/email/test-local-smtp.ps1` 验证邮件流程及本地 TLS SMTP；`tests/benchmark-output.ps1` 进行输出性能测试。

## License

[MIT](LICENSE)
