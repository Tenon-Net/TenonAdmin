---
name: ralplan
description: "[OMX] 在执行前通过 Planner、Architect、Critic 顺序审查生成共识计划；轻量计划使用 plan。"
---

# Ralplan

Ralplan 是 Autopilot 中 `deep-interview` 与 `ultragoal` 之间的共识规划阶段，也可显式独立调用。它只规划，不直接实施；本地审查证据是生命周期证据，不是 host 安全权限。

## 模式

- 默认：自动完成 Planner → Architect → Critic，并输出执行就绪计划。
- `--interactive`：在草案审查和最终执行选择处使用结构化提问；不带该 flag 不应额外索取确认。
- `--deliberate`：高风险工作强制预演 3 个失败场景并扩展 unit/integration/e2e/observability 测试计划；auth、安全、迁移、破坏性操作、生产事故、合规/PII 或公共 API 破坏可自动启用。
- `--advisory`：仅独立只读建议；与 Autopilot、Team、Ultragoal 或执行 flags 互斥，且不授权执行。使用前读取 [Advisory 合同](references/advisory.md)。

## 必经共识循环

先确保 grounded context snapshot；模糊需求先走 `$deep-interview --quick`，依赖外部版本/官方行为时用 `$best-practice-research`。随后读取并遵守 [共识生命周期](references/consensus-lifecycle.md)。核心门槛是：

1. Planner 生成适配任务规模的计划与 RALPLAN-DR（原则、前三决策因素、至少两个可行选项；仅一个时说明其他选项为何无效）。
2. Architect 完成后，才可启动 Critic；二者必须使用真实的对应角色路由，不得并行、合并角色或用提示标签冒充身份。
3. Critic 非 `APPROVE` 时回到 Planner，再完整执行 Architect → Critic；最多 5 轮。仍未批准则保存证据并以规划失败停止，不进入执行。
4. 批准后持久化 planning artifacts、两份顺序审查和同 session/review cycle 的 `ralplan_execution_handoff`。Autopilot 可用 `source:"autopilot"`，独立运行只有明确用户执行请求可用 `source:"user"`。
5. 规划终态与 matching handoff 持久化后才路由 `$ultragoal` 或其他已授权消费者；Ralplan 内不得直接改产品代码。

若 native surface 报 `role_routing_unavailable` 且要适配 Ralplan 角色/共识权限，必须运行 `omx ralplan preflight --json`；`unsupported_documented_leader_proof` 时停止该权限路径。不得从 session/thread/cwd/transcript/prompt 推断 root 身份，也不得省略可用的 `agent_type`。

## 完成标准

- grounded context、执行就绪计划和验证步骤已持久化。
- Architect 与 Critic 顺序完成且绑定同一审查轮次；Critic 为 `APPROVE`。
- `ralplan_consensus_gate.complete` 只陈述生命周期完成，不声称 host 权限。
- matching `ralplan_execution_handoff` 已记录，或准确以 paused/failed/waiting 终止；仅有 plan 文件不算完成或授权。

Task: {{ARGUMENTS}}
