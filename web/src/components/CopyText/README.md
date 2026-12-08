# CopyText 行内复制文本

轻量行内文本展示 + 一键复制按钮（`navigator.clipboard` 主路 + `textarea` 降级兼容），复制成功后图标切为对勾 1.5s 并自动清理定时器；按钮默认阻止点击冒泡（`@click.stop`），可直接嵌入表格单元格或可点击列表行。

## Props

| 名称 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `value` | `string \| number \| null` | — | 展示文本；与 `copyValue` 均为空时只渲染 `placeholder` |
| `copyValue` | `string \| number \| null` | — | 实际复制的文本；未传时默认复制 `value` |
| `placeholder` | `string` | `'—'` | 空值占位符 |
| `truncate` | `boolean` | `false` | 超长文本单行省略 |
| `monospace` | `boolean` | `false` | 使用等宽字体展示 |
| `showMessage` | `boolean` | `false` | 复制成功后是否额外弹出 `message.success` |
| `tooltip` | `string` | — | 复制按钮默认提示文本 |

## Events

| 事件 | 参数 | 说明 |
|---|---|---|
| `copied` | `(text: string)` | 复制成功后触发 |
| `error` | `()` | 剪贴板写入与降级方案均失败时触发 |

## 用法

```vue
<CopyText :value="row.account" monospace />
<CopyText :value="shortId" :copy-value="fullId" show-message />
```
