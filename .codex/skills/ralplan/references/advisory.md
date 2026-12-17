# Advisory 合同

`--advisory` 仅用于显式独立建议，不能与 Autopilot、Pipeline、Team、Ralph、Ultragoal、执行 flags 或未知 flags 组合；激活需 canonical session、root thread 和 turn identity。

它仍顺序执行 Planner → Architect → Critic，把计划和两份审查绑定到精确 bytes 与一个 tracker iteration，然后以 `active:false` 返回。它不产生 `PreToolUse` 允许/阻止决定，不完成 host gate，不授权执行，也不抑制无关 host 行为。终态必须显式记录 consensus gate、host verification、execution handoff 为 `false`。

后续明确执行请求可提供非权威路由上下文，但不能改写 advisory 终态或自动 handoff。引用、代码、示例、文档、问题、否定或模糊赞同均不是执行授权。

`approved+proven` 要求完整生命周期 digest 和写后重验。Administrative abandonment 追加独立、byte-bound、幂等事件，不改写原 closeout journal。本地文件、prompt、session/thread、tracker 或 observability 不得冒充 host receipt。Darwin 每个证据产物上限 128 KiB，其他支持平台上限 8 MiB。
