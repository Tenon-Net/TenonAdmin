---
name: deep-interview
description: "[OMX] 系统澄清相互关联的目标、范围、取舍和验收条件；单个缺失信息用普通澄清，不启动本流程。"
argument-hint: "[--quick|--standard|--deep] [--autoresearch] <idea or vague description>"
---

# Deep Interview

这是执行前的需求澄清模式，不直接实施。仅在用户明确要求深度访谈，或目标、范围、取舍与验收存在相互关联的实质歧义时使用；清晰任务、单个问题、轻量脑暴或要求直接执行的任务不适用。活动 Autopilot 要求本阶段时，可以核对并复用完整规格，不为走流程重复提问。

## 配置

| 模式 | 阈值 | 最多用户轮次 | 额外要求 |
| --- | ---: | ---: | --- |
| `--quick` | `0.30` | 5 | 只补会改变结果的缺口 |
| `--standard`（默认） | `0.20` | 12 | 只补会改变结果的缺口 |
| `--deep` | `0.15` | 20 | 至少一次有效 pressure pass |

轮次是上限而非目标。显式参数覆盖运行时默认配置。

## 必经流程

1. 先做上下文 intake：读取适用规则和目标附近证据，区分可查事实、需确认事实与人的决策；不要向用户索取可自行查明的仓库事实。超大上下文必须先形成忠实、可安全传递的摘要。
2. 通过唯一状态写入面 `omx state write/read --input '<json>' --json` 初始化或恢复会话，并创建 `.omx/context/{slug}-{timestamp}.md`。不得直接写状态文件或把只读投影当写入面。
3. 按意图/结果/范围/Non-goals/Decision Boundaries → 约束/验收 → brownfield 上下文的顺序，始终只追问当前会改变实现或验收的最高价值缺口。每轮只问一个问题。
4. 每次回答后重新评分并检查完成门槛；达到阈值后停止普通追问。若已有完整规格，Quick/Standard 可零新增问答完成核对；Deep 仍需有效 pressure pass 证据。
5. 写入访谈摘要和可执行规格，再按用户已建立的授权选择下游。独立访谈不授权实施。

执行访谈前读取 [访谈循环与评分](references/interview-loop.md)。使用 attached-tmux `omx question` 时再读取 [问题载荷](references/question-payloads.md)。生成状态、产物或交接时读取 [状态、产物与交接](references/state-artifacts.md)。`--autoresearch` 另读 [Autoresearch intake](references/autoresearch-intake.md)；只有下游明确需要执行 stride 合同时才读 [执行合同](references/execution-contract.md)。

## 不可绕过的门槛

- `Non-goals` 与 `Decision Boundaries` 必须明确；低分不能替代这两个门槛。
- Deep 模式必须有真实 pressure pass；Quick/Standard 不以问答数量为完成条件。
- 用户可随时退出，但退出不等于规格就绪或执行授权。高于阈值、达到上限或提前退出时，保留未决项和残余风险，不宣称执行就绪。
- Attached tmux 的每个用户轮次使用 `OMX_QUESTION_RETURN_PANE=$TMUX_PANE omx question ...` 并等待 JSON；外部环境使用原生结构化提问，否则用一个简短纯文本问题。
- 持久文档、术语表、ADR 或 memory 更新必须由用户明确选择，且内容可公开安全使用。
- 本模式只生成需求产物和交接；不得直接实现，也不得用本地产物冒充运行时权限。

## 完成标准

- 上下文快照、超大上下文摘要状态、评分依据和 readiness gates 均有记录。
- `.omx/interviews/{slug}-{timestamp}.md` 与 `.omx/specs/deep-interview-{slug}.md` 已生成；未完成时准确标注原因和风险。
- Brownfield 结论区分证据、推断和用户决定；术语/文档冲突已解决或列为未决。
- 交接保留目标、范围、non-goals、决策边界、约束、验收标准和残余风险，并使用受支持的下游工作流。

Task: {{ARGUMENTS}}
