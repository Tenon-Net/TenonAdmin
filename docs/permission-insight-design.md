# 权限视图、反查与角色对比矩阵设计

> 日期：2026-12-04
> 适用范围：`TenonAdmin.Services`、`TenonAdmin.AspNetCore`、`web/`（Vue 3 + Naive UI）、`web-react/`（React 19 + Ant Design 6）

---

## 一、设计目标与核心交互

在多角色 RBAC + 多层级机构数据范围模型下，管理员需要快速看清“某用户挂了哪些角色、最终拥有哪些功能与哪些机构的数据”，以及反查“某页面或按钮究竟通过哪些角色授给了哪些人”。整体采用克制、零干扰的**「一工作台 + 一矩阵 + 三处穿透入口」**设计：

1. **一工作台：权限视图（`/system/permission-insight`）**
   - **顶部单行工具栏**：左侧三档模式切换（`查用户` ｜ `查角色` ｜ `反查权限`）+ 统一搜索框（支持用户、角色、菜单标题与路由权限码 `VERB:/api/...`，按前缀远端联查）+ 按需返回按钮（`Esc`）与轻量 `异常检查` 抽屉入口（平时仅展示异常数字角标，打开时独立按 `overlap` / `noRole` 筛选拉取启用用户，并对超过 30 条的孤立菜单/未绑码按钮列表给出截断提示）。
   - **统一有效权限口径**：用户与角色维度的权限计数统一按「已启用且非目录（`Menu` / `Button`）」统计（`countEffectiveRoleMenus`，概览菜单未加载时回退原始数组长度），确保单角色用户的头部计数与所属角色卡片一致。
   - **左右两栏布局**：
     - **左栏（`TargetSidebar`）**：随顶部模式切换，展示用户分页列表（支持按全部/多角色/无角色筛选与分页加载更多）、角色列表或按模块分组的菜单与按钮树。
     - **右栏主视图**：
       - **关系图（`RelationTree`，默认）**：纯 CSS 正交肘形连线横向结构树，支持明暗双主题与分支展开/折叠：
         - 查用户：`用户` ──▶ `各挂载角色（超管直连全权限模块摘要，无角色明确标示）` ──▶ `模块 / 页面 / 按钮`（多角色重复授予项标注 `×N`，已停用菜单/按钮带虚线与 `已停用` 标记，点击节点可切至对应角色或权限反查）；
         - 查角色：`角色` ──▶ `持有用户` + `授予模块与权限`；
         - 反查权限：`菜单/按钮` ──▶ `授予角色`（卡片展示该角色精确活跃持有人数 `activeHolderCount`） ──▶ `经该角色持有的生效用户`（一屏呈现完整授权链路）；
         - **展示上限提示**：当「查角色」或「反查权限」范围内容纳的持有用户超过服务端 `HolderDisplayLimit = 200` 上限时，前端根据可见总数与已展示人数渲染明确截断提示（`truncatedHoldersNote`）。
       - **权限明细（`PermissionDetailList`）**：按应用模块分组展示页面与行内按钮，直接标注来源角色与 `已停用` 状态标签，支持模块/关键字筛选与「显示未授权」对比开关（停用用户额外说明其静态分配的角色权限项数）。
       - **数据范围（`PermissionDetailList`）**：一行展示合并生效范围结论，下方对「查用户」以及角色 `All` / `Custom` 静态范围在完整 `SysOrg` 树上标记可见/不可见机构与来源规则；对角色 `Org` / `OrgAndChildren` / `Self` / 未配置等动态范围展示运行时规则说明，避免误标全树不可见。
2. **一矩阵：角色权限对比矩阵（`角色管理` 视图切换）**
   - 在 `system/role` 页提供 `[列表视图 | 矩阵对比视图]` 切换：顶部提供**可搜索的多选对比角色选择器**（角色数 `≤ 8` 默认全选，`> 8` 默认优先展示前 6 个启用角色，支持按挑选顺序并排对比与列头快捷移出）；当矩阵存在未保存改动并切回「列表视图」时，通过 `useConfirm().ask` 二次确认防止误丢修改。
   - **节点展示与树交互**：左侧冻结列按「图标标签 + 标题 / 换行完整权限码」两行展示（`overflow-wrap: anywhere` 不做 `...` 截断）；支持 **`[仅看差异行]`**（针对当前选中的对比角色列过滤差异，行首以琥珀色竖条提示分歧行）与未保存改动单元格描边提示。
   - **级联与裁剪语义**：勾选节点时自动级联祖先目录与后代节点；取消节点时连带取消后代，若上级 `Catalog` 目录已无剩余已选子孙则自动向上裁剪，而取消某页面下全部按钮时保留该页面及所属目录；「展开/折叠全部」仅作用于当前筛选下存在子行的节点（无子行时禁用）。
   - 底部悬浮变更条统计修改单元格数与涉及角色数，点击保存通过单次事务批量接口 `PUT /api/v1/sys/role/menus/batch` 原子提交（受 `[RequireReauth]` 与 `EnsureSuperAdmin()` 保护，分批 `PageSize(200)` 写入兼容 SQL Server 2100 参数上限），完成后统一失效受影响用户权限缓存与门户代际。
3. **三处穿透入口**
   - **用户管理**行操作：`查看权限` → `/system/permission-insight?focus=user:{id}`
   - **菜单管理 / 按钮管理抽屉**行操作：`反查授权` → `/system/permission-insight?focus=menu:{id}`
   - **全局命令面板（`Ctrl/Cmd+K`）**：输入 `?` 前缀直接按权限码/关键字快查或打开异常检查抽屉。

---

## 二、后端契约与安全/可替换性边界

### 2.1 可替换性与分层

- 新增契约接口 `IPermissionInsightService` 与默认实现 `PermissionInsightService`（公开类、关键方法均为 `virtual`），在 `ServicesSetup.AddTenonAdminServices()` 通过 `services.TryAddScoped<IPermissionInsightService, PermissionInsightService>()` 注册，消费方在 `AddTenonAdmin()` 前注册自定义实现即可整包替换。
- 批量角色授权方法 `SetRoleMenusBatchAsync` 新增于 `IRbacService`（提供默认接口实现逐条回退到 `SetRoleMenusAsync`，避免破坏已有手写实现 `IRbacService` 的消费方）与 `RbacService`（校验角色与菜单存在性后在 `Db.Ado.UseTranAsync` 单事务内分批删插并统一失效缓存）。
- 不引入任何新的 NuGet 运行时依赖，不修改现有数据库表结构，仅通过 `DefaultMenuSeed` 顺序递增分配内核菜单与按钮权限锚点（`Id = 158..164`，严格落在 `[1, 999]` 内核号段内）。

### 2.2 权限码与菜单种子分配

| Id | ParentId | 类型 | 标题 | 路由 / 权限码 |
| --- | --- | --- | --- | --- |
| `158` | `10`（组织管理） | Menu | 权限视图 | `/system/permission-insight`（组件 `system/permission-insight/index`） |
| `159` | `158` | Button | 权限视图-总览 | `GET:/api/v1/sys/rbac/insight/overview` |
| `160` | `158` | Button | 权限视图-用户检索 | `GET:/api/v1/sys/rbac/insight/users` |
| `161` | `158` | Button | 权限视图-用户查看 | `GET:/api/v1/sys/rbac/insight/user/{id}` |
| `162` | `158` | Button | 权限视图-角色反查 | `GET:/api/v1/sys/rbac/insight/role/{id}` |
| `163` | `158` | Button | 权限视图-菜单反查 | `GET:/api/v1/sys/rbac/insight/menu/{id}` |
| `164` | `87`（角色管理） | Button | 角色-矩阵批量授权 | `PUT:/api/v1/sys/role/menus/batch` |

前端工作台内部及跨模块跳转入口严格按细粒度按钮权限门控（如仅授予角色/菜单反查而未授予用户检索时，不发起 `/insight/users` 请求且隐藏对应模式与钻取动作），避免部分授权管理员触发 `403`。

### 2.3 数据范围隐私隔离与国际化边界

1. **按需分页，不一口气拉全量用户**：`/insight/overview` 只返回模块、菜单树、机构树、角色授权摘要及健康计数；左栏用户列表与顶部用户快查走 `/insight/users` 分页检索接口。
2. **数据范围隔离（QA08）**：
   - 非超管调用 `InspectUserAsync(userId)` 访问超出自身机构范围且非本人（未启用 `IncludeSelf`）的目标用户时，抛出 `ErrorCode.OrgOutOfScope`（`42030`）。
   - 非超管调用 `SearchUsersAsync`、`InspectRoleAsync`、`InspectMenuAsync` 时，返回的用户列表仅保留调用者机构范围内的用户；超出范围的持有者仅统计 `HiddenHolderCount`，不泄露越权用户身份。
   - 已停用菜单或目录节点在 `InspectMenuAsync` 中严格对齐运行时 `RbacPermissionProvider` 语义（有效持有用户数为 `0`，保留静态关联角色供核查）。

---

## 三、双前端架构纪律

- **零代码共享**：`web/`（Vue 3 + Naive UI）与 `web-react/`（React 19 + Ant Design 6）各自独立维护纯函数模型（`insightModel.ts`、`matrixModel.ts`）与组件，均配有独立 Vitest 单元测试。
- **缓存页生命周期隔离**：Vue 端通过 `onActivated` / `onDeactivated` 与路由路径校验、React 端通过 `useCachedPageActive()` 隔离全局 `Escape` 回退热键与查询参数监听，避免多页签缓存态串扰其他页面。
- **路由安全性**：辅助子组件统一放在各自视图目录的 `components/` 下，避免被 `knownPage.ts` / `buildRoutes.tsx` 的 `import.meta.glob` 扫成孤立页面路由。
- **64 位雪花 ID 安全**：所有实体的 `id` 类型均使用 `ApiId`（`number | string`），查询参数与 `Map`/`Set` 索引键统一使用 `String(id)` 归一比较，严禁调用 `Number()` / `parseInt()`。
- **Schema 与语言包同步**：双端 `src/api/schema.d.ts` 通过 `MinimalHost` OpenAPI 生成，严禁手改；双端 `zh-CN.ts` 与 `en-US.ts` 保持键与单花括号 `{param}` 占位符完全镜像对称。
