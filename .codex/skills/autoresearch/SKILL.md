---
name: autoresearch
description: "[OMX] 用户要求持久跟踪研究且产物必须通过指定脚本或架构师评审时使用。一般资料查询见 best-practice-research。"
---

用 `$deep-interview --autoresearch` 核对研究目标和评估方式，复用已知条件。研究材料位于 `.omx/specs/autoresearch-{slug}/` 下的 `mission.md`、`sandbox.md`、`result.json`。仅通过原生 hooks 和当前合法会话的状态机制运行，旧 `omx autoresearch` 和 tmux 分屏启动入口已停用。

初始化时按[验证产物契约](references/validators.md)选择一种模式。由宿主在 `.omx/state/.../autoresearch-state.json` 持久化 `validation_mode`、`completion_artifact_path` 和对应的 `mission_validator_command` 或 `validator_prompt`，可记录 `output_artifact_path`。

- `mission-validator-script` 要求产物记录脚本通过。
- `prompt-architect-artifact` 要求架构师批准及输出路径。

成功以对应验证产物为准，不能依据空转次数、停止钩子或自述完成。按用户请求取消或报告真实阻塞。用于共识规划时将通过验证的证据交还 `$ralplan`。
