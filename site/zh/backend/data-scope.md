# 多组织数据权限

同一个客户列表接口，销售员只能看到自己录入的客户，部门主管能看到本部门及下属团队的客户，跨区经理能同时查看华南和华北两个分部。TenonAdmin 通过全局查询过滤器与仓储写路径检查自动完成数据裁剪，业务查询无需按角色手写过滤分支。

## 五种数据范围与合并规则

数据范围配置在角色上（对应表 `sys_role_data_scope`），枚举 `DataScopeType`（`Core/Security/DataScopeType.cs`）定义了五种范围：

| 值 | 枚举名 | 业务含义 |
| --- | --- | --- |
| 1 | `All` | 全部数据，不受机构限制 |
| 2 | `Org` | 本机构，覆盖用户主属机构及全部兼职机构 |
| 3 | `OrgAndChildren` | 本机构及以下，覆盖主属与兼职机构及各自子孙机构 |
| 4 | `Self` | 仅本人，仅限当前用户自己创建的数据 |
| 5 | `Custom` | 自定义机构，显式指定一组机构 ID |

一个用户可以同时拥有多个角色，也可以通过兼职机构关联表 `sys_user_org`（`SysUserOrg`，支持指定兼职岗位 `PositionId`）同时挂靠多个部门，生效范围按**取并集（取最宽）**的规则合并：

- 只要任一启用角色是 `All`，该用户就不受机构限制，可查看全部数据。
- 否则汇总各角色对应的机构 ID 集合：`Org` 加入主属机构（`SysUser.OrgId`）与全部兼职机构，`OrgAndChildren` 展开主属及兼职机构与各自全部下级机构，`Custom` 加入配置的机构集合。
- 若任一启用角色是 `Self`，再附加「本人创建」维度，与上面的机构集合取并集。
- `SysUser.OrgId` 依然作为新建业务数据的 `CreateOrgId` 归属锚点与用户管理边界基准；按机构筛选用户列表时会同时命中主属与兼职归属，删除机构或职位前会校验兼职占用并在回收站彻底删除时清理关联行。

举例说明不同角色访问同一张客户表时的结果：

- **销售员工**：仅拥有 `Self` 角色，只能看到 `CreateUserId` 等于自己的客户。
- **部门主管**：拥有 `OrgAndChildren` 角色，能看到本部门及其所有下级团队创建的客户。
- **跨区经理**：身兼两个角色，一个是 `Org`（主属「华东分部」），另一个是 `Custom`（指定「华南分部」与「华北分部」）。合并后的可见范围是这三个分部的并集；由于未分配 `Self` 角色，不包含「仅本人创建」这一补充条件。

::: tip 未配置范围时的默认策略
如果用户没有任何启用角色，或角色未配置任何数据范围，内核会默认收敛为「仅本人」（机构集为空、`IncludeSelf = true`），而不是放开全部数据，避免权限遗漏造成数据泄露。
:::

## 业务实体如何接入

让一张业务表受多组织数据权限保护，只需两步：

### 第一步：继承带机构归属字段的基类

需要机构隔离且支持软删除的业务表继承 `DataEntity`，需要机构隔离且走物理删除的表继承 `OrgAuditEntity`。两个基类都实现了 `IOrgScoped` 接口并包含归属机构字段 `CreateOrgId`：

```csharp
[SugarTable("biz_customer")]
public class Customer : DataEntity
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
}
```

不需要机构隔离的全局表（如字典、系统配置、机构树自身）继续继承 `BaseEntity`，不会受到数据范围过滤器影响。

### 第二步：通过 `IRepository<T>` 编写普通查询

业务服务无需手写任何机构判断，正常查询即可：

```csharp
public class CustomerService(IRepository<Customer> repo) : ICustomerService
{
    public Task<List<Customer>> ListActiveAsync() =>
        repo.AsQueryable()
            .Where(c => c.Status == 1)
            .OrderByDescending(c => c.CreateTime)
            .ToListAsync();
}
```

请求到达后，内核会自动按当前用户的生效范围在最终 SQL 中追加过滤条件（如 `AND (CreateOrgId IN (...) OR CreateUserId = ...)`）。参考项目 [tenon-example](https://github.com/Tenon-Net/tenon-example) 中的客户列表采用了相同写法，可直接对照实体定义与查询代码。

### 归属字段 `CreateOrgId` 的自动填充

`CreateOrgId` 记录数据创建时操作人所属的机构，业务代码插入数据时无需手动赋值。`SqlSugarSetup` 中的审计 AOP 会自动从 `ICurrentUser.OrgId`（来自访问令牌的 `org` 声明）读取并填充。

::: warning `CreateOrgId` 为空时的可见性
如果绕过了令牌流程或创建者账号本身未归属任何机构，新插入记录的 `CreateOrgId` 会是 `null`。对于按机构范围（`Org`、`OrgAndChildren`、`Custom`）查询的用户，这类记录不会命中机构集合，因而不可见。请确保需要机构隔离的业务账号均已分配归属机构。
:::

## 双重保护：查询过滤与写路径守卫

数据权限同时覆盖读和写两条路径，避免出现「列表看不见，但拼主键就能改删」的越权漏洞。

### 查询全局过滤器

`SqlSugarSetup` 为所有实现 `IOrgScoped` 接口的实体统一挂载了表过滤器：

```csharp
client.QueryFilter.AddTableFilter<IOrgScoped>(e =>
    scope.Current.IsUnrestricted == true
    || (e.CreateOrgId != null && scope.Current.OrgIds.Contains(e.CreateOrgId.Value))
    || (scope.Current.IncludeSelf == true && e.CreateUserId == scope.Current.UserId));
```

三个分支分别对应不受限、按机构集合匹配、以及按本人创建匹配。

::: details 过滤器实现说明
- **按接口匹配**：SqlSugar 的 `AddTableFilter<T>` 只识别接口或精确实体类型，不按基类匹配，因此框架通过 `IOrgScoped` 接口统一覆盖 `DataEntity` 与 `OrgAuditEntity`。
- **布尔比较写法**：`scope.Current` 的属性会在本地求值为常量再拼入 SQL。表达式中显式写成 `== true` 是为了兼容 SQL Server，因为 SQL Server 的 `WHERE` 条件不接受孤立的布尔标量。
:::

### 仓储写路径守卫

SqlSugar 的全局表过滤器只作用于查询（`SELECT`），不会自动作用于按主键执行的更新或删除。为此，`SqlSugarRepository<TEntity>` 在 `UpdateAsync`、`DeleteAsync` 与 `HardDeleteAsync` 执行前内置了写路径范围检查：

1. 针对实现 `IOrgScoped` 的实体，写入前会先执行一次带全局过滤器的存在性查询，确认目标行在当前用户的数据范围内。
2. 如果目标记录属于其他机构，写入会被直接拒绝并返回 0 行受影响记录。

建议业务服务在修改或删除前仍先调用一次 `repo.GetByIdAsync(id)`，当记录不存在或不在权限范围内时返回明确的业务错误提示。

::: warning 绕过仓储直接写库必须自行校验归属
如果业务代码没有经过 `IRepository<T>`，而是直接调用 `Db.Updateable`、`Db.Deleteable` 或执行原生 SQL，仓储的写路径守卫不会生效。这类写操作必须先校验目标记录是否属于当前用户的数据范围。
:::

## 解析缓存与请求上下文

### 范围解析与缓存

`IDataScopeProvider.ResolveAsync(userId)` 负责查询用户角色与机构树，合并生成不可变的 `DataScopeResult` 对象并按用户缓存：

```csharp
public sealed record DataScopeResult
{
    public bool IsUnrestricted { get; init; }
    public IReadOnlyCollection<long> OrgIds { get; init; } = [];
    public bool IncludeSelf { get; init; }
    public long UserId { get; init; }

    public static readonly DataScopeResult Unrestricted = new() { IsUnrestricted = true };
    public static DataScopeResult Restricted(IReadOnlyCollection<long> orgIds, bool includeSelf, long userId) => ...;
}
```

当角色权限、用户角色或机构结构发生变化时，对应缓存会自动失效。`DataScopeResult` 使用 `record` 与 `init` 属性定义，可直接通过 `System.Text.Json` 序列化存入 Redis，在多实例部署下跨节点复用。

### 请求内上下文传递

生效范围通过 `IDataScopeContext` 传递给全局查询过滤器，不同运行环境使用不同实现：

- **HTTP 请求（`HttpContextDataScopeContext`）**：将 `DataScopeResult` 存储在 `HttpContext.Items` 中。这是因为数据范围是在授权过滤器里解析写入的，如果改用 `AsyncLocal`，在异步过滤器 `await` 之后设置的值无法回传到外层管道，后续控制器与服务查询将读不到该范围；挂载在 `HttpContext.Items` 上则整个请求管道都能稳定读取。
- **非 HTTP 场景（`DataScopeContext`）**：后台定时任务、启动初始化与种子写入等无 `HttpContext` 的场景回退到基于 `AsyncLocal` 的实现。未显式设置范围时，`Current` 默认返回 `DataScopeResult.Unrestricted`。

::: warning 自定义业务接口勿只挂 `[Authorize]`
HTTP 请求的数据范围由 `[RolePermission]` 与 `[ActiveSession]` 在授权阶段解析并写入 `IDataScopeContext`。如果自定义业务接口只挂了原生的 `[Authorize]`，不会触发范围写入，查询将落入不受限状态。
:::

## 排查数据范围未生效

用两个数据范围不同的普通账号访问同一列表接口，返回结果应当存在差异；超级管理员或 `All` 范围账号应看到完整数据。如果结果始终一致，请按以下顺序检查：

1. 业务实体是否继承了 `DataEntity` 或 `OrgAuditEntity`（即实现了 `IOrgScoped`）。
2. 数据库中对应记录的 `CreateOrgId` 是否已正确填充，而非全部为 `null`。
3. 接口是否挂载了 `[RolePermission]` 或 `[ActiveSession]`，确保请求进入控制器前已写入 `IDataScopeContext`。
4. 如果列表过滤正常、但更新或删除仍可越权，检查写操作是否绕过 `IRepository<T>` 直接调用了 `Db.Updateable`、`Db.Deleteable` 或原生 SQL。

## 扩展与替换

如果业务需要按其他维度隔离（例如多租户字段或项目组），可以替换 `IDataScopeProvider` 的默认实现。`DataScopeProvider` 的 `ResolveAsync` 与 `ComputeAsync` 均为 `virtual` 方法，既可以继承它只覆写计算逻辑，也可以完全重新实现，并在 `AddTenonAdmin()` 之前注册接管，详见[服务替换](/zh/backend/replaceability)。
