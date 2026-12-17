# OpenClaw 配置

OpenClaw dispatch 需要 `OMX_OPENCLAW=1`；command gateway 还需 `OMX_OPENCLAW_COMMAND=1`。timeout precedence：`gateways.<name>.timeout` → `OMX_OPENCLAW_COMMAND_TIMEOUT_MS` → `5000ms`。

仅当用户要求 `clawdbot agent` turn 投递到 Discord 时配置 agent mode。`session-stop` 映射为 OpenClaw `stop` hook。命令替换由 OMX shell-escape；instruction 保持简短，不嵌入不可信 shell 元字符。若使用容错投递与 JSONL 诊断，可在命令末尾使用 `>> <explicit-log> 2>&1 || true`，但验证时必须单独检查日志中的 error/failed/timeout，不能被 `|| true` 掩盖。

配置 gateway、目标 channel、timeout 与所选 hooks 后，先用脱敏 `jq` 检查。只有用户授权向该 Discord channel 投递时才直接运行 `clawdbot agent ... --deliver`。HTTP OpenClaw 集成若获授权，分别验证 `/hooks/wake` 和 `/hooks/agent`。

有效 `notifications.openclaw` 存在时 generic aliases 被忽略并应给出 warning。报告 hook 映射、gateway 类型、timeout、目标（脱敏到足以识别）和日志证据；不得把存在配置当作投递证明。
