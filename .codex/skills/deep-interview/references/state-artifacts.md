# 状态、产物与交接

## 上下文与状态

派生短 slug，复用最新相关 `.omx/context/{slug}-*.md`；没有时创建 UTC 时间戳快照，至少包含任务、期望结果、已知证据、约束、未知项、决策边界、触点、已读规则和超大上下文摘要状态。

只通过 `omx state write/read --input '<json>' --json` 维护 `deep-interview` 状态。状态至少保留 profile、上下文类型、轮次、当前分数、阈值、最大轮次、已用挑战、snapshot 路径和当前阶段。阻塞终态必须是 `active:false,current_phase:"blocked"`。恢复时读取同一会话状态，不重启已完成 intake。

默认值可从第一个存在的 `.omx/config.toml`、根 `omx.toml`、`~/.omx/config.toml` 的 `[omx.deepInterview]` 读取；坏配置 fail-soft，显式 flag 优先。

## 结晶产物

生成：

- `.omx/interviews/{slug}-{timestamp}.md`：忠实摘要/必要转录。
- `.omx/specs/deep-interview-{slug}.md`：下游需求真源。

规格至少包含元数据、snapshot 引用、清晰度分解、意图、期望结果、范围、Non-goals、Decision Boundaries、约束、可测试验收、已解决/未解决假设、技术证据与推断、术语/文档冲突、残余风险。仅在实际发生时记录 pressure/场景发现；超大上下文保留安全摘要和原始来源引用，不倾倒私密转录。

`--autoresearch` 按 `autoresearch-intake.md` 生成专用 bundle，不绕过 refine/launch 确认。

## 交接路由

独立访谈不授予实施权限。根据用户已有授权交接并保留完整规格：

- 仍需架构共识：`$ralplan <spec-path>`
- 明确 hands-off 编排：`$autopilot <spec-path>`，保留其 Ralplan 阶段
- 持久目标执行：`$ultragoal create-goals --brief-file <spec-path>`，再遵守其执行门槛
- 已授权并行实施：`$team`，仍需独立 Team 权限
- Validator 研究：`$autoresearch`，且必须已有 launch 决定
- 可测性能优化：`$performance-goal`
- 实质歧义仍在：继续一个聚焦问题

Autopilot 的 canonical pipeline 是 `deep-interview -> ralplan -> ultragoal`。本地产物、转录或状态不能替代运行时授权。提前退出、硬上限或带风险继续时，必须把残余风险传给下游。
