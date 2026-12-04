# Issue tracker: GitHub

本仓 Issues 与 PRD 托管在 GitHub Issues，统一通过 `gh` CLI 操作（在克隆目录内自动从 `git remote -v` 推断仓库）。

## 常用操作

- **创建 Issue**：`gh issue create --title "..." --body "..."`（多行正文用 heredoc）。
- **查看 Issue**：`gh issue view <number> --comments`（需要结构化筛选时配 `--json` + `jq`）。
- **列出 Issue**：`gh issue list --state open --json number,title,body,labels,comments --jq '[.[] | {number, title, body, labels: [.labels[].name], comments: [.comments[].body]}]'`，按需加 `--label` / `--state`。
- **评论 / 标签 / 关闭**：`gh issue comment <number> --body "..."`、`gh issue edit <number> --add-label "..." --remove-label "..."`、`gh issue close <number> --comment "..."`。

GitHub 的 Issue 与 PR 共用编号空间；遇到裸 `#42` 时先查 `gh issue view 42`（或 `gh pr view 42`）确认类型。技能中提到的「发布到 issue tracker」对应创建 GitHub Issue，「读取对应工单」对应 `gh issue view <number> --comments`。

## Pull requests as a triage surface

**PRs as a request surface: no.** _(`/triage` 读取此开关；本仓不将外部 PR 当作需求工单流转。)_

## Wayfinding operations

供 `/wayfinder` 使用：**Map** 是带 `wayfinder:map` 标签的总控 Issue，**Child ticket** 是其子问题工单。

- **Map**：`gh issue create --label wayfinder:map`，承载 Destination / Notes / Decisions so far / Not yet specified / Out of scope。
- **Child ticket**：优先关联为 GitHub sub-issue（不可用时退回在 Map 正文维护任务列表，并在子工单首行写 `Part of #<map>`）。标签使用 `wayfinder:<type>`（`research` / `prototype` / `grilling` / `task`）。
- **Blocking**：优先使用 GitHub 原生依赖 `gh api --method POST repos/<owner>/<repo>/issues/<child>/dependencies/blocked_by -F issue_id=<blocker-db-id>`（`<blocker-db-id>` 取自 `gh api repos/<owner>/<repo>/issues/<n> --jq .id` 数值数据库 ID，而非 `#number` 或 `node_id`）；不可用时退回子工单首行 `Blocked by: #<n>`。所有前置工单关闭即解除阻塞。
- **Frontier query**：查询 Map 下未关闭的子工单，排除仍有未关闭阻塞项（`issue_dependencies_summary.blocked_by > 0` 或未关 `Blocked by`）或已有受理人的工单，按 Map 顺序取第一条。
- **Claim**：`gh issue edit <n> --add-assignee @me`。
- **Resolve**：`gh issue comment <n> --body "<answer>"` → `gh issue close <n>` → 将一句结论摘要与链接追加到 Map 的 `Decisions so far`。
