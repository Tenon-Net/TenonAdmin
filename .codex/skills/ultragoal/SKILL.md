---
name: ultragoal
description: "[OMX] 创建并执行可恢复、可审计的多目标计划；普通单任务实施不使用。"
---

# Ultragoal

用于显式 `ultragoal`、`create-goals`、`complete-goals` 或需要跨多目标持久追踪的交付。普通实施不自动升级。状态与 goal 工具边界以 `AGENTS.md#durable-runtime-invariants-canonical-ssot` 为准。

## 核心合同

- 真源为 `.omx/ultragoal/brief.md`、`goals.json`、`ledger.jsonl`；worker 不修改它们。
- 默认一个稳定的 aggregate Codex goal，OMX 追踪 stories；仅用户明确要求时使用 `--codex-goal-mode per-story`。
- 不从 shell 或本技能调用 `/goal clear`，也不手改 durable artifacts。分解变化只用有证据的 `omx ultragoal steer`。
- 独立运行记录最小准确 phase；Autopilot 内保持父 mode 活跃并用 `current_phase:"ultragoal"`。

创建或执行前读取 [操作与 checkpoint](references/operations.md)。

## 最终门槛

最后一个 story 更新 Codex goal 前必须：

1. 运行针对性验证；
2. 对 changed files 运行 `$ai-slop-cleaner`，若发生改动则重跑受影响验证；
3. 逐项审计 brief/spec/accepted steering 的架构与领域不变量；
4. 通过独立 `code-reviewer` 与 `architect` 的 `$code-review`；有阻塞时用 `omx ultragoal record-review-blockers ...` 记录，不得完成 goal；
5. 全部干净后才 `update_goal({status:"complete"})`，再 `get_goal` 并用包含 cleaner、验证、审查和不变量证据的 quality gate checkpoint 新鲜快照。

## 完成标准

- `omx ultragoal status` 的所有 goals 完成，ledger/checkpoint 与当前实现和新鲜 goal snapshot 一致。
- 验证、清理、双角色审查和架构不变量均有证据；失败/阻塞 story 有明确状态和恢复路径。
- 报告 goal ids/status、artifact 路径、review verdict 与剩余 blocker；不得从 OMX 状态本身推断完成。

Task: {{ARGUMENTS}}
