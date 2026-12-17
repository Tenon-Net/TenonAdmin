# Provider 配置

先用 `jq` 读取 `notifications.enabled`、四个 native provider、两个 generic alias、verbosity、cooldown 与 reply state；文件不存在时从最小 JSON 对象开始。写入时使用临时文件加原子 `mv`，并保持未选择分支不变。

Native keys：

- `notifications.discord`
- `notifications["discord-bot"]`
- `notifications.telegram`
- `notifications.slack`

按 provider 收集最少必需值并在本地校验格式。凭据只进入配置，不写日志或最终报告。

`custom_webhook_command` 收集 URL、可选 headers、`POST|PUT`、events 和 instruction template。`custom_cli_command` 收集 command template、events 和 instruction template。支持模板字段 `{{event}}`、`{{instruction}}`、`{{sessionId}}`、`{{projectPath}}`；常用 events 为 `session-start`、`session-idle`、`ask-user-question`、`stop`、`session-end`。只启用用户选择的 events。

写后运行 `jq empty`，再用脱敏 `jq` 检查 enabled/事件/非敏感设置。HTTP 真实 smoke test 或 CLI 真执行均属于外发，必须另有确切目的地授权。
