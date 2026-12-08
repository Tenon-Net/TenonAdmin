# 权限控制

Vue 模板里的权限控制用于按当前用户的接口权限隐藏或禁用按钮，让没有权限的用户看不到无法执行的操作入口；真正的安全拦截由后端 `[RolePermission]` 过滤器负责，前端隐藏不能替代服务端鉴权。

## 快速上手：两种常见写法

模板中所有按钮权限都基于同一份权限判定逻辑，按使用位置分为两种写法：

| 场景 | 推荐方式 | 无权限时的表现 |
| --- | --- | --- |
| `<template>` 里的工具栏按钮、区块入口 | `v-auth` 指令 | 通过 `display: none` 隐藏节点 |
| 表格操作列 `render` 函数、下拉菜单项 | `authStore.hasPerm(code)` | 返回 `null` 不渲染，或过滤菜单项 |
| 状态开关（如启用 / 停用） | `:disabled="!authStore.hasPerm(code)"` | 保持可见但置灰不可点击 |

## 模板中的 `v-auth` 指令

`web/src/main.ts` 已全局注册 `v-auth` 指令（源码见 `web/src/directives/auth.ts`），在任意组件模板中都可以直接使用。

### 单码与多码组合

- **单个权限码**：传入接口权限码字符串，命中即显示。
- **数组（默认 OR 逻辑）**：命中数组中的任意一个权限码即显示。
- **数组 + `.and` 修饰符（AND 逻辑）**：必须同时拥有数组中的全部权限码才显示。

```vue
<template>
  <!-- 单码：拥有新增用户权限时显示 -->
  <n-button v-auth="'POST:/api/v1/sys/user'" type="primary" @click="openAdd">
    {{ t('common.add') }}
  </n-button>

  <!-- 多码 OR：拥有新增或编辑权限之一即显示 -->
  <n-button v-auth="['POST:/api/v1/sys/user', 'PUT:/api/v1/sys/user/{id}']">
    {{ t('common.manage') }}
  </n-button>

  <!-- 多码 AND：同时拥有导出与查询权限时才显示 -->
  <n-button v-auth.and="['GET:/api/v1/sys/user/page', 'GET:/api/v1/sys/user/export']">
    {{ t('common.export') }}
  </n-button>
</template>
```

### 为什么隐藏而不是移除 DOM

`v-auth` 挂载时会用 `watchEffect` 持续监听 `authStore.hasPerm()` 的结果：

```ts
export const vAuth: Directive<HTMLElement, string | string[]> = {
  mounted(el, binding) {
    const auth = useAuthStore()
    const need = binding.value
    const mode = binding.modifiers.and ? 'every' : 'some'
    const stop = watchEffect(() => {
      const ok = Array.isArray(need) ? need[mode]((c) => auth.hasPerm(c)) : auth.hasPerm(need)
      el.style.display = ok ? '' : 'none'
    })
    stopHandles.set(el, stop)
  },
  unmounted(el) {
    stopHandles.get(el)?.()
    stopHandles.delete(el)
  },
}
```

无权限时指令将元素样式设为 `display: none`，而不是直接从 DOM 树中移除。这样做的好处是：当用户在运行时刷新权限或切换角色后，原本隐藏的按钮能立刻恢复显示。也正因为元素仍留在 DOM 中，用户通过浏览器开发者工具依然能看到节点，所以前端权限只负责界面展示，最终的越权拦截始终依赖后端 `[RolePermission]`。

## 脚本与渲染函数中的 `authStore.hasPerm()`

在 `ProTable` 的列 `render` 函数或 TypeScript 逻辑里无法写模板指令，直接调用 `useAuthStore().hasPerm(code)` 即可。

### 表格行内操作按钮

以用户管理页（`web/src/views/system/user/index.vue`）的操作列为例，有权限才创建按钮节点，无权限返回 `null`：

```ts
const authStore = useAuthStore()

render: (r) =>
  h(NSpace, { size: 4, wrap: false }, () => [
    authStore.hasPerm('PUT:/api/v1/sys/user/{id}')
      ? h(NButton, { size: 'small', quaternary: true, onClick: () => openEdit(r) }, () => t('common.edit'))
      : null,
    // 超级管理员行禁止删除，普通行按删除权限显隐
    r.isSuperAdmin || !authStore.hasPerm('DELETE:/api/v1/sys/user/{id}')
      ? null
      : h(
          NPopconfirm,
          { onPositiveClick: () => remove(r) },
          {
            trigger: () => h(NButton, { size: 'small', quaternary: true, type: 'error' }, () => t('common.delete')),
            default: () => t('user.deleteConfirm', { name: r.name }),
          },
        ),
  ])
```

### 下拉菜单项过滤

当操作较多收进「更多」下拉菜单时（参考 `web/src/views/system/org/index.vue`），先逐项过滤权限；如果过滤后一项不剩，就不渲染整个下拉菜单：

```ts
const dropdownOptions = [
  authStore.hasPerm('POST:/api/v1/sys/org/add') ? { key: 'addChild', label: t('org.addChild') } : null,
  authStore.hasPerm('POST:/api/v1/sys/org/{id}/copy') ? { key: 'copy', label: t('org.copy') } : null,
  authStore.hasPerm('DELETE:/api/v1/sys/org/{id}') ? { key: 'delete', label: t('common.delete') } : null,
].filter((item) => item !== null)

// 至少保留一个可用菜单项时才渲染下拉触发器
dropdownOptions.length ? h(NDropdown, { options: dropdownOptions, onSelect }) : null
```

### 状态开关优先置灰

启停状态这类信息即使无权操作，用户通常也需要知道当前是「启用」还是「停用」。把权限判断绑在 `disabled` 上，既展示状态，又阻止误操作：

```ts
h(StatusSwitch, {
  value: r.enabled,
  // 超级管理员不可停用，防止误操作导致无法登录；无启停权限时同样置灰
  disabled: r.isSuperAdmin || !authStore.hasPerm('PUT:/api/v1/sys/user/{id}/enabled'),
  request: (next: boolean) => userApi.setEnabled(r.id, next),
})
```

### `hasPerm()` 的三条判定规则

`v-auth` 和业务脚本共用同一个 getter（源码见 `web/src/stores/auth.ts`）：

```ts
hasPerm(state): (code: string) => boolean {
  return (code) => (state.isSuperAdmin ? true : state.permissionsLoaded && state.permissionCodes.includes(code))
}
```

判定按以下顺序生效：

1. **超级管理员（`isSuperAdmin === true`）**：直接返回 `true`，与后端超级管理员标识（`sadm`）的放行规则保持一致。
2. **权限未加载完成（`permissionsLoaded === false`）**：一律返回 `false`。路由守卫在进入业务页前会等待权限拉取完成；即使处于初始化或状态重置阶段，也会默认隐藏按钮，避免短暂闪现无权操作。
3. **已加载的普通用户**：在 `permissionCodes` 中做精确匹配。空数组表示没有任何接口权限，不会误判为超级管理员。

## 权限码格式与状态存储

### 权限码格式

TenonAdmin 不维护第二套抽象权限标识，权限码直接就是规范化后的后端路由模板，格式为 `{HTTP方法}:/{路由模板}`，例如：

- `GET:/api/v1/sys/user/page`
- `POST:/api/v1/sys/user`
- `PUT:/api/v1/sys/user/{id}`
- `DELETE:/api/v1/sys/user/{id}`

路由里的参数占位段（如 `{id}`）必须与后端控制器路由模板逐字一致，否则无法命中。权限可在后台的角色管理中通过权限树分配：

[![在角色权限树中同时检查菜单与接口权限](/screenshots/role-permissions.png)](/screenshots/role-permissions.png)

如果需要在用户、角色与权限之间双向反查，或并排比对多个角色的差异并批量保存，可在权限视图（`/system/permission-insight`）与角色对比矩阵中操作，详见[权限视图与角色对比矩阵](/zh/guide/permission-insight)。

### 登录态与权限态分离

模板将登录信息与授权信息拆在两个 Pinia store 中，持久化策略各不相同：

- **`user` store（`web/src/stores/user.ts`）**：保存令牌、会话模式和用户资料。Body 会话模式持久化令牌和资料；Cookie 会话模式只持久化 `cookieSession` 标记，访问令牌仅存内存，刷新令牌保存在 HttpOnly Cookie 中。
- **`auth` store（`web/src/stores/auth.ts`）**：保存应用列表（`modules`）、当前应用（`currentModuleId`）、菜单树（`menuTree`）、权限码集合（`permissionCodes`）、加载标记（`permissionsLoaded`）、超管标记（`isSuperAdmin`）和动态路由就绪标记（`routesReady`）。

`auth` store 只持久化 `currentModuleId` 一项，用来在刷新页面后恢复上次所在的应用。权限码、菜单树和 `routesReady` 每次启动都会由 `useModule().enterInitial()` 重新拉取并重建动态路由，避免权限变更后残留旧缓存，也避免刷新后因跳过动态路由注册而落入 404。若初始化阶段任一关键接口失败，有效会话会跳转到错误页提供重试，不会渲染权限残缺的页面。

后端路由归一化规则和 `[RolePermission]` 过滤器详见[请求管线](/zh/backend/request-pipeline)；如需自定义权限计算或会话校验，见[可替换性模型](/zh/backend/replaceability)。

## 上线前自查

验收新页面的权限控制时，准备一个拥有目标权限的账号和一个没有该权限的账号分别测试：

1. 有权限账号应能正常看到工具栏按钮和行内操作，并顺利完成提交。
2. 无权限账号不应看到无权按钮，受保护的状态开关应处于禁用状态，且下拉菜单为空时不应出现空白的「更多」按钮。
3. 使用无权限账号的凭证直接向后端发送对应接口请求，确认服务端返回 HTTP 403，确保真正拦截发生在后端。
