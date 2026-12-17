---
name: hud
description: "[OMX] 查看或配置 Codex 状态栏与 OMX 编排 HUD；不会启动工作流。"
role: "display"
scope: ".omx/**"
---

# HUD

HUD 有两层：

- Codex 内置 status line：`~/.codex/config.toml` 的 `[tui] status_line`，显示 model、branch、context 等实时信息。
- `omx hud`：只读展示 `.omx/` 中已有的编排状态、turns 和活动。旧模式名称只是已有记录，不能据此激活工作流。

Layer 2 只在支持的 attached OMX CLI surface 使用；Codex App/tmux 外改用可用的原生状态/配置，不伪造 HUD。无活动模式是正常结果，不为填充 HUD 启动流程。

## 常用操作

```text
omx hud                 当前状态
omx hud --watch         每秒刷新
omx hud --json          机器可读状态
omx hud --preset=minimal|focused|full
```

`omx setup` 可配置两层，默认 preset 为 `focused`，写入 `.omx/hud-config.json`；状态栏变化通常需重启一次 Codex CLI。只改 preset 时无需重跑 setup。

内置 status line 仅使用当前 Codex CLI 支持的 item，例如 `model-with-reasoning`、`git-branch`、`context-remaining`、limits、token counts、version 和 session id。编辑前先检查现有配置与版本，保留无关项。

## 完成标准

- 查看请求返回当前 HUD/idle 状态；配置请求只修改选定层并验证配置可读。
- 若不显示，核对 Codex CLI 版本、`[tui] status_line`、`.omx/hud-config.json` 和是否已重启；不要用启动工作流作为诊断步骤。

Task: {{ARGUMENTS}}
