# RegionCascader 省市区级联选择

基于 `@vant/area-data` 的离线省市区行政区划级联选择器：组件首次挂载时通过动态 `import()` 独立分包加载区划数据，兼顾首屏体积与气隙内网离线环境；统一以编码路径数组（`string[] | null`）作为双向绑定值。

## Props

| 名称 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `modelValue` | `string[] \| null` | `null` | 选中区划的编码路径，如 `['330000', '330100', '330106']` |
| `level` | `1 \| 2 \| 3` | `3` | 级联深度：`1` 仅省，`2` 省/市，`3` 省/市/区县 |
| `changeOnSelect` | `boolean` | `false` | 是否允许选中非末级节点 |
| `clearable` | `boolean` | `true` | 是否可清空 |
| `filterable` | `boolean` | `true` | 是否可检索（同时匹配汉字名称与 6 位区划编码） |
| `disabled` | `boolean` | `false` | 是否禁用 |
| `placeholder` | `string` | — | 自定义占位文案，默认随 `level` 取国际化文案 |
| `separator` | `string` | `' / '` | 展示路径分隔符 |
| `expandTrigger` | `'click' \| 'hover'` | `'click'` | 次级菜单展开方式 |
| `options` | `RegionOption[]` | — | 自定义选项树；传入时跳过 `@vant/area-data` 按需加载 |

## Events

| 事件 | 参数 | 说明 |
|---|---|---|
| `update:modelValue` | `(value: string[] \| null)` | 选中变更或清空时触发 |
| `change` | `(value: string[] \| null, options: RegionOption[])` | 选中变更时同步返回对应节点路径 |
| `error` | `(error: unknown)` | 离线区划包动态加载失败时触发 |

## 用法

```vue
<RegionCascader v-model="form.regionCodes" />
<RegionCascader v-model="form.cityCodes" :level="2" change-on-select />
```
