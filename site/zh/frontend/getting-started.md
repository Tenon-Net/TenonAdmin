# Vue 单页快速上手

如果不改后端代码，直接复用现有的岗位分页接口，几分钟就能在 Vue 模板里跑通一个只读的「岗位预览」页面，快速熟悉页面文件、动态菜单、API 封装和角色授权这几个连接点。如果需要从建表、写接口到完整增删改查的一整套流程，请直接查看 [新增 Vue 业务页面](/zh/guide/frontend-page)。

## 准备环境

在仓库根目录分别启动后端示例宿主和 Vue 前端模板：

```bash
dotnet run --project backend/samples/MinimalHost
```

```bash
npm --prefix web install
npm --prefix web run dev
```

Vue 开发服务器默认监听 `http://localhost:5175`（实际地址以终端输出为准）。使用后端首次启动时控制台打印的管理员账号登录，进入主界面后可以看到顶部应用栏、左侧菜单和主内容区：

[![Vue 管理后台界面](/screenshots/vue-admin.png)](/screenshots/vue-admin.png)

先打开左侧的**岗位管理**。如果列表为空，新建一条测试岗位并记住名称，稍后用来确认新页面已经真正接通了后端接口。

## 会用到的四个位置

整个过程只涉及下面四处：

| 位置 | 作用 | 本次操作 |
| --- | --- | --- |
| `web/src/views/` | 存放业务页面组件 | 新建页面文件 |
| `web/src/api/index.ts` | 按业务域封装后端接口调用 | 直接复用 `positionApi.page` |
| `web/src/api/schema.d.ts` | 从后端 OpenAPI 自动生成的类型定义 | 只读，不要手工修改 |
| 系统管理 → 菜单管理 | 将页面文件绑定为可访问的动态路由 | 新增一条菜单 |

TenonAdmin 不需要为每个业务页手写静态路由。菜单记录里填写的组件路径，会在登录后自动映射到 `web/src/views/` 下对应的 `.vue` 文件。

## 第一步：新建静态页面

新建文件 `web/src/views/example/position-preview/index.vue`：

```vue
<script setup lang="ts">
import { NCard } from 'naive-ui'
</script>

<template>
  <n-card title="岗位预览">
    页面文件已经被 Vue 加载。
  </n-card>
</template>
```

先不接接口，用这段最小代码确认动态菜单和组件路径已经打通。

## 第二步：在菜单管理中配置路由

打开**系统管理 → 菜单管理**，在当前应用下新增一条菜单：

| 字段 | 填写内容 |
| --- | --- |
| 类型 | 菜单 |
| 名称 | 岗位预览 |
| 路由路径 | `/example/position-preview` |
| 组件路径 | `example/position-preview/index` |

组件路径不带 `web/src/views/` 前缀，也不带 `.vue` 后缀。保存后刷新浏览器，让前端重新拉取菜单树并注册动态路由。点击侧边栏里的「岗位预览」，页面应显示「页面文件已经被 Vue 加载。」。

如果页面提示缺少视图组件，请核对下面三处路径是否一致：

```text
菜单组件路径: example/position-preview/index
实际文件位置: web/src/views/example/position-preview/index.vue
浏览器路由:   /example/position-preview
```

## 第三步：接入岗位分页接口

确认静态页面能正常打开后，将 `web/src/views/example/position-preview/index.vue` 替换为以下完整代码：

```vue
<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { NAlert, NButton, NCard, NList, NListItem, NSpin } from 'naive-ui'
import { positionApi } from '@/api'
import type { SysPosition } from '@/types/api'
import { translateError } from '@/utils/error'

const rows = ref<SysPosition[]>([])
const loading = ref(false)
const error = ref('')

async function load() {
  loading.value = true
  error.value = ''
  try {
    const page = await positionApi.page({ page: 1, pageSize: 20 })
    rows.value = page.items
  } catch (e) {
    error.value = translateError(e)
  } finally {
    loading.value = false
  }
}

onMounted(load)
</script>

<template>
  <n-card title="岗位预览">
    <template #header-extra>
      <n-button :loading="loading" @click="load">刷新</n-button>
    </template>
    <n-alert v-if="error" type="error">{{ error }}</n-alert>
    <n-spin v-else :show="loading">
      <n-list bordered>
        <n-list-item v-for="row in rows" :key="row.id">
          {{ row.name }} · {{ row.code || '-' }}
        </n-list-item>
      </n-list>
    </n-spin>
  </n-card>
</template>
```

刷新页面后，列表会显示刚才准备好的岗位数据。组件里不需要手写 `fetch`、拼接令牌或解包响应结构，直接调用 `positionApi.page()` 就能拿到统一的 `{ items, total }`，认证头、令牌自动刷新、CSRF 校验和错误文案翻译都由底层请求层自动处理。

### 接口类型从哪里来

打开 `web/src/api/index.ts` 搜索 `positionApi`，可以看到分页函数内部调用的是强类型客户端：

```ts
client.GET('/api/v1/sys/position/page', {
  params: { query: { Current, Size, Name, SortField, SortOrder } },
})
```

其中的路径、查询参数和响应类型均来自 `web/src/api/schema.d.ts`。后端接口或 DTO 变更后，在确保后端处于运行状态的前提下，执行以下命令重新同步类型：

```bash
npm --prefix web run gen:api
```

该命令默认从 `http://localhost:5100/openapi/v1.json` 拉取契约（支持通过环境变量 `TENON_API_TARGET` 指定其他后端地址）。生成后运行类型检查即可立刻发现不匹配的调用处，切勿手工修改 `schema.d.ts`。

## 第四步：给普通角色分配权限

超级管理员默认拥有全部权限。若要让普通角色也能访问这个页面，需要在角色授权中同时勾选两项：

1. 刚才新增的「岗位预览」菜单；
2. 现有的岗位查询接口权限 `GET:/api/v1/sys/position/page`。

[![角色权限配置界面](/screenshots/role-permissions.png)](/screenshots/role-permissions.png)

如果只勾选了菜单而没有勾选接口权限，用户虽然能在侧边栏看到菜单入口，但进入页面发请求时仍会被后端返回 403 拒绝。退出当前账号并用该普通角色重新登录，确认菜单可见且列表正常加载；再撤掉接口权限重新验证，确认接口返回 403。前端控制菜单和按钮显示只用于优化体验，后端校验才是最终的权限边界。

## 验收检查

完成上述步骤后，可以按以下清单逐项确认：

- 从侧边栏点击「岗位预览」，能正常显示岗位列表；
- 复制当前浏览器地址并按 F5 刷新，页面仍回到「岗位预览」而不是 404；
- 在开发者工具网络面板中可以看到请求发往 `/api/v1/sys/position/page`；
- 普通角色在拥有查询权限时加载成功，撤销查询权限后收到 403；
- 在仓库根目录执行代码检查和类型检查全部通过：

```bash
npm --prefix web run lint
npm --prefix web run typecheck
```

## 下一步阅读

| 想了解的内容 | 推荐页面 |
| --- | --- |
| 从后端接口到前端增删改查的完整开发流程 | [新增 Vue 业务页面](/zh/guide/frontend-page) |
| 目录分工、启动装配顺序与开发代理 | [项目结构与启动](/zh/frontend/structure) |
| 菜单树如何映射为动态路由及页面缓存 | [路由与动态菜单](/zh/frontend/routing) |
| 多应用门户选择与路由守卫拦截流程 | [多应用门户与路由守卫](/zh/frontend/portal-guards) |
| 请求拦截、401 自动刷新与 403 二次认证 | [HTTP 请求层](/zh/frontend/request) |
| 响应解包、长整型 ID 与错误码多语言翻译 | [响应契约与错误码](/zh/frontend/api-contract) |
| 按钮级权限控制与 `v-auth` 指令 | [前端权限](/zh/frontend/permission) |
| 多语言词典组织与页面文案国际化 | [国际化](/zh/frontend/i18n) |
| 主题色、暗黑模式与离线图标使用 | [主题与图标](/zh/frontend/appearance) |
