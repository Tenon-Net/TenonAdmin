---
name: wiki
description: "[OMX] 用户要求在项目 Wiki 中搜索、读取、添加、检查或删除知识条目时使用。"
triggers: ["wiki add", "wiki lint", "wiki query", "wiki read", "wiki delete"]
---

按[命令与页面格式](references/operations.md)选择操作。查询用关键词和标签。默认使用 `omx_wiki/`，仅在该目录不存在时兼容读取旧 `.omx/wiki/`。

只读查询与检查直接读取 Markdown，或选用确认不写日志的工具。当前 OMX CLI 查询和检查会追加日志，刷新会更新索引，写入须在授权范围内。删除页面前确认目标和明确授权。遵循现有 `wiki.autoCapture` 配置，不自行开启记录，不将凭证和隐私写入知识库。
