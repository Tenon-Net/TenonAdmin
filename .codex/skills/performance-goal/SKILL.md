---
name: performance-goal
description: "[OMX] 用户明确要求用可复现的评估器持续优化性能并维护 Codex goal 时使用，单次性能审查无需启动。"
---

事先明确评估命令和通过条件。OMX 在 `.omx/goals/performance/<slug>/` 维护流程，Codex goal 只负责当前线程。创建、恢复、记录结果或完成时查[命令示例](references/commands.md)。

- 先用 `get_goal` 检查当前目标，仅在尚无活动目标且目标明确时使用 `create_goal`。小步可回退地调整，运行评估与相关回归检查，按实际结果保存 pass、fail 或 blocked checkpoint。
- 仅当 `state.json` 中 `lastValidation.status` 为 `pass` 且完成审计无缺口时，才调用 `update_goal({status:"complete"})`。随后再次 `get_goal`，把匹配的最新快照交给 `omx performance-goal complete --codex-goal-json`。常规测试只有属于既定评估契约时才可作为通过依据。
- 完成命令成功且同一线程需要开启另一个目标时，由用户在 Codex UI 执行 `/goal clear`。Shell 和 hooks 不改隐藏目标状态。
