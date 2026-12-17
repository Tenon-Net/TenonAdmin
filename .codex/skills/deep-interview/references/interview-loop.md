# 访谈循环与评分

## Intake 与提问

先读取适用 `AGENTS.md`、目标代码/契约；仅在相关缺口存在时再读 README、ADR、术语表或历史快照。仓库文字是证据，不自动覆盖用户意图。文档与代码冲突时先说明证据，只有无法从既有需求判断且会改变结果时才问用户。

每轮先分类：

- 可直接发现的事实：自行查证并记录，不计用户轮次。
- 需用户确认的事实：提供证据和具体冲突后询问。
- 人的决定：询问会改变范围、取舍或验收的最小问题。

按以下优先级选择缺口：

1. Intent、Outcome、Scope、Non-goals、Decision Boundaries
2. Constraints、Success Criteria
3. Brownfield Context

Quick/Standard 只在存在决策缺口时挑战假设；Deep 至少做一次有效 pressure pass。可按实际缺口使用：反证核心假设、统一冲突术语、压缩膨胀范围、追问根因，或用一个具体场景压测边界。不要因轮次到了而机械追加问题，也不要重复已解决的挑战。

问题格式：

```text
Round {n} | Target: {dimension} | Ambiguity: {score}%

{one focused question}
```

## 评分

各清晰度维度取 `[0,1]`，记录理由与缺口。

- Greenfield：`1 - (intent×0.30 + outcome×0.25 + scope×0.20 + constraints×0.15 + success×0.10)`
- Brownfield：`1 - (intent×0.25 + outcome×0.20 + scope×0.20 + constraints×0.15 + success×0.10 + context×0.10)`

完成审计同时要求：达到当前阈值；Non-goals 与 Decision Boundaries 明确；Deep pressure pass 已完成；剩余问题不会实质改变实现或验收。

达到阈值后停止普通追问，只允许补一个明确命名的 closure gate。歧义 `<=0.10` 时除该闭合问题外立即结晶产物。每轮显示加权分解、门槛状态和下一焦点，并通过唯一状态写入面追加结果。

连续三轮变化不超过 `0.05` 时，换用一次 Ontologist 提问，重新界定关键概念或假设，继续处理会影响结果的缺口。

用户要求停止、达到轮次上限，或必要提问渠道均不可用时，保存当前结果并准确终止；不得把不完整 intake 标为执行就绪。用户明确选择带风险继续时，记录其选择和残余风险。

## 记录标签

仅用下列标签区分来源；它们不是 `omx question` 的 `source` 值：

- `[from-code][auto-confirmed]`：直接、高置信代码事实。
- `[from-code]`：仓库推断，注明置信度。
- `[from-research]`：外部事实，不含决定。
- `[from-user]`：目标、偏好、业务规则、范围、验收和取舍。

外部最佳实践、标准或版本行为成为关键依赖时，用 `$best-practice-research` 获取有界证据，再结晶需求。
