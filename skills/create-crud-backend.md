# 创建后端 CRUD (Create Backend CRUD)

为一个已有实体创建完整的后端 CRUD 服务栈。如果实体还没建，先参考 `create-entity.md`。

产出共 6 处文件/改动（以 `Position` 为例说明规则）。

## 第一步：确定模式

- **系统模块**：文件放 `backend/src/TenonAdmin.Services/{Module}/`，Controller 放 `backend/src/TenonAdmin.AspNetCore/Controllers/`，路由 `api/v1/sys/{module}`
- **业务模块**：文件放消费者 Assembly 中，路由 `api/v1/biz/{module}` 或自定前缀

---

## 产出 1：Models（DTO）

文件：`{Module}Models.cs`，放 Service 同目录。

### 规则

- 用 C# `record` 类型，属性 `{ get; init; }`
- 新增/编辑共用同一个 `{Entity}Input` record
- 分页查询用 `{Entity}PageInput : PageInputBase`，只加过滤字段
- `PageInputBase` 已含 `Current`, `Size`, `SortField`, `SortOrder`（在 `TenonAdmin.Core` 命名空间）
- 命名空间与 Service 一致

### 参考模板

```csharp
// 文件: backend/src/TenonAdmin.Services/Position/PositionModels.cs
using TenonAdmin.Core;

namespace TenonAdmin.Services;

public record PositionInput
{
    public string Name { get; init; } = "";
    public string Code { get; init; } = "";
    public int Sort { get; init; }
    public bool Enabled { get; init; } = true;
}

public record PositionPageInput : PageInputBase
{
    public string? Name { get; init; }
}
```

---

## 产出 2：Interface（服务接口）

文件：`I{Module}Service.cs`，放 Service 同目录。

### 规则

- 标准五方法签名：`PageAsync`, `GetAsync`, `AddAsync`, `UpdateAsync`, `DeleteAsync`
- 分页返回 `PagedList<TEntity>`（`TenonAdmin.Core` 命名空间）
- Add 返回 `long`（新 Id）
- Update/Delete 返回 `Task`（无返回值）

### 参考模板

```csharp
// 文件: backend/src/TenonAdmin.Services/Position/IPositionService.cs
using TenonAdmin.Core;

namespace TenonAdmin.Services;

public interface IPositionService
{
    Task<PagedList<SysPosition>> PageAsync(PositionPageInput input);
    Task<SysPosition> GetAsync(long id);
    Task<long> AddAsync(PositionInput input);
    Task UpdateAsync(long id, PositionInput input);
    Task DeleteAsync(long id);
}
```

---

## 产出 3：Service（服务实现）

文件：`{Module}Service.cs`，放 Service 同目录。

### 规则

- **主构造函数注入** `IRepository<TEntity>`（`TenonAdmin.SqlSugar` 命名空间）
- **所有方法 `virtual`**——这是可替换性核心，消费者靠覆写单步来定制
- 错误守卫用 `AdminException.ThrowIf(condition, ErrorCode.Xxx)`
- 唯一性检查（Code 等唯一字段）必须用 `.ClearFilter<ISoftDelete>()` 包含软删行，防止 DB 唯一索引冲突
- 分页用 `.WhereIF(condition, predicate)` 链式过滤 + `.ToPagedListAsync(input, defaultOrder)`
- Get 后判 null → 抛 `ErrorCode.XxxNotFound`
- Delete 是软删（`IRepository.DeleteAsync` 自动软删）

### 参考模板

```csharp
// 文件: backend/src/TenonAdmin.Services/Position/PositionService.cs
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

public class PositionService(IRepository<SysPosition> positions) : IPositionService
{
    public virtual async Task<PagedList<SysPosition>> PageAsync(PositionPageInput input) =>
        await positions.AsQueryable()
            .WhereIF(!string.IsNullOrEmpty(input.Name), p => p.Name.Contains(input.Name!))
            .ToPagedListAsync(input, q => q.OrderBy(p => p.Sort));

    public virtual async Task<SysPosition> GetAsync(long id)
    {
        var position = await positions.GetByIdAsync(id);
        AdminException.ThrowIf(position is null, ErrorCode.PositionNotFound);
        return position!;
    }

    public virtual async Task<long> AddAsync(PositionInput input)
    {
        var code = string.IsNullOrWhiteSpace(input.Code)
            ? Guid.NewGuid().ToString("N")[..10]
            : input.Code;

        // 用户显式填了编码才查重；自动生成的编码由唯一索引兜底
        if (!string.IsNullOrWhiteSpace(input.Code))
            AdminException.ThrowIf(
                await positions.AsQueryable().ClearFilter<ISoftDelete>()
                    .AnyAsync(p => p.Code == code),
                ErrorCode.PositionCodeExists);

        var position = new SysPosition
        {
            Name = input.Name,
            Code = code,
            Sort = input.Sort,
            Enabled = input.Enabled,
        };
        await positions.InsertAsync(position);
        return position.Id;
    }

    public virtual async Task UpdateAsync(long id, PositionInput input)
    {
        var position = await GetAsync(id);
        AdminException.ThrowIf(
            input.Code != position.Code &&
            await positions.AsQueryable().ClearFilter<ISoftDelete>()
                .AnyAsync(p => p.Code == input.Code && p.Id != id),
            ErrorCode.PositionCodeExists);

        position.Name = input.Name;
        position.Code = input.Code;
        position.Sort = input.Sort;
        position.Enabled = input.Enabled;
        await positions.UpdateAsync(position);
    }

    public virtual async Task DeleteAsync(long id)
    {
        await GetAsync(id);
        await positions.DeleteAsync(id);
    }
}
```

---

## 产出 4：ErrorCode

文件：`backend/src/TenonAdmin.Core/ErrorCode.cs`（系统模块）；业务模块把自选数字集中到常量类。

### 规则

- 按分段规划放置（见 ErrorCode.cs 注释头部的分段表）
- 每个码必须标 `[MsgKey("error.{module}.{name}")]`
- 典型码：`{Entity}NotFound`, `{Entity}CodeExists`（如有唯一字段）
- 对应的前端 i18n key 也要同步添加

### 系统模块示例（在已有的 42xxx 段追加）

```csharp
/// <summary>目标职位不存在</summary>
[MsgKey("error.position.notFound")]
PositionNotFound = 42005,

/// <summary>职位编码已存在(编码唯一)</summary>
[MsgKey("error.position.codeExists")]
PositionCodeExists = 42010,
```

### 业务模块示例（消费者自选码段）

`AdminException` 的构造函数只收内核的 `ErrorCode` 枚举类型——消费者**不能**定义一个新枚举类型传进去，而是把自选数字（从 60000 起步，避开内核 40xxx–50xxx 段及工作流 48xxx、集成 49xxx 段）**强转**后使用：

```csharp
throw new AdminException((ErrorCode)60001);
```

未标注 `[MsgKey]` 的码，msgKey 自动回退为 `error.code.60001`——前端语言包加这个键即可翻译。建议把数字集中到一个常量类（如 `public static class BizErrorCode { public const int ProductNotFound = 60001; }`）防止散落漂移。

---

## 产出 5：DI 注册

### 系统模块

在 `backend/src/TenonAdmin.Services/ServicesSetup.cs` 的 `AddTenonAdminServices` 方法中追加：

```csharp
services.TryAddScoped<IPositionService, PositionService>();
```

**必须用 `TryAddScoped`**（不是 `AddScoped`），这是可替换性契约——消费者可在 `AddTenonAdmin()` 之前注册自己的实现来覆盖。

### 业务模块

消费者在自己的 `Program.cs` 或 Setup 扩展中注册：

```csharp
builder.Services.TryAddScoped<IProductService, ProductService>();
```

生成的 `tenon-app` 也用 `TryAddScoped`，给宿主自己的服务保留替换接缝；确定不需要替换时 `AddScoped` 也可。

---

## 产出 6：Controller

文件：`{Module}Controller.cs`

### 规则

- 继承 `ControllerBase`（ASP.NET Core 的，不是 `Controller`）
- 标注 `[ApiController]` + `[Route("api/v1/sys/{module}")]`（业务模块用 `api/v1/biz/`）
- 主构造函数注入 `I{Module}Service`
- 命名空间：系统模块 `TenonAdmin.AspNetCore`，业务模块自定
- 每个 action 标 `[RolePermission]`（权限码 = 路由，后台菜单管理中按路由配权限）
- 写操作默认会被全局过滤器记录；需要更易读的操作名时加 `[OperationLog("描述")]`
- 返回值统一用 `Result<T>.Ok(...)` 包装

### HTTP 动词规范

| 操作 | 动词 | 路由 | 返回 |
|---|---|---|---|
| 分页 | `GET` | `page` | `Result<PagedList<T>>` |
| 详情 | `GET` | `{id}` | `Result<T>` |
| 新增 | `POST` | `add` | `Result<long>` |
| 更新 | `PUT` | `{id}` | `Result<bool>` |
| 删除 | `DELETE` | `{id}` | `Result<bool>` |
| 批量删除 | `POST` | `batch-delete` | `Result<bool>`（入参 `BatchDeleteInput`） |
| 全量列表 | `GET` | `list` | `Result<IReadOnlyList<T>>`（树/下拉等不分页场景，替代 `page`，参照 `OrgController`） |

### 参考模板

```csharp
// 文件: backend/src/TenonAdmin.AspNetCore/Controllers/PositionController.cs
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.AspNetCore;

[ApiController]
[Route("api/v1/sys/position")]
public class PositionController(IPositionService positionService) : ControllerBase
{
    [HttpGet("page")]
    [RolePermission]
    public async Task<Result<PagedList<SysPosition>>> Page([FromQuery] PositionPageInput input) =>
        Result<PagedList<SysPosition>>.Ok(await positionService.PageAsync(input));

    [HttpGet("{id}")]
    [RolePermission]
    public async Task<Result<SysPosition>> Get(long id) =>
        Result<SysPosition>.Ok(await positionService.GetAsync(id));

    [HttpPost("add")]
    [RolePermission]
    public async Task<Result<long>> Add(PositionInput input) =>
        Result<long>.Ok(await positionService.AddAsync(input));

    [HttpPut("{id}")]
    [RolePermission]
    public async Task<Result<bool>> Update(long id, PositionInput input)
    {
        await positionService.UpdateAsync(id, input);
        return Result<bool>.Ok(true);
    }

    [HttpDelete("{id}")]
    [RolePermission]
    public async Task<Result<bool>> Delete(long id)
    {
        await positionService.DeleteAsync(id);
        return Result<bool>.Ok(true);
    }
}
```

---

## 容易忽略的点

### 1. 菜单种子数据（系统模块必做）

**这是最容易忘的步骤。** 不加菜单种子，页面不会出现在导航中，权限按钮也不存在。

在 `backend/src/TenonAdmin.Services/Seed/DefaultMenuSeed.cs` 中追加。结构：一条 `MenuType.Menu`（页面节点）+ 若干条 `MenuType.Button`（权限按钮）。

**取号规则**（先查 `DefaultMenuSeed.cs` 头部注释与现有全表最大 Id）：新行一律取当前最大号 +1 继续编（历史号段不连续，**不要回填空洞**——空洞可能是被挪走的历史号，复用会撞老库存量行）。内核种子上限 999；撞号/越界会被启动检查与 `SeedIdRangeTests` 当场拒绝。

```csharp
// 页面节点:Component 对应前端 views/ 下的路径
new SysMenu {
    Id = <下一个可用 Id>, ParentId = <父目录 Id>,
    Type = MenuType.Menu, Title = "岗位管理", Permission = "",
    Path = "/system/position", Component = "system/position/index",
    Icon = "ph:identification-badge-duotone", Sort = 2,
    Enabled = true, Visible = true,
    ModuleId = DefaultModuleSeed.BUILTIN_MODULE_ID,
},
// 权限按钮:Permission = "METHOD:/路由模板"，权限码就是路由
new SysMenu { Id = .., ParentId = <页面Id>, Type = MenuType.Button,
    Title = "职位-分页",   Permission = "GET:/api/v1/sys/position/page",      Sort = 1, Enabled = true },
new SysMenu { Id = .., ParentId = <页面Id>, Type = MenuType.Button,
    Title = "岗位-新增",   Permission = "POST:/api/v1/sys/position/add",      Sort = 2, Enabled = true },
new SysMenu { Id = .., ParentId = <页面Id>, Type = MenuType.Button,
    Title = "岗位-更新",   Permission = "PUT:/api/v1/sys/position/{id}",      Sort = 3, Enabled = true },
new SysMenu { Id = .., ParentId = <页面Id>, Type = MenuType.Button,
    Title = "岗位-删除",   Permission = "DELETE:/api/v1/sys/position/{id}",   Sort = 4, Enabled = true },
```

**Permission 格式 = `METHOD:/路由模板`**，与 Controller 路由严格一致。前端按钮门控的值也用这个（`web/` 是 `v-auth` 指令，`web-react/` 是 `<Can code>` 组件）。

业务模块通常通过后台「菜单管理」UI 添加，而不是写种子数据。

### 2. 批量删除

如果需要批量删除，在 Service 接口加 `DeleteBatchAsync`，Controller 加 `batch-delete` 端点：

```csharp
// Service
public virtual async Task DeleteBatchAsync(IReadOnlyCollection<long> ids)
{
    foreach (var id in ids)
        await DeleteAsync(id);  // 复用单删的守卫逻辑
}

// Controller
[HttpPost("batch-delete")]
[RolePermission]
[OperationLog("批量删除职位")]
public async Task<Result<bool>> BatchDelete(BatchDeleteInput input)
{
    await positionService.DeleteBatchAsync(input.Ids);
    return Result<bool>.Ok(true);
}
```

`BatchDeleteInput` 已定义在 `TenonAdmin.Core`，直接复用。

### 3. 删除前检查引用

如果此实体被其他表引用（如职位被用户引用），删除前应检查：

```csharp
public virtual async Task DeleteAsync(long id)
{
    await GetAsync(id);
    // 检查是否仍被用户引用
    AdminException.ThrowIf(
        await users.AsQueryable().AnyAsync(u => u.PositionId == id),
        ErrorCode.PositionInUse);  // 需在 ErrorCode 中新增此码
    await positions.DeleteAsync(id);
}
```

### 4. `[OperationLog]` 审计日志

全局 `OperationLogFilter` 默认记录所有已鉴权写操作，并自动脱敏敏感入参。`[OperationLog("描述")]` 只用于覆盖默认的路由标题，或让 GET 导出这类读操作也留痕；普通 CRUD 不必重复标注。

### 5. 缓存与事件总线

如果模块数据会被频繁读取或其他模块依赖（类似字典/配置），需注入 `ICacheProvider` + `IEventBus`：

- 读接口加缓存（`ICacheProvider.GetOrCreateAsync`）
- 写接口写完后失效缓存 + 发布事件（`IEventBus.PublishAsync`）
- 参考 `DictService` / `ConfigService` 的实现

普通 CRUD 模块不需要，仅当读频率远大于写频率时考虑。

---

## 检查清单

在改动所属的解决方案中构建并验证受影响行为。内核系统模块可用以下命令，将过滤条件换成实际测试类并确认命中用例。跨包或共享契约变更再扩大验证范围。

```bash
dotnet build backend/TenonAdmin.slnx -c Release
dotnet test backend/TenonAdmin.slnx -c Release --filter "FullyQualifiedName~<ChangedTestClass>"
```

消费者业务模块改用自己的 solution/project；内核仓的测试不会加载消费者程序集。

后端启动后，用 `/openapi/v1.json` 确认新端点已暴露，消费者在所用模板中执行 `npm run gen:api` 生成 `schema.d.ts`。内核 OpenAPI 契约变化时保护本地改动，运行 `node scripts/check-contract-drift.mjs` 检查两套模板。
