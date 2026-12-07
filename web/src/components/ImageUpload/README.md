# ImageUpload

图片卡片墙与头像裁剪上传组件。内部走 `fileApi.upload` 上传并返回后端签发的 `viewUrl`，内置零第三方依赖的 HTML5 Canvas 裁剪弹窗（`ImageCropModal`）、灯箱预览（支持左右切换）与多图按钮/拖拽排序。

## Props（`v-model:value`）

| 属性 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `value` | `string \| string[] \| null` | `null` | 单图模式传 `string \| null`，`multiple=true` 时传 `string[]` |
| `multiple` | `boolean` | `false` | 是否开启多图卡片墙模式 |
| `maxCount` | `number` | 单图 `1` / 多图 `9` | 最大图片数量 |
| `maxSizeMb` | `number` | `5` | 单张图片大小上限（MB） |
| `accept` | `string` | `'image/png,image/jpeg,image/webp,image/gif'` | 文件选择与前端校验白名单 |
| `shape` | `'card' \| 'circle'` | `'card'` | 卡片墙或圆形头像形态 |
| `size` | `number` | `card` `88` / `circle` `56` | 卡片边长或头像直径（px） |
| `placeholderText` | `string` | — | 头像空态首字母兜底 |
| `disabled` | `boolean` | `false` | 只读禁用（保留灯箱预览） |
| `sortable` | `boolean` | `true` | 多图模式是否允许左右移动/拖拽排序 |
| `crop` | `boolean` | `false` | 上传前打开 Canvas 裁剪弹窗 |
| `aspectRatio` | `number` | `1` | 裁剪框宽高比 |
| `cropShape` | `'rect' \| 'round'` | 随 `shape` 自动推断 | 裁剪遮罩形态 |
| `cropOutputSize` | `number` | `512` | 导出长边像素上限 |
| `cropOutputType` | `'image/png' \| 'image/jpeg' \| 'image/webp'` | `'image/png'` | 导出 MIME（默认 PNG，兼容内核默认后缀白名单） |
| `upload` | `(file: File) => Promise<string>` | `fileApi.upload` | 自定义上传回调（单测或特殊网关可覆盖） |

## Emits

| 事件 | 载荷 | 说明 |
|---|---|---|
| `update:value` | `string \| string[] \| null` | 图片列表变化 |
| `uploaded` | `FileUploadOutput` | 默认 `fileApi.upload` 成功后触发 |
| `loadingChange` | `boolean` | 上传起止状态变化 |

## 用法

```vue
<!-- 个人头像裁剪上传 -->
<ImageUpload v-model:value="form.avatar" shape="circle" :size="56" crop :placeholder-text="initial(form.name)" />

<!-- 商品/素材多图卡片墙（支持排序与灯箱） -->
<ImageUpload v-model:value="form.banners" multiple :max-count="6" :aspect-ratio="16 / 9" crop />
```
