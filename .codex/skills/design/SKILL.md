---
name: design
description: "[OMX] 为产品、UI/UX 或前端决策创建或刷新仓库根 DESIGN.md 真源；像素匹配使用 visual-ralph。"
---

# Design

用于需要持久设计 brief、设计系统决策或前端实现约束的任务。不要用于纯截图比较、已有视觉基线的像素匹配（用 `$visual-ralph`），或没有用户界面影响的后端任务。

## 工作流

1. 检查并引用现有 `DESIGN.md`、产品/UX 文档、routes/pages/components、theme/tokens、assets、截图/原型、Storybook/Playwright 基线及 accessibility/responsive/i18n/platform 约束。区分观察、推断与缺失证据。
2. 只询问仓库无法回答且会改变设计的缺口，例如 users/jobs、目标/non-goals、品牌禁区、主流程、无障碍/设备/浏览器目标或不可访问资产。无法取得答案时记录假设和 open question，不机械阻塞。
3. 创建或刷新根 `DESIGN.md`；保留有效内容、消除矛盾、标记未知，并按 [DESIGN.md 合同](references/design-contract.md) 保持可执行。
4. 实施决策前引用相关章节并复用已有组件/tokens。实现暴露矛盾时更新合同或添加 open question，不另建平行设计系统。
5. 普通前端工作交接相关章节、仓库证据和验收标准；视觉参考、图片或 live URL 匹配交给 `$visual-ralph`，`DESIGN.md` 只作背景，批准的视觉 baseline 才是 verdict target。

## 完成标准

- 设计文档、资产、组件和截图已检查或明确记为不存在。
- 缺口已回答、转为显式假设或列入带 owner/impact 的 open questions。
- 根 `DESIGN.md` 满足合同且建议可追溯到其章节。
- Visual Ralph 交接与设计治理边界清楚。

Task: {{ARGUMENTS}}
