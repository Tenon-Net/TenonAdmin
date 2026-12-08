# SensitiveText 敏感文本受控揭敏

受权限与审计约束的敏感字段展示组件：默认只渲染脱敏字符串且不提供复制入口；具备揭敏能力时可按需揭示明文、附带 `CopyText` 一键复制，并在超时或行数据切换时自动收起明文。

## Props

| 名称 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `value` | `string \| null` | — | 展示值；配合 `reveal` 使用时传后端脱敏值，仅配合 `maskKind` 时可传前端待脱敏明文 |
| `maskKind` | `'phone' \| 'email' \| 'idCard' \| 'bankCard' \| 'name' \| 'generic'` | — | 本地脱敏类别（未传 `reveal` 时使用 `@/utils/maskText` 自动脱敏） |
| `canReveal` | `boolean` | `true` | 是否显示揭敏按钮（通常由 `authStore.hasPerm(...)` 传入） |
| `reveal` | `() => Promise<string \| null \| undefined>` | — | 受审计的异步揭敏请求；提供时优先于 `maskKind` |
| `copyable` | `boolean` | `true` | 揭敏后是否显示复制按钮（未揭敏态永远不可复制） |
| `autoHideMs` | `number` | `30000` | 揭敏后自动隐藏毫秒数，`<= 0` 关闭自动隐藏 |
| `placeholder` | `string` | `'—'` | 空值占位符 |
| `monospace` | `boolean` | `true` | 是否使用等宽字体 |

## 用法

```vue
<!-- 后端分页已脱敏 + 独立审计揭敏接口（用户管理页写法） -->
<SensitiveText
  :key="`phone-${String(row.id)}`"
  :value="row.phone"
  :can-reveal="authStore.hasPerm('GET:/api/v1/sys/user/{id}/sensitive')"
  :reveal="async () => (await userApi.revealSensitive(row.id)).phone"
/>

<!-- 纯前端本地脱敏与明文切换 -->
<SensitiveText value="11010119900101123X" mask-kind="idCard" />
```
