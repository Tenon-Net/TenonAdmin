# 调用与留档

- 选择 `$ask claude` 或 `$ask gemini`。旧入口 `$ask-claude`、`$ask-gemini` 已停用，迁移到对应的新入口。
- 直接调用指定 CLI 的非交互咨询模式。先核对当前版本的工具权限、上下文注入与留档行为。仅咨询时隔离工作区并禁用顾问工具，把脱敏后的问题作为独立参数传入。若无法满足内容范围或无留档要求，提供本地分析并说明限制。
- 避免使用本机现有的 `omx ask` 包装器。它会自动保存完整输入和输出至 `.omx/artifacts/<provider>-<slug>-<timestamp>.md`，部分 Issue 措辞还会触发跳过 Claude 权限检查。
- 仅在已获留档授权时，在 `.omx/artifacts/ask-<backend>-<slug>-<timestamp>.md` 保存脱敏后的任务、后端和提示、回答、摘要与后续行动。敏感内容做删节并标注。
