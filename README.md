# Xaya's Ledger

面向 Windows 的轻量级本地个人账本，使用 C#、SQLite 和独立数据采集器。

## 功能

- 微信记账本采集：支持按日期、天数、记录数量及可见历史采集。
- 增量同步：默认重叠 7 天，补齐已知日期缺口，保留重复同值交易。
- 数据管理：JSON 入库、账单查询、分类汇总、审计、CSV/JSON 导出、备份与恢复。
- 完整性核验：校验记录顺序、每日收支小计与覆盖范围，暂存部分结果及冲突。
- 静默采集：提供后台模式及隐藏启动脚本。

## 架构

| 组件 | 职责 |
| --- | --- |
| `xledger.exe` | SQLite 账本核心，负责入库、同步、查询和管理 |
| `xledger-wechat.exe` | 微信记账本采集，输出 UTF-8 JSON |
| [`protocol/`](protocol/) | 通用采集协议及校验器 |

## 构建

环境：Windows 10/11 x64、.NET Framework 4.8、Windows SQLite (`winsqlite3.dll`)。

```bat
build.cmd
cd dist
```

生成的 EXE 位于 `dist/`。邮件依赖在构建时从 NuGet 下载至独立目录 `dist/mail-libs/`。默认数据库为 `dist/data/ledger.sqlite`，使用 `--db` 指定其他数据库路径。

## 使用

打开电脑版微信的微信支付 → 我的账单 → 记账统计，进入最新月份的全部明细。

### 初始化

指定账户标签 `--source`，选择以下一种范围：

```powershell
# 最近 30 天
.\xledger.exe init --provider wechat --source my-wallet --days 30
# 指定日期
.\xledger.exe init --provider wechat --source my-wallet --from 2026-01-01 --to 2026-01-31
# 指定数量
.\xledger.exe init --provider wechat --source my-wallet --count 2000
# 可见历史
.\xledger.exe init --provider wechat --source my-wallet --all
```

### 日常同步

```powershell
.\xledger.exe sync --provider wechat --source my-wallet
.\xledger.exe sync --provider wechat --source my-wallet --quiet
```

使用 `--overlap-days` 调整重叠天数。静默模式要求记账本明细窗口已打开、未最小化并处于后台。运行 `xledger-wechat.exe doctor` 检查条件。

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

多个来源时，使用 `--provider` 和 `--source` 选择账户。CSV 导出附带日期覆盖信息，部分日期和冲突快照在 `staged` 中查看。

## 账本输出

输出程序一次读取账本数据集，独立生成文本、数据文件、结构化文档和可视化报告。

| 程序 | 输出 |
| --- | --- |
| xledger-output | 生成任务编排与清单 |
| xledger-gen-basic | TXT、CSV、JSON |
| xledger-gen-document | XLSX、Markdown |
| xledger-gen-report | HTML 可视化报告 |
| xledger-mail | 独立邮件投递、发件账户配置（兼容 xledger-deliver-mail） |

在 dist 目录执行：

    .\xledger-output.exe generate --provider wechat --source my-wallet --month 2026-12 --formats txt,csv,json,xlsx,md,report --out-dir exports

支持 --all-sources、--from / --to、--month、--category、--db。输出目录中每次生成唯一批次，包含 Dataset、生成文件和 manifest.json。Excel 包含明细、分类、日汇总、覆盖信息与原生图表；HTML 报告可离线查看。

### 独立生成

    .\xledger.exe dataset --provider wechat --source my-wallet --month 2026-12 --out dataset.json
    .\xledger-gen-basic.exe --input dataset.json --format csv --out ledger.csv
    .\xledger-gen-document.exe --input dataset.json --format xlsx --out ledger.xlsx
    .\xledger-gen-report.exe --input dataset.json --format html --out ledger.html

### 邮件投递

邮件投递器与生成器并列，支持直接发送文件内容、附件或 Dataset 邮件表格；配置多个发件账户、默认发件与收件人。

首次配置：

```powershell
.\xledger-mail.exe setup
```

日常发送：

```powershell
# CSV 作为正文
.\xledger-mail.exe send --to recipient@example.invalid --text-file ledger.csv
# CSV 作为附件
.\xledger-mail.exe send --to recipient@example.invalid --attach ledger.csv
# HTML 邮件表格
.\xledger-mail.exe send --to recipient@example.invalid --input dataset.json --body html
```

提供 Gmail、Outlook/Hotmail、QQ、163 和自定义 SMTP 配置预设。发件授权按所选邮箱配置，凭据以 Windows 当前用户 DPAPI 保护。账户管理、邮件草稿、预览、真实邮箱授权及自动化配置详见[投递器使用说明](delivery/email/README.md)。


### 扩展

[Dataset v1 及插件接口](protocol/DATASET.md) 定义只读快照、生成器约定、注册方式及合成示例。可独立编译其他生成器，并通过 --plugins 注册。


## 数据协议

采集器通过 [Capture v1](protocol/capture-v1.schema.json) 交换数据。每个来源账户具有独立币种、时区与覆盖范围；金额以最小货币单位整数记录。协议示例见 [`example-bank.json`](tests/fixtures/example-bank.json)。

| 退出码 | 状态 |
| --- | --- |
| `0` | 已核验 |
| `2` | 等待或失败 |
| `3` | 部分结果或冲突 |

## 测试

```powershell
.\xledger.exe self-test
.\xledger-wechat.exe self-test
.\xledger.exe benchmark --rows 2000
```

在仓库根目录运行 `tests/run.ps1`、`tests/output.ps1`、`delivery/email/test.ps1` 执行 CLI 集成及邮件模拟测试。运行 `delivery/email/test-upgrade.ps1`、`delivery/email/test-local-smtp.ps1` 验证新账户流程与本地 TLS SMTP。运行 `tests/benchmark-output.ps1` 进行输出性能测试。

## License

[MIT](LICENSE)
