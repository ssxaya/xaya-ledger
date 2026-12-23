# Ledger v0.3.0 · 微信本地账本（Windows）

纯 C#，只依赖 Windows 既有 .NET Framework 和系统 SQLite `winsqlite3.dll`（64 位）。没有 Python、Node、浏览器驱动、网络服务、AI 模型或 Agent 依赖。编译产物为 `Ledger.exe`。

## 开始使用
1. 本人登录电脑版微信，打开微信支付 → 我的账单 → 记账统计；回到本月「明细」，筛选为「全部类型」。
2. 在本目录打开终端（或者使用自带 CMD 帮助入口）。明确确认当前微信账号与本地来源一致。
3. 选择首次入库范围。例如：
   - `Ledger.exe init --source wechat-personal --currency CNY --days 7`
   - `Ledger.exe init --source wechat-personal --currency CNY --from 2026-12-01 --to 2026-12-23`
   - `Ledger.exe init --source wechat-personal --currency CNY --count 2000`
   - `Ledger.exe init --source wechat-personal --currency CNY --all`（显式选择，完整历史末尾尚未在真机验证）
4. 日常使用 `Ledger.exe sync`（只有一个本地来源时自动使用，否则需 --source）。默认重叠 7 天；`--overlap-days 14` 可扩大。仍须确认实际微信账号未切换（记账本没暴露可可靠识别的账号 ID）。
5. 本地查询与审计不用登录微信，也不用联网：
   - `Ledger.exe status`
   - `Ledger.exe query --from 2026-12-01 --to 2026-12-23`
   - `Ledger.exe summary --month 2026-12`
   - `Ledger.exe audit --from 2026-12-01 --to 2026-12-23`
   - `Ledger.exe export --from 2026-12-01 --to 2026-12-23 --format csv`
6. 本地数据库预设位置：`local-ledger/data/ledger.sqlite`。用 `--db 新路径` 可以分别维护独立数据库。开发期间真实测试数据放在 `test-private`，不会自动代替正式数据库。

## 独立接口与数据正确性
- `capture --days 7` 等：只返回结构化 JSON（流水、完整日期、源日小计），不写数据库；stdout 是机器可读 JSON，进度在 stderr。
- `init/sync`：只发布核验通过的完整日期；不完整尾日、被改变或减少的历史交易暂存，不覆盖旧有效版本。
- 每页核验时间节点数、日期顺序、历史快照前缀、多重集合及完整日收支小计；保持重复同值交易次数。金额以整数分存储，未确认方向单列。
- `staged` 查看待审核条目的 ID、日期、状态（不输出全部流水）。确认冲突可用 `resolve --staging-id ID --confirm`；只接受依然对应当前有效版本且小计通过的候选，并保留历史版本。优先重新采集核对，勿盲目确认。
- `audit` 比对数据库中每个完整日志日的行数、哈希及来源小计；它不是对微信支付正式导出文件的独立对账。
- CSV 导出同时生成 `.coverage.json`；查询和汇总也包含覆盖日期或缺口。未覆盖不代表零支出。
- `backup --out 新文件.sqlite` 使用 SQLite backup API；`restore --db 备份文件.sqlite --out 新文件.sqlite` 只恢复到新文件，不覆盖原数据库。
- 返回码 0=本次验证通过，2=阻塞或失败，3=部分结果／冲突／达到数量上限。零新增只有成功完成重叠范围时才可解释为无新增。

## 非打扰模式
`Ledger.exe sync --quiet` 不会主动激活微信、不使用全局鼠标/键盘、不切换到明细、不解锁电脑，不自动启动微信。仅在已打开且背景可访问的官方明细页中读取；目标在前台、最小化、桌面锁定、焦点变化或数据不可核验时延期。此参数本身不改变 Windows 控制台子系统，计划任务要通过能够隐藏控制台的启动器执行。可选 `run-quiet.vbs`（需要 Windows Script Host；尚需目标设备确认无窗口启动）调用单 EXE；它只记录退出码而非交易，未自动注册任何计划任务。尚未验证所有后台、锁屏、最小化和微信更新场景，不承诺无人值守必定成功。

## 构建与测试
运行 `build.cmd`：Windows .NET Framework x64 编译器，无额外依赖。 
- `Ledger.exe self-test` ：合成解析、分页、日小计、截断、重复、冲突、数据库事务、备份回归。
- `Ledger.exe benchmark --rows 10000`：纯合成输入，输出准确的程序/数据库尺寸、运行耗时与峰值内存。
- `Ledger.exe doctor`：检查数据库、系统 SQLite、目标微信窗口以及静默前置条件。
- `tests/BackgroundHarness.cs` 是单独的测试工具，不是产品 GUI；只在电脑空闲时短暂模拟前台窗口进行非打扰验证。

## 数据与发布
账单库、真实 CSV、测试库、导出覆盖信息和日志全在本地。不要提交 data、test-private、exports、*.sqlite*、*.csv、*.json 或真人测试报告。当前项目并未上传任何真实流水到云端，也没有启用 Finances、MCP 或定时任务。

完整性第一，效率第二，功能第三；不为了减小 EXE 而牺牲核验和数据一致性。完整历史的源端末尾仍未验证，不能冒充整个平台的全部官方流水。