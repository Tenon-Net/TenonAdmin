# 共识生命周期

运行 `omx ralplan run --task <arguments> [--session <id>]`，计划步数按任务调整，不固定五步。

独立规划可由当前主规划角色执笔，服从调用方或运行时指定的专门路由。Autopilot 状态中 `planning_routing.owner:"planner"` 时，首次草案与分解必须由独立 `planner` 负责。`.omx-config.json` 中的 `agentModels.planner` 可明确选择规划模型。

Planner 的 RALPLAN-DR 包含 3–5 条原则、前三决策因素、至少两个选项及有限利弊；只有一个选项时写明其余选项的失效依据。Deliberate 模式额外包含三个 pre-mortem 场景及 unit/integration/e2e/observability 测试计划。

`--interactive` 时，草案连同原则/因素/选项通过 attached-tmux `omx question` 或外部原生结构化工具展示；用户可继续审查、请求修改或跳过审查。跳过只暂停/返回，不等于共识批准或执行授权。

Architect 必须先完成，并提供 strongest steelman antithesis、真实 tradeoff tension 和可行 synthesis；再把完整任务、snapshot、PRD/test-spec 和 Architect 结果交给 Critic。Critic 检查原则-选项一致性、替代方案公平性、风险缓解、可测验收和验证步骤；Deliberate 模式缺 pre-mortem/扩展测试必须拒绝。

Critic 为 `ITERATE/REJECT` 时：收集反馈 → Planner 修订 → Architect 重审 → Critic 重审。最多 5 轮；不得以普通 `continue` 重置上限。第 5 轮仍未批准时保留方案、证据和未决项。受 Autopilot 监督时由父流程的状态接口记录 `active:false`、`current_phase:"failed"` 和原因，只有新的明确请求才能重新启动。

批准后记录：

- `planning_artifacts`：PRD/test spec 路径；
- `ralplan_architect_review`：批准的 Architect 结果；
- `ralplan_critic_review`：在 Architect 后记录的批准结果；
- `ralplan_consensus_gate.complete`：本地生命周期完成；
- `ralplan_execution_handoff`：`{authorized:true,reason,authorized_at,session_id,review_cycle,source}`。

Autopilot 的显式请求可为其受监督 Ralplan 阶段写 `source:"autopilot"`；独立运行需当前用户明确执行选择才写 `source:"user"`。这些字段不宣称 host consensus 权限。

Snapshot 位于 `.omx/context/{slug}-{timestamp}.md`，包含任务、结果、证据、约束、未知项和触点。Ralplan 活跃期间只可检查仓库并写规划、spec、context、必要状态产物。
