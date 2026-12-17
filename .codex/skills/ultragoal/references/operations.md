# 操作与 checkpoint

创建计划时选择一个输入：

```bash
omx ultragoal create-goals --brief "<brief>"
omx ultragoal create-goals --brief-file <path>
omx ultragoal create-goals --from-stdin
```

执行循环：

1. 运行 `omx ultragoal complete-goals` 并读取 handoff。
2. 调用 `get_goal`；只有没有活动 goal 时才用打印 payload 调用 `create_goal`，否则继续 matching aggregate objective。
3. 完成一个 story，以真实产物和验证证据审计目标。
4. 中间 story 保持 Codex goal 活跃，使用 `omx ultragoal checkpoint --goal-id <id> --status complete --evidence "<evidence>" --codex-goal-json <fresh-json-or-path>`。
5. blocked/failed 使用对应状态和证据；失败恢复用 `complete-goals --retry-failed`。
6. 最终 story 先过 SKILL.md 最终门槛，再完成 goal、重新 `get_goal` 并 checkpoint 新鲜 complete snapshot。

需要改变分解时使用：

```bash
omx ultragoal steer --kind <kind> --title "<title>" --objective "<objective>" --evidence "<evidence>" --rationale "<reason>" --json
```

支持 `add_subgoal`、`split_subgoal`、`reorder_pending`、`revise_pending_wording`、`annotate_ledger`、`mark_blocked_superseded`。普通文本不修改计划，重复 structured directive 会去重。

独立 activation 通过唯一状态面写 `planning|executing|verifying|reviewing|checkpointing|blocked`。只有所有 durable goals 完成才将独立 Ultragoal 标为 complete。并行 story 需单独授权 Team，leader 仍负责用新鲜 `get_goal` snapshot checkpoint。

## 最终审查与交接

Autopilot 内保持父流程活动，在交给代码审查前将当前证据保存到 `handoff_artifacts.ultragoal`。若审查或不变量核验未通过，保持 Codex goal 活动，记录具体阻塞项。

```bash
omx ultragoal record-review-blockers --goal-id <id> --title "<修复目标>" --objective "<问题与证据>" --evidence "<审查结论>" --codex-goal-json <active-json-or-path>
```

通过全部最终门槛后执行 `update_goal({status:"complete"})`，重新 `get_goal`，将这次取得的完成快照与清理、验证、双角色审查及架构不变量证据一起交给最终检查点。

```bash
omx ultragoal checkpoint --goal-id <id> --status complete --evidence "<验收证据>" --codex-goal-json <fresh-complete-json-or-path> --quality-gate-json <quality-json-or-path>
```
