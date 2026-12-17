---
name: configure-notifications
description: "[OMX] 配置、禁用或诊断 OMX 的 Discord、Telegram、Slack、OpenClaw 或自定义通知。"
triggers:
  - "configure notifications"
  - "setup notifications"
  - "notification settings"
  - "configure discord"
  - "configure telegram"
  - "configure slack"
  - "configure openclaw"
  - "setup discord"
  - "setup telegram"
  - "setup slack"
  - "setup openclaw"
  - "discord notifications"
  - "telegram notifications"
  - "slack notifications"
  - "openclaw notifications"
  - "discord webhook"
  - "telegram bot"
  - "slack webhook"
---

# Configure Notifications

配置文件为 `~/.codex/.omx-config.json`。先只读检查现状和用户指定 provider；未指定时只问一个路由选择：native provider、generic webhook/CLI、OpenClaw、跨 provider 设置或全部禁用。

## 授权与安全边界

- 配置与真实投递是两个动作。只有用户授权向确切目的地发送时才做 smoke/delivery test；否则只本地校验并报告“未测试投递”。
- 只修改所选通知分支和必要的 `notifications.enabled`；保留其他配置、凭据与权限。不要在输出中回显 token、webhook secret 或 header secret。
- Native Discord/Discord bot/Telegram/Slack 必须写原生键，不能伪装成 generic alias。
- 有效的显式 `notifications.openclaw` 优先于 generic aliases；报告覆盖关系。

选择 native/generic/provider 设置时读取 [Provider 配置](references/providers.md)。只有请求 OpenClaw 或 Clawdbot agent 投递时读取 [OpenClaw 配置](references/openclaw.md)。

## 共享设置

- verbosity：`minimal|session|agent|verbose`，默认建议 `session`。
- idle cooldown：`notifications.idleCooldownSeconds`；环境变量 `OMX_IDLE_COOLDOWN_SECONDS` 优先。
- profiles：`notifications.profiles` 与 `notifications.defaultProfile`。
- reply listener：`notifications.reply.enabled`；还需 `OMX_REPLY_ENABLED=true`，Discord 另需 `OMX_REPLY_DISCORD_USER_IDS`。只允许授权 bot operator 对已追踪通知精确输入 `status` 获取有界只读摘要。

禁用全部通知只设置 `.notifications.enabled=false`，不删除现有 provider 配置。

## 完成标准

- `jq empty ~/.codex/.omx-config.json` 通过，且仅目标分支发生预期变化。
- 报告配置路径、启用的 native providers/aliases、OpenClaw precedence、verbosity、cooldown、reply listener 和实际测试结果。
- 不从“配置成功”推断“投递成功”；未经授权的外发明确为未测试。

Task: {{ARGUMENTS}}
