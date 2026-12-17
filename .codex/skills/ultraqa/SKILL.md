---
name: ultraqa
description: "[OMX] 对可运行行为执行显式 opt-in 的对抗性动态 E2E QA；普通 lint/build/test 不自动触发。"
---

# UltraQA

仅在用户显式调用 UltraQA 或要求对可运行行为做 hostile/adversarial 动态端到端验证时使用。输入包括目标、变更范围、验收、可运行命令/服务、已有测试和清理路径。`continue` 从当前已验证步骤继续，不重启发现。

## 循环（最多 5 次）

1. 定义目标、成功标准、安全边界、stop condition 和 scenario matrix。
2. 按 `--tests|--build|--lint|--typecheck|--interactive|--custom` 运行 baseline，并验证退出码和真实产物，而非只读成功文本。
3. 执行适用的动态对抗场景并记录 setup、预期、实际、证据与 cleanup。场景选择和报告字段见 [对抗矩阵与证据](references/adversarial-matrix.md)。
4. Baseline、对抗场景、证据和 cleanup 全过才通过；否则诊断根因/用户影响/安全影响，精确修复并重跑受影响场景。
5. 每轮清理临时 harness、fixtures、日志、进程和失败实验。相同失败 3 次、达到第 5 轮、安全边界或环境阻塞时准确停止。

## 安全与状态

- 禁止破坏性命令、秘密外泄、credential dumping、生产写入或无界进程/等待；危险场景记录 blocked 并使用安全替代。
- 保留无关 dirty work。临时 harness 使用有界 runtime、项目原生工具和非插值写入；隔离 probe 清除 `OMX_ROOT`/`OMX_STATE_ROOT`。Harness setup failure 与产品缺陷分开，先修 harness 并重跑。
- 只通过 `omx state write/read/clear --input '{"mode":"ultraqa",...}' --json` 维护 planning/qa/adversarial-e2e/diagnose/fix/cleanup/complete 状态。终止前清理临时产物和精确模式状态，不影响其他模式。
- 不因一次 flaky green 宣称通过；重试有上限并记录聚类证据。

## 完成标准

- Baseline 与适用对抗矩阵均通过，退出码、输出、artifacts 和 cleanup 有当前证据。
- 修复有回归证据，worktree 前后状态和残余风险已报告。
- 只有全通过时输出 `ULTRAQA COMPLETE: Goal met after N cycles`；否则使用精确的 `STOPPED/BLOCKED/ERROR` 状态、owner 和下一安全步骤。

Task: {{ARGUMENTS}}
