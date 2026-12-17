---
name: autopilot
description: "[OMX] 在用户明确要求 hands-off 端到端交付时，监督需求澄清、共识规划和持久目标执行。"
---

# Autopilot

Autopilot 是显式编排模式，不是直接实施的别名。新运行必须按以下顺序完成并由同一 Autopilot 会话监督：

```text
$deep-interview -> $ralplan -> $ultragoal
```

仅在用户明确调用 `$autopilot` 或要求从想法/issue 到验证完成的 hands-off 交付时使用。普通清晰实施任务不自动升级为 Autopilot。

## 阶段与门槛

1. `deep-interview`：核对目标、范围、non-goals、决策边界、约束和验收。可核对复用完整规格，不重复采访；仍须记录 `deep_interview_gate.status:"complete"`、非空理由和规范 handoff artifact。
2. `ralplan`：形成可执行计划，并依次取得 Architect → Critic 审查证据和同会话/审查周期绑定的 `ralplan_execution_handoff`。缺少 host provenance 不阻塞普通推进，但本地产物也不构成 host 权限。
3. `ultragoal`：按持久 goals/ledger 实施、验证、清理、审查并形成终态证据。

`$team`、`$code-review`、`$ultraqa` 只在计划或验证边界确需时嵌入，不能替换三阶段。若 QA/审查证明需求或计划错误，保持 Autopilot 活跃，携带 findings 回到 `ralplan`；纯实现修复可留在 Ultragoal 循环。

## 状态与恢复

- 使用当前会话范围的 `omx state ... --json` 唯一写入面；保持 `mode:"autopilot"`，通过 `current_phase` 监督子阶段，不创建并列子模式或旧状态权威。
- 初始化、阶段转换或恢复时按[阶段交接](references/state.md)记录对应字段，保存原有交接和同会话问答证据。
- `continue/resume` 从当前 `current_phase` 和有效 handoff 恢复；`complete` 只报告终态证据，`cancelled/cleared/failed` 只有新的明确 Autopilot 请求才能开启新运行。
- `$cancel`、精确会话 clear、hook disable/uninstall 和陈旧状态修复始终可恢复，不要求完成回执；不得清除其他会话或技能状态。
- 自动推进安全、可逆转换；只在用户取消、只能由人完成的依赖或已验证终态停止。

## 完成标准

- 三阶段按顺序完成，且每个 handoff artifact、理由、审查/验证证据与同一会话一致。
- 新运行没有跳过 deep-interview；复用规格没有伪造问答。
- 实现结果覆盖请求行为、失败路径和相关恢复路径，Ultragoal goals/ledger 已终结。
- Autopilot 精确会话为终态，取消/恢复能力未被本地收据或 hook 锁死。

Task: {{ARGUMENTS}}
