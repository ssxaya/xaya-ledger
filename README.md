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

环境：Windows 10/11 x64、.NET Framework 4.x、Windows SQLite (`winsqlite3.dll`)。

```bat
build.cmd
cd dist
```

生成的两个 EXE 位于 `dist/`。默认数据库为 `dist/data/ledger.sqlite`，使用 `--db` 指定其他数据库路径。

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

在仓库根目录运行 `tests/run.ps1` 执行完整合成 CLI 测试。

## License

[MIT](LICENSE)
