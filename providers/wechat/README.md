# WeChat provider

Independent Windows UI Automation collector for the official WeChat bookkeeping mini program. Run the root build.cmd, then dist/xledger-wechat.exe help. Requires a signed-in account and synced, unfiltered ledger detail page. Output is UTF-8 JSON protocol v1; progress goes to stderr. Does not access SQLite, perform payments, or bypass authentication. See root README for limitations. Only collect your own authorized records.
