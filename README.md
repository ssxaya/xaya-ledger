# Xaya's Ledger · xledger

一个轻量、离线优先的 Windows 个人账本。完整性优先，其次效率，再次功能。不依赖 AI、Agent 或网络服务。

当前版本：v0.4.0。许可证：MIT。

## 架构

- **xledger.exe**：通用 SQLite 账本核心。接受版本化采集协议文件、入库、查询、审计、汇总、备份、恢复；不依赖微信、UI Automation 或其它采集器。
- **xledger-wechat.exe**：独立的微信采集器。通过 Windows UI Automation 读取用户已经打开、登录并同步好的官方微信记账本小程序，输出 JSON；不访问 SQLite。
- **protocol/**：通用 JSON v1 协议和核心校验器。未来支付宝、银行、CSV 等数据源均可以独立实现适配器。当前仅实现微信；第二数据源是合成测试，不是实际银行接入。

## 构建

Windows 10/11 x64（需要 Windows 自带 winsqlite3.dll 和 .NET Framework 4.x 编译器、UI Automation）。无需下载运行库或安装 Python/Node。运行：

    build.cmd

编译产物在 dist。可以把 xledger.exe 单独复制到其他目录进行离线入库、查询；需要一键采集时，将对应的 xledger-<provider>.exe 放在同一目录。默认数据库位于 xledger.exe 同目录下 data/ledger.sqlite；可用 --db 指定另外的路径。

    cd dist
    .\xledger.exe help
    .\xledger-wechat.exe help
    .\xledger.exe doctor --provider wechat
    .\xledger-wechat.exe doctor

## 采集与入库

先打开官方微信记账本并确认已登录及同步最新月份，读取未筛选的全部明细。source 是自己设置的稳定账户标签，每个使用不同微信号的账户使用不同标签，不要混用。

    .\xledger.exe init --provider wechat --source my-wallet --days 30
    .\xledger.exe init --provider wechat --source my-wallet --from 2026-01-01 --to 2026-01-31
    .\xledger.exe init --provider wechat --source my-wallet --count 2000
    .\xledger.exe init --provider wechat --source my-wallet --all

这四种初始化命令任选一种。--all 尝试扫描可见历史，仍受安全分页上限约束，未明确覆盖时输出 partial。数量模式仅返回上限内记录；最后一天可能不完整，仅暂存，不覆盖已验证快照。日常同步：

    .\xledger.exe sync --provider wechat --source my-wallet
    .\xledger.exe sync --provider wechat --source my-wallet --quiet

默认重读 7 天重叠窗口并补齐已知内部缺口。初次范围以外的历史不自动假设存在或为空。

### 独立采集

在 cmd.exe（不是 Windows PowerShell 5.1 的重定向语法）中执行，以便保留 UTF-8 输出：

    xledger-wechat.exe capture --source my-wallet --days 7 > capture.json

也可在 PowerShell 7.4+ 使用原生程序 stdout 重定向。Windows PowerShell 5.1 的 > 默认生成 UTF-16，使用 Start-Process -RedirectStandardOutput 或 cmd.exe 重定向。JSON 文件包含私人账单，请保存在受保护的本地目录，不要提交 Git。

从任何通过协议校验的文件入库，不启动采集器：

    .\xledger.exe ingest --file capture.json
    .\xledger.exe ingest --file capture.json

重复 run_id 且相同内容不会新增记录；同 run_id 不同内容会被拒绝。不同来源同名账户通过 provider:source_id 隔离。现有数据库不从旧单体版本自动迁移。

### 本地查询

    .\xledger.exe status
    .\xledger.exe status --provider wechat --source my-wallet
    .\xledger.exe query --provider wechat --source my-wallet --from 2026-01-01 --to 2026-01-31 --json
    .\xledger.exe summary --provider wechat --source my-wallet --month 2026-01 --json
    .\xledger.exe audit --provider wechat --source my-wallet --month 2026-01
    .\xledger.exe export --provider wechat --source my-wallet --format csv --month 2026-01
    .\xledger.exe staged --provider wechat --source my-wallet
    .\xledger.exe backup --out backup.sqlite
    .\xledger.exe restore --db backup.sqlite --out restored.sqlite

只有一个已初始化来源时可省略 --provider 和 --source。多个来源时指定来源，不把跨平台相同交易误合并，也不直接对不同币种求和。CSV 导出附带覆盖 JSON。staged 查看部分日和冲突；resolve --staging-id ID --confirm 仅在独立核对后使用，保留旧版本历史。

## 数据协议

见 protocol/capture-v1.schema.json 和 tests/fixtures/example-bank.json。JSON Schema 描述结构；核心还验证跨字段约束、日期覆盖、每日小计、顺序、重复 ID、数量和来源一致性。金额采用有符号的最小货币单位整数（如 CNY 分），方向独立显式声明。保留未知方向、可空时间、可空分类、可空币种、可选稳定交易 ID。v1 实现**每个来源账户固定一个币种和时区**；同一服务的不同币种账户使用独立 source_id，汇总按币种分组。不推测未知币种，不把无记录与未知覆盖混为一谈。证据是采集器的声明，核心核对内部一致性但无法独立证明外部平台历史绝对完整。

新采集器约定：与核心同目录的 xledger-<provider>.exe（用户自行安装可信程序）；capture --source ID --from DATE --to DATE / --count N / --all；stdout 为单个 JSON，UTF-8，stderr 为不含交易内容的进度；退出 0 完整，3 部分，2 等待/失败。不得在 JSON 内嵌执行指令。核心不会执行 ingested JSON 内的内容。protocol 限制 32 MiB，最多 100,000 返回行；大历史用分段日期范围同步。schema_version 不兼容则拒绝。跨日移动的稳定交易 ID 当前拒绝入库，需另行核对。

## 完整性与静默

- 检查日期顺序、每次载入后旧列表逐行前缀、时间节点数量、每日收支小计；异常只保留已经验证的连续部分。
- 不凭单笔商户、金额、时间去全局去重；同一天完全相同的两笔真实交易保留。缺少稳定 ID 时用多重集合快照。
- 已验证快照出现减少或替换，暂存冲突，需主动确认，绝不直接丢掉旧数据。
- 静默模式不点击、抢占焦点、弹窗或自动登录；已打开明细、交互桌面可用、窗口未最小化且当前前台为其他应用才能尝试。条件不满足安全延期。后台成功执行仍待独立实机验收；不要将其视为已经验证的全自动定时任务。run-quiet.vbs 仅为可选隐藏启动器，需要指定 provider 和 source：wscript run-quiet.vbs wechat my-wallet。未注册任何计划任务。
- "完整"指已核验的请求范围/可见来源，不保证微信记账本包含所有历史交易、所有账户或未同步数据。今天的记录也只截至采集时刻。

## 测试与隐私

    .\xledger.exe self-test
    .\xledger-wechat.exe self-test
    .\xledger.exe benchmark --rows 2000

合成测试包括分页、日小计、重复记录、版本冲突、协议拒绝、跨来源隔离、备份和回滚。真实测试文件、数据库、凭证和导出绝不纳入 Git。建议只对自己有权访问的账单使用。工具不办理转账、登录或金融交易。
