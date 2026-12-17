# 阶段交接

仅通过当前会话的正式状态接口记录变化，沿用仓库规定的写入主体。新运行初始化 `mode:"autopilot"`、`active:true`、`current_phase:"deep-interview"`、`iteration:1`，并在 `state` 中维护以下字段。

```json
{
  "phase_cycle": ["deep-interview", "ralplan", "ultragoal"],
  "handoff_artifacts": {"deep_interview": null, "ralplan": null, "ultragoal": null},
  "return_to_ralplan_reason": null
}
```

- 需求完成时记录 `deep_interview_gate.status:"complete"`、非空 `rationale` 与 `handoff_artifacts.deep_interview`。使用过提问工具时保留同会话的真实问答证据。
- 共识通过后记录规划产物、同轮顺序审查和绑定本会话的执行交接。宿主权限另按仓库约束验证。
- 复核发现需求或计划有误时保持 `active:true`，写入 `current_phase:"ralplan"`、`return_to_ralplan_reason` 和具体发现，再从该阶段恢复。保留有效交接。
- 最终状态要有当前目标和账本的完成记录与新鲜验证。监督的共识规划达到上限仍未通过时记录失败，详见 [Ralplan 生命周期](../../ralplan/references/consensus-lifecycle.md)。
- 继续提示仅限本次有效且活动的会话。过期、畸形、已取消、已清除、已完成或其他会话的状态不能阻塞 Stop。按精确会话取消或恢复，无需成功回执，保留交接证据。
