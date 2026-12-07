# RichTextEditor / RichTextView

所见即所得富文本编辑器与只读渲染器，基于 TipTap 3 与 DOMPurify 封装，纯离线运行（零 CDN 依赖）。适用于商品详情、CMS 内容、合同说明等需要 HTML 富文本的场景（通知公告沿用 `MarkdownEditor`）。

## 安全与图片约定

1. **XSS 兜底**：`RichTextEditor` 接收与 `RichTextView` 渲染前均经 `sanitizeRichHtml`（`DOMPurify` 白名单 + URL 协议校验），剔除 `<script>`、内联事件及 `javascript:`/`data:` 等危险 URI。
2. **图片直链**：禁止内联 base64，工具栏选图/粘贴/拖拽图片统一经 `fileApi.upload` 上传并插入后端签名直链 `viewUrl`。
3. **空值归一**：空段落（如 `<p></p>`）会自动归一为空字符串 `''`，方便直接配合表单 `required` 校验。

## RichTextEditor Props（`v-model:value`）

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `value` | `string \| null` | `''` | HTML 内容 |
| `placeholder` | `string` | i18n 默认占位 | 空内容占位提示 |
| `disabled` | `boolean` | `false` | 禁用编辑与工具栏 |
| `readonly` | `boolean` | `false` | 只读展示（隐藏工具栏） |
| `minHeight` | `number` | `220` | 编辑区最小高度（px） |
| `maxHeight` | `number` | — | 编辑区最大高度（超出滚动） |
| `maxLength` | `number` | — | 字符上限（展示底部计数） |
| `maxImageSizeMb` | `number` | `5` | 插入图片单张大小上限（MB） |
| `uploadImage` | `(file: File) => Promise<string>` | `fileApi.upload` | 自定义图片上传回调 |

## RichTextView Props

| 属性 | 类型 | 说明 |
|---|---|---|
| `value` | `string \| null` | 待消毒渲染的 HTML 内容 |

## 用法

```vue
<RichTextEditor v-model:value="form.detailHtml" :min-height="260" :max-length="5000" />
<RichTextView :value="detail.detailHtml" />
```
