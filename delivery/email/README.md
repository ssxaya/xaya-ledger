# 邮件投递器

`xledger-mail.exe` 是独立邮件程序，兼容入口 `xledger-deliver-mail.exe` 使用同一实现。它接收 Dataset 或现成文件，不连接账本数据库，也不依赖任何生成器运行。

## 两步使用

```powershell
xledger-mail setup
xledger-mail send --to recipient@example.invalid --text-file ledger.txt
```

首次 setup 输入发件邮箱，默认识别服务商；按提示选择账户别名、授权方式和默认收件人。高级服务器参数可以通过选项修改。发件账号连接与认证测试不发送邮件。

第二步使用默认发件账户，指定收件人；配置了默认收件人时省略 `--to`。交互模式展示正文、主题、收发件人与附件并要求输入 SEND。非交互任务必须显式提供 `--confirm`，并确保发送内容及收件人已获用户授权。

```powershell
xledger-mail send --text-file ledger.txt --attach ledger.csv
xledger-mail send --account personal --to recipient@example.invalid --text-file ledger.json --attach ledger.xlsx
xledger-mail send --text "账本通知" --subject "同步结果"
```

`--text-file` 读取 UTF-8 原样的 TXT/CSV/JSON/MD（不会截断、解析或改写正文）。XLSX 等二进制只能附加。正文单个上限 1 MiB、附件合计上限 8 MiB；超限返回明确错误。

## HTML 邮件

```powershell
xledger-mail send --input dataset.json --body html --to recipient@example.invalid
xledger-mail send --html-file email-fragment.html --fallback-text-file summary.txt
xledger-mail send --text-file summary.txt --attach report.html
```

第一种从同一 Dataset 生成独立的内联样式邮件表格，包含覆盖状态、逐条交易全部字段和纯文本备用正文。本地 HTML 文件模式支持常见静态段落、标题、列表、表格及有限内联 CSS。不支持脚本、外部资源、URL、任意 CSS、表单或复杂文档布局。报告生成器的完整交互/样式 HTML 建议作为附件，或者用同一 Dataset 直接生成邮件兼容版。不会通过删除不支持的元素来偷偷改变正文；不兼容时明确失败。

## 发件账户

```powershell
xledger-mail accounts list
xledger-mail accounts test personal
xledger-mail accounts default personal
xledger-mail accounts reauthorize personal
xledger-mail accounts remove personal
```

支持多个账号、默认账号和每次显式选择。账号列表仅显示邮箱、别名、状态与连接配置。默认配置位于 `%LOCALAPPDATA%\XayaLedger\mail\accounts.json`。密码/授权码及 OAuth 客户端与令牌通过 Windows 当前用户 DPAPI 保存；密文绑定别名、邮箱、服务商、SMTP 用户名、认证方式、主机/端口、TLS 及 OAuth 租户。定时任务需由同一 Windows 用户运行。可通过环境变量 XLEDGER_MAIL_HOME 指定私有账户目录，不应指向公开仓库。

| 服务商 | 预设 | 认证 |
|---|---|---|
| Gmail | smtp.gmail.com:587 STARTTLS；可选 465 隐式 TLS | OAuth2；用户明确选择 app password 时需要允许其账户使用应用专用密码 |
| Outlook.com / Hotmail | smtp-mail.outlook.com:587 STARTTLS | OAuth2 |
| QQ | smtp.qq.com:465 隐式 TLS；可显式选择 587 STARTTLS | 邮箱 SMTP 授权码 |
| 163 | smtp.163.com:465 隐式 TLS | 邮箱 SMTP 授权码 |
| 自定义 | 用户配置主机、端口、STARTTLS/implicit | password 或 none（服务端允许时） |
| pickup | 本地 MIME 文件收集目录 | 本地模拟，不会连接邮箱 |

Gmail/Outlook OAuth2 使用系统浏览器、随机 loopback 回调、state 与 PKCE、固定官方 token endpoint，并安全保存、刷新令牌。**用户需要自己的正式注册客户端 ID（Google desktop 应用凭据、Microsoft public desktop client/localhost redirect + delegated SMTP.Send/offline_access），以及账号对应权限。** 未内置、代注册或假定公共 OAuth 应用。Google 可在交互提示中输入注册 desktop client secret（如适用）；Microsoft 支持 `--tenant consumers|common|organizations|TENANT_GUID`，机构账号需符合租户策略并可按 `--host smtp.office365.com` 设置。OAuth 令牌只允许发送给预设服务商的 SMTP 主机。重新授权用 accounts reauthorize；实际账号服务的连接、认证和邮件送达仍须相应用户真实授权后验收。

通用参数：`setup --provider custom --email ... --host ... --port ... --tls starttls|implicit --auth password|none --username ... --alias ... --to ...`。已知服务商预设可直接使用 `--provider gmail|outlook|qq|163`；密码类凭据仅通过安全交互输入。配置验证失败默认不保存，可以明确选择保存为未验证配置（`--save-unverified`）。

## 本地模拟（无需实际邮箱）

```powershell
xledger-mail setup --provider pickup --email sender@example.invalid --alias fixture --to recipient@example.invalid --pickup-directory C:\Users\Example\MailTest
xledger-mail send --account fixture --text "synthetic test" --confirm
```

pickup 仅在指定本地目录写出 MIME 文件，返回 picked_up；没有远程送达。测试真实服务连接与认证使用 accounts test，不发送邮件。

## 高级草稿、预览、旧 profile

```powershell
xledger-mail draft --input dataset.json --attach ledger.csv --out draft.eml
xledger-mail preview --draft draft.eml --account personal --to recipient@example.invalid
xledger-mail send --draft draft.eml --account personal --to recipient@example.invalid --confirm
```

EML 草稿配有同名 `.eml.draft.json`，需要一起保留；也可单独生成 JSON 草稿。创建时冻结附件与正文，验证 SHA-256 及 EML/元数据一致性。旧版 `--profile profile.json` / draft / preview / send 命令仍可使用：SMTP legacy profile 只支持 STARTTLS、用户名和环境凭据；旧 profile 的发/收件地址保持原样不被默认账号覆盖。新账号管理使用 DPAPI 替代环境变量。旧 pickup profile 可继续执行本地模拟。

不完整 Dataset 默认禁止投递；明确接受部分结果后使用 `--allow-partial`。按报告区间、正文、附件哈希、发/收件与端点建立本地去重记录。认证或 TLS 明确失败不发邮件；不确定送达状态保留 .pending 记录，不盲目重试。即使 SMTP 返回服务器已接受全部收件地址，也只代表 SMTP 接收，不保证到达收件方收件箱。

## 构建与验证

邮件模块使用 MailKit/MimeKit.Core 5.2.0（.NET Framework 4.8；依赖均在 build.ps1 锁定版本、官方 NuGet SHA-256，单独输出 dist/mail-libs）。仅首次下载缺失的固定依赖包；其余模块无邮件库依赖。构建：

```powershell
powershell -ExecutionPolicy Bypass -File delivery/email/build.ps1
powershell -ExecutionPolicy Bypass -File delivery/email/test.ps1
powershell -ExecutionPolicy Bypass -File delivery/email/test-upgrade.ps1
powershell -ExecutionPolicy Bypass -File delivery/email/test-local-smtp.ps1
```

合成回归仅使用临时本地数据和 pickup/loopback SMTP。真实服务商授权与送达并未在这些测试中验证。局部测试编译包含仅用于测试进程的自签证书白名单，生产 EXE 不含该机制且始终校验服务器证书。
