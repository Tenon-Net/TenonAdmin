---
name: create-adaptable-composable
description: 创建或调整需要同时接受普通值、ref 或 getter 的 Vue 组合函数时，确定输入类型与响应式转换。
license: MIT
metadata:
  author: github.com/vuejs-ai
  version: "17.0.0"
compatibility: Requires Vue 3 (or above) or Nuxt 3 (or above) project
---

# 响应式输入

- 只读值和派生值使用 `MaybeRefOrGetter`，在响应式作用域中用 `toValue()` 读取或用 `toRef()` 创建监听源。
- 可写输入用 `MaybeRef`，区分可回写的 ref 和普通值产生的本地状态。回调、谓词和比较器需要作为函数传递，避免把它们当作 getter 执行。
- 核对普通值、ref 和 getter 中实际承诺支持的输入及后续更新。具体签名见[示例](references/examples.md)。
