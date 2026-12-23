# Xaya's Ledger

简体中文 | [English](README.en.md)

Xaya's Ledger 是一款面向 Windows 的本地账单数据工具，基于 C# 与 SQLite，采用独立采集器、账本核心、生成器和投递器的分层架构。

## 项目简介

项目起源于个人支付账单接入 Agent 工作流的需要：中国大陆不少支付平台的个人账单依赖手动导出。相比侧重预算、手工记账或图形界面的记账软件，Xaya's Ledger 更关注从数据来源到可核验流水的自动化处理，将本地账本作为其他程序和 Agent 可调用的底层组件。

各组件使用公开、版本化的数据协议。微信支付是目前的实际来源适配器，第三方开发者可接入其他国家或地区的支付渠道、CSV 文件或支持的 API。

## 架构

```text
           独立采集器 EXE
                  │ Capture v2 (JSON)
                  ▼
        xledger · SQLite 主体
  采集调度 / 原始观察 / 匹配 / 核验 / 入库
                  │ Dataset v2 (JSON)
                  ▼
        ┌─────────┴──────────┐
        │                    │
     生成器                 投递器
     TXT/CSV/JSON           邮件正文/附件
     XLSX/MD/HTML            发件账户/SMTP
```

- **采集器**负责准确获取并描述来源数据；范围优化及来源特定核验由各适配器自行实现。
- **主体**负责首次与日常同步、重复记录匹配、补采、冲突管理、原始观察记录和正式账本；将历史覆盖与最近核验状态分开。
- **生成器与投递器**处于同一层，各自消费只读数据集或经过核验的文件。
- **任务执行器**把同步、核验、生成、投递串联，并通过 Windows 任务计划程序定时触发。

完整性优先于效率及功能。无法确定年份的记录、未确认的覆盖和冲突会保留为待核验数据，而不是凭空补值或无声删除。同值交易按次数保留。

## 为什么使用 CLI？

CLI 允许脚本和 Agent 通过相同命令操作账本，读取结构化结果及退出状态，再由上层应用自行决定交互形式。采集器直接以可执行文件作为参数传入，可独立开发与替换。

## 构建

在 Windows PowerShell 中进入仓库目录：

```powershell
.\build.cmd
cd dist
.\xledger.exe help
```

构建使用 Windows .NET Framework 4.8 编译器与系统 SQLite；邮件模块构建脚本拉取经版本和 SHA-256 固定的 MailKit 依赖。

## 快速开始

在电脑版微信打开：微信支付 → 我的账单 → 记账统计 → 明细，保持为未筛选的官方账单列表。

```powershell
.\xledger.exe doctor xledger-wechat.exe
.\xledger.exe sync xledger-wechat.exe --source wechat:personal --days 7
.\xledger.exe sync xledger-wechat.exe --source wechat:personal
.\xledger.exe query wechat:personal --days 7
.\xledger.exe audit wechat:personal --days 7
.\xledger.exe conflicts list wechat:personal
```

首次同步指定日期、数量或全量，后续同步可复用绑定的采集器和账户。用 `--max-read` 设置独立保守的读取安全预算；微信在此模式下按潜在记录文本控件计数，并在日期边界不明确或预算不足时停止。实际读取与输出条数不是一回事。

只获取原始采集文件或独立入库：

```powershell
.\xledger.exe capture xledger-wechat.exe --source wechat:personal --days 7 --out capture.json
.\xledger.exe ingest capture.json
```

退出状态：0 为核验成功，2 为失败或等待，3 为部分结果或冲突。查询和审计区分已核验流水、历史覆盖、最新同步状态与未归账观察。部分记录不能自动认定为全部账单。

### 生成与投递

```powershell
.\xledger.exe generate csv wechat:personal --month 2026-12 --out bills.csv
.\xledger.exe generate txt,csv,json,xlsx,md,report wechat:personal --month 2026-12 --out-dir reports
.\xledger.exe setup email
.\xledger.exe deliver email wechat:personal --month 2026-12 --format csv --to recipient@example.invalid
.\xledger.exe deliver email wechat:personal --from 2026-12-01 --until 2026-12-07 --format txt --as body --to recipient@example.invalid
```

`--to` 在邮件命令中表示收件人，日期结束使用 `--until`。生成与投递不隐式触发新采集。批次使用同一冻结 Dataset，包含 manifest、产物的 SHA-256 与覆盖证据。发送前确认发件账户、收件人、内容和附件；默认阻止不完整账单外发。邮箱配置支持 Gmail、Outlook、QQ、163、自定义 SMTP 与本地 pickup，凭据由 Windows 当前用户保护。

HTML 可视化报告默认英文，中文使用 `--lang zh`；指定 `--lang en` 切回英文。日期和金额保持一致。

    .\xledger.exe generate report wechat:personal --month 2026-12 --lang zh --out-dir reports

### 本地任务

```powershell
.\xledger.exe job add daily --config job.json
.\xledger.exe job run daily --dry-run
.\xledger.exe job run daily
.\xledger.exe job resume daily --dry-run --confirm
.\xledger.exe job resume daily --confirm
.\xledger.exe job list
.\xledger.exe job pause daily
```

配置示例（合成采集器，禁止真实投递）：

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

相对范围可使用 `days` 替换 from/to。任务创建后暂停，确认后注册 Windows 每日任务；支持保持已登录用户会话、隐藏启动、持久日志和任务互斥。自动采集要求采集器提供可核验的来源账户标识；若微信当前界面无法提供稳定的账户证据或后台条件不足，任务将阻止或延期采集。自动发送需在配置中明确授权发件账户、收件人及范围。

## 扩展组件

### 采集器

开发独立 EXE，提供 `capture` 命令，stdout 返回 Capture v2 JSON，stderr 输出进度。读取文件、调用合法 API 或操作来源界面均可。最小合成示例：[SampleCollector.cs](tests/fixtures/SampleCollector.cs)。

将生成的 EXE 作为参数：

```powershell
.\xledger.exe sync your-collector.exe --all
```

协议详见 [Capture v2](protocol/CAPTURE.md) 和 [JSON Schema](protocol/capture-v2.schema.json)。采集器无需实现独立增量、数据库、位置寻找或冲突算法；支持范围和来源身份核验能力时返回实际证据。

### 生成器

以只读 [Dataset v2](protocol/DATASET.md) 为输入，按格式生成文件并返回包含 dataset_id、generator、version、status、row_count、file、sha256、warnings 的 JSON manifest。独立运行示例：

```powershell
.\xledger.exe dataset wechat:personal --month 2026-12 --out dataset.json
.\xledger-gen-basic.exe --input dataset.json --format csv --out ledger.csv
```

参考 [SampleGenerator.cs](tests/fixtures/SampleGenerator.cs) 与 [插件注册示例](tests/fixtures/plugin-registry.json)。以统一编排入口执行第三方已信任生成器，可提供 `--plugins` 注册表给 `xledger-output.exe`。

### 投递器

投递器可将 Dataset 汇总、经过校验的生成文件或用户指定正文转为目标服务支持的格式，独立管理账户、授权、送达状态和去重。邮件参考 [delivery/email](delivery/email)。外部服务适配器应验证目标接口与权限，保留来源及覆盖状态。

## 当前验证

合成回归覆盖：日期及未知字段、重复数据与冲突、独立采集器、生成器、模拟邮件、TLS 本机回环、Windows 临时合成计划任务。真实微信静默采集依赖实际界面和账户条件；遇到不满足的条件会延期。真实邮箱服务商的账户授权与收件需分别验收。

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
