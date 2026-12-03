# Excel 导入与导出

给业务列表增加 Excel 导入导出功能时，`TenonAdmin.Excel` 负责 `.xlsx` 文件的读写与模板生成，业务 Profile 负责声明列和校验规则，导入执行器 `IImportRunner` 负责串联解析、校验与入库流程。

- **导入流程（4 步）**：下载模板（带表头提示和字典下拉选项）→ 上传文件预览并全量校验 → 在线修正错误行并重新校验（或下载错误报告）→ 选择重复处理策略提交入库（校验通过的行正常写入，有错行自动跳过）。
- **导出流程**：复用列表页相同的筛选条件和当前用户的数据范围，按用户勾选的列全量导出 `.xlsx` 文件。

如果还没有创建业务实体和基础 CRUD 接口，先完成[加一个业务模块](/zh/guide/business-module)。使用 AI 辅助开发时，可参考仓库中的 `skills/wire-import-export.md`。

## 安装与注册顺序

在后端项目中安装与 `TenonAdmin` 版本一致的扩展包：

```bash
dotnet add package TenonAdmin.Excel
```

在 `Program.cs` 中注册扩展服务和自定义的导入导出 Profile：

```csharp
using TenonAdmin.Excel;

// 必须在 AddTenonAdmin() 之前调用
builder.Services.AddTenonAdminExcel();

// 注册业务模块的导入、导出 Profile
builder.Services.AddScoped<SampleDocImportProfile>();
builder.Services.AddScoped<SampleDocExportProfile>();

builder.Services.AddTenonAdmin(builder.Configuration, o =>
{
    o.ApplicationAssemblies.Add(typeof(Program).Assembly);
});
```

::: warning 注册顺序不能颠倒
`AddTenonAdminExcel()` 必须在 `AddTenonAdmin()` **之前**调用。内核使用 `TryAdd` 注册了默认的空实现；如果把顺序写反，应用启动时不会报错，但所有下载模板、上传预览、错误报告和导出接口在调用时都会返回错误码 `46001`（`ErrorCode.ExcelProviderMissing`）。完整写法可参考 `backend/samples/MinimalHost/Program.cs`。
:::

如需调整导入导出上限，可以在 `appsettings.json` 中配置 `TenonAdmin:Excel` 节（以下均为默认值）：

```json
{
  "TenonAdmin": {
    "Excel": {
      "MaxImportRows": 5000,
      "MaxExportRows": 50000,
      "MaxImportFileSizeMb": 10
    }
  }
}
```

`MaxImportFileSizeMb` 独立于普通文件上传上限（`TenonAdmin:Upload:MaxSizeMb`），调大头像或附件上限不会意外放开 Excel 导入文件体积。

## 实现导出

导出只需要两步：定义导出 Profile 声明可导出的列，再在控制器中读取数据并调用 `IExcelWriter` 输出文件流。

### 1. 定义导出 Profile

实现 `IExportProfile`，列举允许导出的字段。给字典字段设置 `DictTypeCode`，导出时可自动把字典值转换成显示文本；将非核心字段的 `DefaultSelected` 设为 `false`，默认导出时不勾选。

```csharp
using TenonAdmin.Core;

public class SampleDocExportProfile : IExportProfile
{
    public virtual string Code => "sample-doc";

    public virtual IReadOnlyList<ExportColumn> Columns { get; } =
    [
        new() { Key = "Title", Title = "标题", Width = 24 },
        new() { Key = "Status", Title = "状态", DictTypeCode = "common_status", Width = 12 },
        new() { Key = "CreateTime", Title = "创建时间", DefaultSelected = false, Width = 20 },
    ];
}
```

内置用户导出的完整示例见 `backend/src/TenonAdmin.Services/ImportExport/UserExportProfile.cs`。

### 2. 编写导出接口

导出接口必须复用与列表页**完全一致**的筛选条件和数据范围。继承自 `DataEntity` 的业务表会自动受组织机构数据范围过滤器约束，无需在服务里手写机构过滤条件。

下面的示例演示了支持动态选列和字典文本转换的完整导出端点：

```csharp
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;

[ApiController]
[Route("api/v1/sample-doc")]
public class SampleDocController(
    ISampleDocService docs,
    SampleDocExportProfile exportProfile,
    IExcelWriter writer,
    IDictTextResolver dict) : ControllerBase
{
    private const string XlsxContentType =
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    [HttpGet("export")]
    [RolePermission]
    [OperationLog("导出示例文档")]
    public async Task<IActionResult> Export(
        [FromQuery] SampleDocQueryInput input,
        [FromQuery] string? columns,
        CancellationToken cancellationToken)
    {
        var selected = ResolveExportColumns(exportProfile, columns);
        var items = await docs.ExportAsync(input);

        var rows = new List<IReadOnlyDictionary<string, object?>>(items.Count);
        foreach (var item in items)
        {
            var cells = new Dictionary<string, object?>();
            foreach (var col in selected)
            {
                var raw = col.Key switch
                {
                    "Title" => item.Title,
                    "Status" => item.Status,
                    "CreateTime" => item.CreateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    _ => null,
                };

                cells[col.Key] = !string.IsNullOrEmpty(col.DictTypeCode) && raw is string s
                    ? await dict.ToLabelAsync(col.DictTypeCode, s, cancellationToken)
                    : raw;
            }
            rows.Add(cells);
        }

        var stream = await writer.WriteAsync(new ExportSheet
        {
            SheetName = "示例文档",
            Columns = selected,
            Rows = rows,
        }, cancellationToken);

        return File(stream, XlsxContentType, "示例文档导出.xlsx");
    }

    private static IReadOnlyList<ExportColumn> ResolveExportColumns(
        IExportProfile profile, string? columnsCsv)
    {
        if (string.IsNullOrWhiteSpace(columnsCsv))
            return profile.Columns.Where(c => c.DefaultSelected).ToList();

        var keys = columnsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        AdminException.ThrowIf(keys.Length == 0, ErrorCode.ExportColumnInvalid,
            new Dictionary<string, object?> { ["column"] = columnsCsv });

        var byKey = profile.Columns.ToDictionary(c => c.Key, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ExportColumn>(keys.Length);
        foreach (var key in keys)
        {
            AdminException.ThrowIf(!byKey.TryGetValue(key, out var col),
                ErrorCode.ExportColumnInvalid,
                new Dictionary<string, object?> { ["column"] = key });
            if (seen.Add(col!.Key))
                result.Add(col);
        }
        return result;
    }
}
```

文件下载端点直接返回 `File(...)`，不包裹在 `Result<T>` 响应结构中。

::: danger 不要复用分页方法直接导出
分页查询扩展内置了单页最大 200 行的限制（`MAX_SIZE = 200`）。如果导出接口直接调用 `PageAsync` 并传入很大的 `Size`，接口不会报错，但只会静默导出前 200 条数据。

正确做法是把筛选条件抽成公共方法（例如 `BuildListQuery`），让 `PageAsync` 和 `ExportAsync` 共用它；`ExportAsync` 里按 `Take(excelOptions.MaxExportRows + 1)` 拉取数据，超出上限时抛出 `ErrorCode.ExportRowLimitExceeded` 提示用户收窄筛选条件。完整参考见 `UserService.ExportAsync`。
:::

## 实现导入

导入由框架的 `IImportRunner` 统一编排解析、列映射、通用校验（必填项、字典值转换、文件内业务键重复）和分批提交。业务代码只需实现 `IImportProfile` 并在控制器里挂载对应的端点。

### 1. 定义导入 Profile

在 `IImportProfile` 中声明列定义、唯一业务键，并实现自定义行校验、批量查重和单行入库逻辑：

```csharp
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

public class SampleDocImportProfile(
    IRepository<SampleDoc> repo,
    ISampleDocService docs) : IImportProfile
{
    public virtual string Code => "sample-doc";

    // 用于判断文件内重复和数据库已存在记录的业务键
    public virtual IReadOnlyList<string> BusinessKeys { get; } = ["Code"];

    public virtual IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new() { Key = "Code", Title = "文档编号", Required = true, Width = 18, Hint = "唯一编号" },
        new() { Key = "Title", Title = "标题", Required = true, Width = 24 },
        new()
        {
            Key = "Status", Title = "状态", DictTypeCode = "common_status",
            Width = 12, Hint = "下拉选择",
        },
    ];

    // 补充跨列校验、正则格式校验或外键存在性校验
    public virtual Task<IReadOnlyList<CellError>> ValidateRowAsync(
        ImportRow row, CancellationToken cancellationToken = default)
    {
        var errors = new List<CellError>();
        if (Cell(row, "Title") is { Length: > 100 })
            errors.Add(new CellError("Title", ErrorCode.ImportCellFormatInvalid));
        return Task.FromResult<IReadOnlyList<CellError>>(errors);
    }

    // 一次性批量查询已存在的业务键，禁止在循环里逐行查库
    public virtual async Task<IReadOnlySet<string>> FindExistingKeysAsync(
        IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        if (keys.Count == 0) return new HashSet<string>();
        var list = keys.ToList();
        var existing = await repo.AsQueryable()
            .Where(d => list.Contains(d.Code))
            .Select(d => d.Code)
            .ToListAsync();
        return existing.ToHashSet(StringComparer.Ordinal);
    }

    // 复用业务服务保存，保持与页面表单相同的业务规则与权限校验，禁止直接插表
    public virtual async Task CommitRowAsync(
        ImportRow row, bool overwrite, CancellationToken cancellationToken = default)
    {
        var code = Cell(row, "Code")?.Trim()
            ?? throw new AdminException(ErrorCode.ImportCellRequired);
        var title = Cell(row, "Title")?.Trim() ?? "";
        // 字典列已由 IImportRunner 转换为字典值（如 "1" / "0"）
        var status = Cell(row, "Status") ?? "1";

        if (overwrite)
        {
            var existing = await repo.GetFirstAsync(d => d.Code == code)
                ?? throw new AdminException(ErrorCode.ImportCellRefNotFound);
            await docs.UpdateAsync(existing.Id, new UpdateSampleDocInput
            {
                Title = title,
                Status = status,
            });
        }
        else
        {
            await docs.AddAsync(new AddSampleDocInput
            {
                Code = code,
                Title = title,
                Status = status,
            });
        }
    }

    private static string? Cell(ImportRow row, string key) =>
        row.Cells.TryGetValue(key, out var value) ? value : null;
}
```

如果导入涉及外键按编码反查、所属机构数据权限校验或软删除唯一索引处理，可以直接对照内核的完整参考实现 `backend/src/TenonAdmin.Services/ImportExport/UserImportProfile.cs`。

::: danger 字典列校验必须支持幂等
预览校验通过后，`IImportRunner` 会把字典单元格里的显示标签（例如「启用」）**就地替换为存储值**（例如 `1`）再返回给前端。用户修改其他报错单元格并点击「重新校验」或「提交」时，传回后端的数据里该列已经是字典值。

框架内置的字典校验同时兼容显示标签和合法字典值。如果你在 `ValidateRowAsync` 里对字典列补充了额外校验，也必须同时接受显示标签与存储值，否则预览通过的行在二次校验或提交时会全部报错误码 `46006`（`ErrorCode.ImportCellDictInvalid`）。编写集成测试时，建议把 `PreviewAsync` 返回的行直接传给 `ValidateAsync` 和 `CommitAsync` 验证幂等性。
:::

### 2. 编写导入控制器接口

在同一个业务控制器中注入 `IImportRunner`、`SampleDocImportProfile`、`IExcelTemplateBuilder`、`IExcelWriter`、`IDictTextResolver` 和 `AdminExcelOptions`，挂载 5 个导入接口（完整参照 `backend/src/TenonAdmin.AspNetCore/Controllers/UserController.cs`）：

```csharp
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;

[ApiController]
[Route("api/v1/sample-doc")]
public class SampleDocImportController(
    IImportRunner importRunner,
    SampleDocImportProfile importProfile,
    IExcelTemplateBuilder templates,
    IExcelWriter writer,
    IDictTextResolver dict,
    AdminExcelOptions excel) : ControllerBase
{
    private const string XlsxContentType =
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    // 1. 下载带字典下拉选项的导入模板
    [HttpGet("import/template")]
    [ActiveSession]
    public async Task<IActionResult> ImportTemplate(CancellationToken cancellationToken)
    {
        var dictOptions = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var col in importProfile.Columns.Where(c => !string.IsNullOrEmpty(c.DictTypeCode)))
        {
            var items = await dict.GetItemsAsync(col.DictTypeCode!, cancellationToken);
            dictOptions[col.Key] = items.Select(kv => kv.Value).ToList();
        }

        var stream = await templates.BuildAsync(new TemplateSpec
        {
            SheetName = "数据",
            Columns = importProfile.Columns,
            DictOptions = dictOptions,
            MaxRows = excel.MaxImportRows,
        }, cancellationToken);

        return File(stream, XlsxContentType, "示例文档导入模板.xlsx");
    }

    // 2. 上传 .xlsx 文件并全量预览校验
    [HttpPost("import/preview")]
    [RolePermission]
    [RequestSizeLimit(32 * 1024 * 1024)]
    public async Task<Result<ImportPreview>> ImportPreview(
        IFormFile file,
        [FromForm] string? mapping,
        CancellationToken cancellationToken)
    {
        ValidateImportFile(file);

        IReadOnlyDictionary<string, string>? map = null;
        if (!string.IsNullOrWhiteSpace(mapping))
        {
            Dictionary<string, string?>? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<Dictionary<string, string?>>(mapping);
            }
            catch (JsonException)
            {
                throw new AdminException(ErrorCode.ImportCellFormatInvalid);
            }
            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
            if (parsed is not null)
            {
                foreach (var (hdr, key) in parsed)
                    if (!string.IsNullOrWhiteSpace(key)) clean[hdr] = key.Trim();
            }
            map = clean;
        }

        // 复制到可定位的内存流，便于执行器先读表头再读数据行
        await using var stream = file.OpenReadStream();
        await using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken);
        ms.Position = 0;

        var preview = await importRunner.PreviewAsync(ms, map, importProfile, cancellationToken);
        return Result<ImportPreview>.Ok(preview);
    }

    // 3. 前端在线修改错误单元格后重新校验（无需重新上传文件）
    [HttpPost("import/validate")]
    [RolePermission]
    public async Task<Result<ImportPreview>> ImportValidate(
        ImportRowsInput input, CancellationToken cancellationToken)
    {
        var preview = await importRunner.ValidateAsync(input.Rows, importProfile, cancellationToken);
        return Result<ImportPreview>.Ok(preview);
    }

    // 4. 下载包含错误原因列的错误报告 .xlsx
    [HttpPost("import/error-report")]
    [RolePermission]
    public async Task<IActionResult> ImportErrorReport(
        ImportRowsInput input, CancellationToken cancellationToken)
    {
        AdminException.ThrowIf(input.Rows.Count > excel.MaxImportRows, ErrorCode.ImportRowLimitExceeded);

        var cols = importProfile.Columns
            .Select(c => new ExportColumn { Key = c.Key, Title = c.Title, Width = c.Width })
            .Append(new ExportColumn { Key = "_errors", Title = "错误原因", Width = 40 })
            .ToList();

        var rows = new List<IReadOnlyDictionary<string, object?>>(input.Rows.Count);
        foreach (var row in input.Rows)
        {
            var cells = new Dictionary<string, object?>();
            foreach (var col in importProfile.Columns)
                cells[col.Key] = row.Cells.TryGetValue(col.Key, out var v) ? v : null;
            cells["_errors"] = string.Join("; ",
                row.Errors.Select(e => $"{e.ColumnKey}:{e.Code}({(int)e.Code})"));
            rows.Add(cells);
        }

        var stream = await writer.WriteAsync(new ExportSheet
        {
            SheetName = "错误报告",
            Columns = cols,
            Rows = rows,
        }, cancellationToken);

        return File(stream, XlsxContentType, "示例文档导入错误报告.xlsx");
    }

    // 5. 按重复策略提交入库（服务端会重新执行完整校验）
    [HttpPost("import/commit")]
    [RolePermission]
    [OperationLog("导入示例文档")]
    public async Task<Result<ImportCommitResult>> ImportCommit(
        ImportCommitInput input, CancellationToken cancellationToken)
    {
        var result = await importRunner.CommitAsync(
            input.Rows, importProfile, input.Strategy, cancellationToken);
        return Result<ImportCommitResult>.Ok(result);
    }

    private void ValidateImportFile(IFormFile? file)
    {
        AdminException.ThrowIf(file is null || file.Length <= 0, ErrorCode.FileEmpty);
        var ext = Path.GetExtension(file!.FileName);
        AdminException.ThrowIf(
            !string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase),
            ErrorCode.FileExtNotAllowed,
            new Dictionary<string, object?> { ["ext"] = ext });
        var maxBytes = (long)excel.MaxImportFileSizeMb * 1024 * 1024;
        AdminException.ThrowIf(file.Length > maxBytes, ErrorCode.FileTooLarge,
            new Dictionary<string, object?> { ["maxSizeMb"] = excel.MaxImportFileSizeMb });
    }
}
```

## 接口权限与前端对接

每个业务资源必须把这 6 个接口挂在自己的控制器路由下，**不要**合并成一个通用的 `/import/{code}` 控制器。TenonAdmin 的接口权限码直接等于规范化路由，如果做成通用路径，拥有导入用户权限的人就能同时导入其他业务表。

| 方法 | 路由后缀 | 鉴权特性 | 说明 |
|---|---|---|---|
| `GET` | `import/template` | `[ActiveSession]` | 下载空模板；仅包含列名和字典选项，登录即可访问 |
| `POST` | `import/preview` | `[RolePermission]` | 上传并预览校验；会查库判重，必须按资源授权 |
| `POST` | `import/validate` | `[RolePermission]` | 修改错误行后重新校验 |
| `POST` | `import/error-report` | `[RolePermission]` | 导出错误报告 `.xlsx` |
| `POST` | `import/commit` | `[RolePermission]` + `[OperationLog]` | 按策略提交入库，服务端重跑校验并跳过有错行 |
| `GET` | `export` | `[RolePermission]` + `[OperationLog]` | 按当前筛选条件全量导出 `.xlsx` |

`import/preview` 不能降级为 `[ActiveSession]`，因为它会调用 `FindExistingKeysAsync` 检查业务键是否已存在，降级会让未授权用户探测系统已有数据。

在后台「菜单管理」中，为 5 个带 `[RolePermission]` 的接口分别创建按钮权限，权限码写法为 `METHOD:/完整路由`（例如 `POST:/api/v1/sample-doc/import/preview`），与控制器路由保持一致。如果通过代码种子预置自定义菜单，菜单 Id 请从 `TenonSeedIds.ConsumerMin`（`1000`）起编，避免与框架内置菜单冲突。`import/template` 不需要单独配置按钮权限。

前端方面，`web/`（Vue）和 `web-react/`（React）各自内置了完整的导入向导与导出选列弹窗，可参照用户管理页面的接法复用。新增后端接口后，在所选前端目录执行 `npm run gen:api` 生成最新类型，再用 `v-auth`（Vue）或 `<Can code>`（React）绑定对应权限码即可。

## 上线前自检清单

建议用普通权限账号（非超级管理员）走完下面几项验证：

1. 准备包含正常行、重复业务键、错误字典值的 `.xlsx` 文件上传预览，确认错误行被准确标出。
2. 在导入向导中修正报错单元格后点击重新校验，确认原本校验通过的字典列不会被误判为无效值。
3. 执行提交，确认有效行写入成功、未修正的错误行被跳过，且服务端会拦截被篡改的非法数据。
4. 在列表页加筛选条件并导出，核对导出总行数与筛选结果一致（未截断在 200 行），且不包含超出当前账号数据范围的越权记录。
