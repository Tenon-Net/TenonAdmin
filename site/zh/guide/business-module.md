# 开发后端模块

用一个简单的「文档管理（`SampleDoc`）」模块作为完整示例，带你走完在自己项目中新增实体、服务、控制器、权限和初始数据的全过程。完成后，普通用户只能查看和修改自己数据范围内的文档，管理员可以在后台按菜单和角色分配权限。

开始前，请确保已经按[快速开始](/zh/guide/getting-started)把示例或你自己的 ASP.NET Core 项目跑起来。下面的代码全部写在你自己的业务项目中，通过引用 `TenonAdmin` NuGet 包来接入框架能力，不需要修改框架源码。

::: tip 如果你在参与框架源码维护
只有在开发 TenonAdmin 内置系统功能时，才需要把实体和服务放进 `TenonAdmin.Services`、把控制器放进 `TenonAdmin.AspNetCore`。日常业务开发请始终把代码写在自己的项目中。
:::

## 可对照的完整源码

本篇的主示例直接取自仓库中的测试宿主，你可以随时对照完整文件：

- `backend/tests/TenonAdmin.TestHost/`：包含本篇演示的 `SampleDoc` 实体、服务、控制器、`Program.cs` 注册和种子数据示例，展示受机构数据权限约束的业务模块标准写法。
- `backend/src/TenonAdmin.Services/Dict/`：内置字典模块，可作为「全局共享表（不按机构隔离）」的参考。
- [tenon-example](https://github.com/Tenon-Net/tenon-example) 的 `Modules/Crm/`：独立业务示例项目（也是在线预览运行的源码），包含完整的 CRM 模块实体、接口、菜单种子与前端页面。

## 第一步：定义实体并选择基类

创建实体类前，先确认这张业务表是否需要按组织机构隔离数据：

- **不需要隔离**（例如字典、全局配置、公告分类）：继承 `BaseEntity`。
- **需要按机构隔离**（例如客户、合同、业务文档，不同部门的人只能看自己范围的数据）：继承 `DataEntity`。它比 `BaseEntity` 多一个 `CreateOrgId` 字段，查询时框架会自动按当前用户的数据范围附加过滤条件。

在你的项目中新建 `SampleDoc.cs`（参考 `backend/tests/TenonAdmin.TestHost/SampleDoc.cs`）：

```csharp
using SqlSugar;
using TenonAdmin.SqlSugar;

namespace MyAdmin;

[SugarTable("sample_doc", TableDescription = "示例文档")]
public class SampleDoc : DataEntity
{
    [SugarColumn(Length = 128, ColumnDescription = "标题")]
    public string Title { get; set; } = "";
}
```

实体里不需要手动声明或赋值主键和审计字段。数据入库和更新时，框架的数据库拦截逻辑会自动维护 `Id`、`CreateTime`、`CreateUserId`、`CreateOrgId`、`UpdateTime` 和 `UpdateUserId`，业务代码只需要给 `Title` 等业务字段赋值即可。

如果业务要求某个字段值唯一，可以直接用特性声明数据库唯一索引，例如：

```csharp
[SugarIndex("idx_sample_doc_title", nameof(Title), OrderByType.Asc, IsUnique = true)]
```

唯一索引是全表唯一，还是按机构内唯一，需结合实际业务规则来定。

## 第二步：编写业务服务

新建接口 `ISampleDocService.cs` 和实现类 `SampleDocService.cs`（参考 `backend/tests/TenonAdmin.TestHost/SampleDocService.cs`）：

```csharp
using SqlSugar;
using TenonAdmin.SqlSugar;

namespace MyAdmin;

public interface ISampleDocService
{
    Task<long> CreateAsync(string title);
    Task<IReadOnlyList<SampleDoc>> ListAsync();
    Task<bool> RenameAsync(long id, string title);
    Task<bool> DeleteAsync(long id);
}

public class SampleDocService(IRepository<SampleDoc> repo) : ISampleDocService
{
    public virtual async Task<long> CreateAsync(string title)
    {
        var doc = new SampleDoc { Title = title };
        await repo.InsertAsync(doc); // CreateOrgId 由框架自动从当前用户机构填充
        return doc.Id;
    }

    public virtual async Task<IReadOnlyList<SampleDoc>> ListAsync() =>
        await repo.AsQueryable().OrderBy(d => d.Id).ToListAsync(); // 自动按当前用户的数据范围过滤

    public virtual async Task<bool> RenameAsync(long id, string title)
    {
        var doc = await repo.GetByIdAsync(id); // 不存在或超出数据范围时返回 null
        if (doc is null) return false;
        doc.Title = title;
        return await repo.UpdateAsync(doc) > 0;
    }

    public virtual async Task<bool> DeleteAsync(long id)
    {
        if (await repo.GetByIdAsync(id) is null) return false;
        return await repo.DeleteAsync(id) > 0;
    }
}
```

这段服务代码体现了三个关键做法：

1. **查询走 `repo.AsQueryable()`**：全局过滤器会自动按当前用户的数据范围拼接筛选条件，业务代码不用手写机构过滤的 `WHERE`。
2. **修改和删除前先调用 `GetByIdAsync(id)`**：先确认这条记录对当前用户可见，不可见时统一返回 `false`。因为全局查询过滤器只作用于 `SELECT`，写操作依靠两层保护：先通过 `GetByIdAsync` 检查可见性，再由 `SqlSugarRepository` 在更新和删除 `DataEntity` 时校验机构范围（越权写入受影响行数为 `0`）。如果绕过仓储直接调用 `Db.Updateable`、`Db.Deleteable` 或原生 SQL，不会经过仓储保护，必须自行检查数据归属。
3. **服务方法加上 `virtual`**：后续如果需要扩展或定制某一步逻辑，可以直接继承并重写单个方法，不必复制整个类。

## 第三步：编写控制器与权限标注

在控制器中，只要给接口加上 `[RolePermission]` 特性，框架就会自动把规范化后的请求路由作为权限码，不需要在代码里手写权限字符串。新建 `SampleDocController.cs`（参考 `backend/tests/TenonAdmin.TestHost/SampleDocController.cs`）：

```csharp
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;

namespace MyAdmin;

[ApiController]
[Route("api/v1/sample/doc")]
public class SampleDocController(ISampleDocService svc) : ControllerBase
{
    [HttpGet]
    [RolePermission]
    public async Task<Result<IReadOnlyList<SampleDoc>>> List() =>
        Result<IReadOnlyList<SampleDoc>>.Ok(await svc.ListAsync());

    [HttpPost]
    [RolePermission]
    [OperationLog("新增文档")]
    public async Task<Result<long>> Create([FromBody] SampleDocInput input) =>
        Result<long>.Ok(await svc.CreateAsync(input.Title));

    [HttpPut("{id}")]
    [RolePermission]
    [OperationLog("修改文档")]
    public async Task<Result<bool>> Rename(long id, [FromBody] SampleDocInput input) =>
        Result<bool>.Ok(await svc.RenameAsync(id, input.Title));

    [HttpDelete("{id}")]
    [RolePermission]
    [OperationLog("删除文档")]
    public async Task<Result<bool>> Delete(long id) =>
        Result<bool>.Ok(await svc.DeleteAsync(id));
}

public record SampleDocInput(string Title);
```

注意几个实用细节：

- **权限码规则**：`[HttpGet]` 对应 `GET:/api/v1/sample/doc`，`[HttpPut("{id}")]` 对应 `PUT:/api/v1/sample/doc/{id}`。超级管理员（令牌带有 `sadm` 声明）自动跳过角色权限校验，普通用户则必须在角色中获得对应路由授权。
- **统一响应结构**：接口可以显式返回 `Result<T>.Ok(...)`，也可以直接返回普通 DTO，框架的 `ResultEnvelopeFilter` 会自动包装成标准 JSON 结构。
- **服务端输入校验**：上面的 `SampleDocInput` 为了演示保持最简；正式业务请务必在服务端校验必填项、字符串长度（如不超过实体定义的 128 字符）及关联业务规则，不能只依赖前端校验。
- **常用可选特性**：
  - `[OperationLog("操作名称")]`：自动记录操作日志，并对密码等敏感入参脱敏（可参考内置 `UserController`）。
  - `[Module("SampleDoc")]`：标记整个控制器所属模块，方便在配置中通过 `Api:DisabledModules` 按需关闭该模块的路由（可参考内置 `SysLogController`）。

## 第四步：在 `Program.cs` 中注册程序集与服务

在你自己的 `Program.cs` 中完成两件事：把当前业务程序集告诉框架，并注册你的业务服务（参考 `backend/tests/TenonAdmin.TestHost/Program.cs`）：

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.AspNetCore;
using MyAdmin;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddTenonAdmin(builder.Configuration, o =>
{
    // 登记业务程序集：扫描其中的实体用于自动建表，同时挂载控制器路由
    o.ApplicationAssemblies.Add(typeof(Program).Assembly);
});

// 使用 TryAddScoped 注册业务服务，方便后续扩展替换
builder.Services.TryAddScoped<ISampleDocService, SampleDocService>();

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

对于你新建的独立业务接口，注册语句放在 `AddTenonAdmin()` 前后都可以；但如果你要替换框架内置服务，必须放在 `AddTenonAdmin()` 之前，详见[替换内置服务](/zh/guide/replace-service)。

::: warning 忘记登记 `ApplicationAssemblies` 会导致接口 404
框架通过 `ApplicationAssemblies` 发现你项目中的业务实体和控制器。如果漏掉这行配置，实体不会参与自动建表，控制器路由也不会被加载，请求接口时将返回 `404`。如果实体和控制器放在单独的类库项目中，需要把对应类库的程序集也加进来。
:::

## 第五步：验证接口并配置菜单授权

### 1. 检查 OpenAPI 与最小接口

在 `Development` 环境下启动你的项目，访问 `http://localhost:5100/openapi/v1.json`，搜索 `/api/v1/sample/doc`。如果能找到对应的 4 个端点，说明程序集和控制器已经挂载成功。

接下来用超级管理员令牌调用新增和列表接口，确认新创建的标题能正常写入并查询出来。

### 2. 在后台配置菜单和角色权限

普通用户要访问新接口，需要在管理后台配置菜单节点并授予角色：

1. 进入**菜单管理**，新增菜单节点：
   - 类型选择「菜单」
   - 路由路径 `Path` 填写 `/sample/doc`
   - 组件路径 `Component` 填写 `sample/doc/index`（对应前端视图文件相对路径，不带 `.vue` 或 `.tsx` 后缀）
   - 权限路由勾选 `GET:/api/v1/sample/doc`
2. 需要批量生成或手工补充按钮权限时，优先在**菜单管理**工具栏点击「导入未挂载路由」（或进入某页面按钮管理后点击「从路由批量添加」）。工具会自动比对 `GET:/api/v1/sys/menu/routes` 与现有菜单树、按路由前缀分组并推荐按钮标题与挂载页面，确认后调用 `POST /api/v1/sys/menu/batch-add`（种子 `Id = 165`）在单事务内批量创建（无批量新增权限时自动按条顺序创建）。为保证按钮能出现在角色授权面板中，导入目标仅允许选择「菜单」节点并自动将排序值归一化为非负整数；也可按需要手工新增「按钮」子节点，分别绑定 `POST:/api/v1/sample/doc`、`PUT:/api/v1/sample/doc/{id}` 和 `DELETE:/api/v1/sample/doc/{id}`。
3. 进入**角色管理**，给测试角色勾选上述菜单和按钮，并配置角色的数据范围（例如「仅本机构」），权限变更会立即生效。
4. 用该角色下的两个不同机构的普通账号分别登录验证，确认彼此看不到、也改删不了对方机构的文档。不要只用超级管理员验证，超管不经过角色权限检查。

如果在**模块管理**中为你的业务应用填写了「路由前缀（`apiPrefix`）」，例如填 `sample`（对应控制器路由段 `/api/v1/sample/...`），菜单管理中配置权限时的路由下拉框会默认只展示本应用前缀下的接口，方便筛选，留空则显示全部接口。这个配置仅用于界面筛选，不作为权限边界。

## 编写自动化测试

推荐用 `WebApplicationFactory` 编写 HTTP 级集成测试：构造不同机构的测试用户、分配角色权限，再带令牌请求接口并断言返回结果与越权拦截行为。完整示例可参考 `backend/tests/TenonAdmin.Tests/SampleDocScopeTests.cs`。

运行测试命令：

```bash
dotnet test backend/TenonAdmin.slnx --filter "FullyQualifiedName~SampleDoc"
```

在接入正式数据库前，建议在 SQLite 和 MySQL 上分别运行测试，确认两种数据库方言下行为一致。

## 进阶扩展（按需使用）

上面已经跑通最小可用的业务模块。当业务变复杂时，可以按下面几种方式逐步增强。

### 分页查询、查重与缓存

- **分页与排序**：让查询入参继承 `PageInputBase`（自带 `Current`、`Size`、`SortField`、`SortOrder`），配合 `WhereIF(条件, 表达式)` 拼接可选筛选条件，最后调用 `.ToPagedListAsync(input.Current, input.Size)` 返回分页结果。可参考内置的 `UserService.PageAsync` 和 `DictService.PageTypesAsync`。
- **唯一字段查重**：新增或修改前检查编码是否重复时，务必暂时清除软删除过滤器：
  ```csharp
  var exists = await repo.AsQueryable()
      .ClearFilter<ISoftDelete>()
      .AnyAsync(x => x.Code == input.Code);
  ```
  否则如果数据库里存在一条已软删除的同编码记录，应用层查重会漏掉它，入库时触发数据库唯一索引报错。
- **按需加缓存**：普通分页列表直接查库即可，不需要盲目缓存。只有「高频读取、低频变更」的数据（例如下拉字典源）才适合接入 `ICacheProvider` 做读缓存，并在增删改后显式调用 `RemoveAsync` 清除缓存（参考 `DictService.GetItemsByTypeAsync`）。更多约束见[后端开发规范](/zh/standard/backend)。

### 业务错误码

内置模块使用 `TenonAdmin.Core.ErrorCode` 枚举定义纯数字错误码（前端根据错误码映射多语言文案）。由于 `ErrorCode` 是框架内置枚举，业务项目无法向其中追加成员。在业务项目中，你可以：

- 像上面的 `SampleDocService` 一样，用返回值（例如 `bool` 或自定义结果对象）表达「不存在或无权操作」；
- 或者定义自己的业务异常类，通过自定义异常过滤器将其转换为前端约定的错误结构。

### 初始化种子数据

如果你的业务表需要随系统启动自动写入初始数据（或预置菜单节点），实现泛型接口 `ISeedData<T>`，并为每条记录指定固定 `Id` 以保证重复启动时幂等。请勿直接实现非泛型的 `ISeedData` 标记接口，否则启动时无法识别对应实体类型。

示例（参考 `backend/tests/TenonAdmin.TestHost/SampleWidgetSeed.cs`）：

```csharp
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace MyAdmin;

public sealed class SampleWidgetSeed : ISeedData<SampleWidget>
{
    public IEnumerable<SampleWidget> HasData() =>
    [
        new() { Id = TenonSeedIds.ConsumerMin,     Name = "widget-a" },
        new() { Id = TenonSeedIds.ConsumerMin + 1, Name = "widget-b" },
    ];
}
```

框架不会自动扫描业务程序集里的种子类，必须在你的 `Program.cs` 中显式注册：

```csharp
builder.Services.TryAddEnumerable(ServiceDescriptor.Transient<ISeedData, SampleWidgetSeed>());
```

分配固定种子 `Id` 时，请遵守号段约定：

| ID 范围 | 用途说明 |
|---|---|
| `1` 到 `999` | 框架内置种子保留号段，业务种子不要使用 |
| `1000` 起（`TenonSeedIds.ConsumerMin`） | 你的业务种子号段，按实体从 `1000` 起依次递增分配 |
| 十几位的超大整数 | 运行时雪花算法生成的 ID 号段，业务种子不要占用，以免撞主键 |

每次新增种子行时，请从当前实体已使用的最大编号加 1 继续顺延，不要重复使用历史上曾经删除过的旧编号，以免在升级老数据库时与存量数据冲突。

在**菜单管理**界面中先配好目录、页面与按钮后，可以直接点击顶部工具栏「导出 Seed 代码」（或在行内更多菜单点击「导出子树 Seed」）生成可编译的 `ISeedData<SysMenu>` C# 类：

- **双策略编号与雪花上限校验**：支持「保留已有合法消费方 Id（防漂移）」与「按起始 Id 顺序重编」，号段从 `1000`（`TenonSeedIds.ConsumerMin`）起且严格校验不能触及后端动态雪花 ID 地板；
- **自包含子树与关键字转义**：单独导出子树时，若某个非内置父节点未在本次导出范围中，生成代码会自动将其提升为 `ParentId = 0` 并继承原 `ModuleId`；命名空间或类名遇到 C# 保留关键字时自动加 `@` 转义，可直接复制到项目或下载 `.cs` 文件并用 `TryAddEnumerable` 注册。

::: warning 种子编号冲突会在启动时直接报错
应用启动时，`DatabaseInitializer` 会检查同一实体下的所有种子 `Id`。如果发现重复编号、落入 `1–999` 框架保留区或越界，应用会拒绝启动并在日志中指出具体的种子类和编号，方便及时修正。
:::

> 如果你在维护框架内置模块并修改了已有内置种子行的字段，需要同步递增 `SysSchemaVersion.Current` 以触发老库升级同步；业务项目纯新增种子行无需处理该版本号。

## 提交前自检清单

- [ ] 已按是否需要机构隔离选好实体基类（需要隔离继承 `DataEntity`），未手动赋值审计字段
- [ ] 服务方法标为 `virtual`；修改与删除前先用 `GetByIdAsync` 检查可见性；唯一字段查重时带上了 `ClearFilter<ISoftDelete>()`
- [ ] 控制器接口均已标注 `[RolePermission]`，需要留痕的写操作已加 `[OperationLog("...")]`
- [ ] `Program.cs` 中已调用 `o.ApplicationAssemblies.Add(...)` 并注册业务服务
- [ ] 种子数据实现了泛型 `ISeedData<T>`、已在 `Program.cs` 注册，且固定 `Id` 从 `1000` 起不冲突
- [ ] 已使用普通用户验证菜单授权和数据范围隔离

## 下一步：为接口开发前端页面

后端接口跑通并出现在 `/openapi/v1.json` 后，按你选用的前端模板继续开发管理页面：

- 使用 Vue 模板（`web/`）：[开发 Vue 页面](/zh/guide/frontend-page)
- 使用 React 模板（`web-react/`）：[开发 React 页面](/zh/guide/frontend-page-react)
