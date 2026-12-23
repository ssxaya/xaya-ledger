# 邮件投递器

独立命令 `xledger-deliver-mail.exe` 接受只读 Dataset 或直接文本，也可附加本地文件。草稿保存时冻结附件字节及 SHA-256；原文件随后改动不影响草稿。附件总计上限 8 MiB，不自动发送。

```powershell
# 从数据集生成摘要正文；可附加 CSV、TXT、JSON 或其他文件
xledger-deliver-mail draft --input dataset.json --attach ledger.csv --out draft.eml
# 仅用文本（不要求先生成文件）
xledger-deliver-mail draft --text "账本同步完成" --subject "账本通知" --out note.json
# 可改用 --text-file note.txt
xledger-deliver-mail preview --draft draft.eml --profile profile.json
# 显式确认收件人与内容后才执行发送
xledger-deliver-mail send --draft draft.eml --profile profile.json --confirm
```

EML 草稿使用占位地址，并配有同名 `.eml.draft.json` sidecar；两个文件应一起保留。也可直接选择单一 JSON 草稿。预览时加入 profile 查看实际收件人，并可用 `--out preview.eml` 生成包含实际信封地址的本地预览。发送命令只接受该投递器生成的草稿，不执行任何外部 EML。

## 本地模拟投递

建立本地 profile.json：

```json
{
  "mode": "pickup",
  "from": "sender@example.invalid",
  "to": ["recipient@example.invalid"],
  "pickup_directory": "pickup",
  "state_directory": "state"
}
```

相对目录以 profile 所在目录为准。pickup 只写出 MIME 邮件，不连接网络、不会真正投递。建议先使用本地模拟核对内容、附件和收件人。

## SMTP STARTTLS

需要用户自己的邮箱服务支持 SMTP STARTTLS（不是 SMTPS 隐式 TLS/465 模式），并按服务要求配置端口及认证。示例仅为占位符：

```json
{
  "mode": "smtp",
  "from": "sender@example.invalid",
  "to": ["recipient@example.invalid"],
  "host": "smtp.example.invalid",
  "port": 587,
  "username": "sender@example.invalid",
  "password_env": "XLEDGER_MAIL_SECRET",
  "state_directory": "state"
}
```

密码或应用专用密码由用户通过受控本地进程环境变量提供，不写到 JSON、命令行或源码中；如服务要求 OAuth，请暂用其他受支持的投递渠道。使用 TLS、系统证书验证与 30 秒超时。自动发送应先得到用户对收件人、时间和内容的明确授权，再通过外部任务调用发送命令。

不完整 Dataset 默认禁止发送，可在明确接受部分结果后加 `--allow-partial`。投递记录位于 state_directory（由报告区间、内容哈希、收件人与目标端点确定），同样内容重复发送返回 duplicate。发送失败或进程中断后保留 .pending，返回 3，禁止盲目自动重试；人工确认邮件服务和领取目录状态后才恢复。发送成功或本地模拟领取完成写 .sent。

本地草稿、附件、profile、投递记录及实际邮件均是私人数据，应存放于 Git 忽略目录下。测试仅使用合成数据及本地 pickup 模式，不使用真实邮箱。

## 测试

```powershell
powershell -ExecutionPolicy Bypass -File delivery/email/test.ps1
```
