---
name: vue-best-practices
description: 新增、修改或审查 Vue 3 组件、响应式行为、组件通信或组合函数时，按改动选择相应参考。
license: MIT
metadata:
  author: github.com/vuejs-ai
  version: "19.0.1"
---

# Vue 3 开发与审查

默认用 Composition API 和 `<script setup lang="ts">`。项目明确使用 Options API 或 JSX 时查对应专项技能。沿用仓库组件、权限、i18n 和设计令牌。单纯文案或样式改动无需预读 Vue 机制文档。

## 按改动选择参考

| 改动 | 关注点与参考 |
| --- | --- |
| 派生值、监听、副作用、状态失效 | [响应式](references/reactivity.md)，状态保持单一来源，派生值优先用 computed，副作用按生命周期清理 |
| 模板、列表、条件渲染、`v-html` | [单文件组件](references/sfc.md)，遵守 script、template、style 顺序及模板安全约束 |
| props、事件、双向绑定、跨层依赖 | [组件数据流](references/component-data-flow.md)，显式类型和作用域，双向契约才用 v-model |
| 状态所有权、拆分、资源释放 | [组合函数](references/composables.md)，按职责组织，保持共享实例与独立状态的预期寿命 |
| 父级控制布局、属性透传、缓存 | [插槽](references/component-slots.md)、[透传](references/component-fallthrough-attrs.md)、[KeepAlive](references/component-keep-alive.md) |
| 弹层、异步子树、按需加载 | [Teleport](references/component-teleport.md)、[Suspense](references/component-suspense.md)、[异步组件](references/component-async.md) |
| 动效 | [单元素](references/component-transition.md)、[列表](references/component-transition-group.md)、[样式类](references/animation-class-based-technique.md)、[状态驱动](references/animation-state-driven-technique.md) |
| DOM 扩展、动态结构或全局能力 | [指令](references/directives.md)、[渲染函数](references/render-functions.md)、[插件](references/plugins.md)、[状态管理](references/state-management.md) |
| 已定位的渲染瓶颈 | [长列表](references/perf-virtualize-large-lists.md)、[静态子树](references/perf-v-once-v-memo-directives.md)、[热路径组件](references/perf-avoid-component-abstraction-in-lists.md)、[更新频率](references/updated-hook-performance.md) |

## 交付标准

局部修改沿用有效边界。结构性改动按行为和共同维护的约束划分职责，页面负责协调，组件或组合函数负责各自状态、DOM 和清理。单次使用也可以拆分，避免仅为缩短文件而增加转发层。

用代表性操作验证受影响行为。重构要保留未提交编辑、异步清理和跨组件操作，例如保存前提交草稿。性能调整以实际瓶颈和正确性验证为依据。
