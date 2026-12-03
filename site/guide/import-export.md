# Excel Import and Export

When adding Excel import and export to a business list, `TenonAdmin.Excel` handles `.xlsx` file reading, writing, and template generation, business profiles declare columns and validation rules, and `IImportRunner` orchestrates parsing, validation, and database commits.

- **Import flow (4 steps)**: Download a template (with header hints and dictionary dropdowns) → upload the file for preview and full validation → fix invalid rows inline and re-validate (or download an error report) → choose a duplicate-handling strategy and commit (valid rows are saved; rows with errors are skipped automatically).
- **Export flow**: Reuse the same filter criteria and current user's data scope as the list page to export all matching rows into an `.xlsx` file with the user's selected columns.

If you have not created the business entity and basic CRUD endpoints yet, complete [Add a Business Module](/guide/business-module) first. For AI-assisted development, refer to `skills/wire-import-export.md` in the repository.

## Installation and Registration Order

Install the extension package in your backend project at the same version as `TenonAdmin`:

```bash
dotnet add package TenonAdmin.Excel
```

Register the extension services and your custom import/export profiles in `Program.cs`:

```csharp
using TenonAdmin.Excel;

// Must be called before AddTenonAdmin()
builder.Services.AddTenonAdminExcel();

// Register the business module's import and export profiles
builder.Services.AddScoped<SampleDocImportProfile>();
builder.Services.AddScoped<SampleDocExportProfile>();

builder.Services.AddTenonAdmin(builder.Configuration, o =>
{
    o.ApplicationAssemblies.Add(typeof(Program).Assembly);
});
```

::: warning Do not reverse the registration order
`AddTenonAdminExcel()` must be called **before** `AddTenonAdmin()`. The kernel registers a default no-op implementation via `TryAdd`; if the order is reversed, the app starts without error, but every template download, preview upload, error report, and export endpoint returns error code `46001` (`ErrorCode.ExcelProviderMissing`). See `backend/samples/MinimalHost/Program.cs` for a complete setup.
:::

To adjust import and export limits, configure the `TenonAdmin:Excel` section in `appsettings.json` (defaults shown below):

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

`MaxImportFileSizeMb` is separate from the general file upload limit (`TenonAdmin:Upload:MaxSizeMb`), so raising avatar or attachment limits does not unintentionally allow larger Excel import files.

## Implementing Export

Export takes two steps: define an export profile to declare the allowed columns, then load rows in your controller and call `IExcelWriter` to produce the file stream.

### 1. Define an Export Profile

Implement `IExportProfile` to list exportable fields. Set `DictTypeCode` on dictionary columns to convert stored values into display labels automatically on export; set `DefaultSelected` to `false` on non-core fields so they remain unchecked by default.

```csharp
using TenonAdmin.Core;

public class SampleDocExportProfile : IExportProfile
{
    public virtual string Code => "sample-doc";

    public virtual IReadOnlyList<ExportColumn> Columns { get; } =
    [
        new() { Key = "Title", Title = "Title", Width = 24 },
        new() { Key = "Status", Title = "Status", DictTypeCode = "common_status", Width = 12 },
        new() { Key = "CreateTime", Title = "Created At", DefaultSelected = false, Width = 20 },
    ];
}
```

See `backend/src/TenonAdmin.Services/ImportExport/UserExportProfile.cs` for the complete built-in user export profile.

### 2. Write the Export Endpoint

The export endpoint must reuse the **exact same** filter criteria and data scope as the list page. Business tables inheriting from `DataEntity` are automatically constrained by the organization data-scope filter, so you do not need to write organization filtering manually in the service.

Below is a complete export endpoint supporting dynamic column selection and dictionary label conversion:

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
    [OperationLog("Export sample docs")]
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
            SheetName = "Sample Docs",
            Columns = selected,
            Rows = rows,
        }, cancellationToken);

        return File(stream, XlsxContentType, "sample-docs-export.xlsx");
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

File download endpoints return `File(...)` directly and are not wrapped in the `Result<T>` response envelope.

::: danger Do not reuse pagination methods directly for export
The pagination extension caps page size at 200 rows (`MAX_SIZE = 200`). If an export endpoint calls `PageAsync` with a large `Size`, no error is thrown, but only the first 200 rows are silently exported.

Extract the filter logic into a shared helper (such as `BuildListQuery`) used by both `PageAsync` and `ExportAsync`. In `ExportAsync`, load rows with `Take(excelOptions.MaxExportRows + 1)` and throw `ErrorCode.ExportRowLimitExceeded` when the limit is exceeded so the user narrows the filters. See `UserService.ExportAsync` for a complete reference.
:::

## Implementing Import

The framework's `IImportRunner` handles parsing, column mapping, built-in validation (required fields, dictionary value conversion, in-file business key duplicates), and batch commits. Business code only needs to implement `IImportProfile` and mount the corresponding endpoints on the controller.

### 1. Define an Import Profile

Declare column definitions and unique business keys in `IImportProfile`, and implement custom row validation, batch duplicate lookup, and single-row persistence:

```csharp
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

public class SampleDocImportProfile(
    IRepository<SampleDoc> repo,
    ISampleDocService docs) : IImportProfile
{
    public virtual string Code => "sample-doc";

    // Business keys used to detect in-file duplicates and existing database records
    public virtual IReadOnlyList<string> BusinessKeys { get; } = ["Code"];

    public virtual IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new() { Key = "Code", Title = "Doc Code", Required = true, Width = 18, Hint = "Unique code" },
        new() { Key = "Title", Title = "Title", Required = true, Width = 24 },
        new()
        {
            Key = "Status", Title = "Status", DictTypeCode = "common_status",
            Width = 12, Hint = "Select from dropdown",
        },
    ];

    // Add cross-column validation, regex format checks, or foreign-key existence checks
    public virtual Task<IReadOnlyList<CellError>> ValidateRowAsync(
        ImportRow row, CancellationToken cancellationToken = default)
    {
        var errors = new List<CellError>();
        if (Cell(row, "Title") is { Length: > 100 })
            errors.Add(new CellError("Title", ErrorCode.ImportCellFormatInvalid));
        return Task.FromResult<IReadOnlyList<CellError>>(errors);
    }

    // Query existing business keys in a single batch; never query inside a per-row loop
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

    // Reuse the business service so saves follow the same rules and permission checks as the UI form; never insert directly
    public virtual async Task CommitRowAsync(
        ImportRow row, bool overwrite, CancellationToken cancellationToken = default)
    {
        var code = Cell(row, "Code")?.Trim()
            ?? throw new AdminException(ErrorCode.ImportCellRequired);
        var title = Cell(row, "Title")?.Trim() ?? "";
        // Dictionary columns have already been converted to stored values (e.g. "1" / "0") by IImportRunner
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

If your import needs foreign-key lookups by code, organization data-permission checks, or soft-delete unique index handling, refer to the kernel's full implementation in `backend/src/TenonAdmin.Services/ImportExport/UserImportProfile.cs`.

::: danger Dictionary column validation must be idempotent
After preview validation passes, `IImportRunner` **replaces display labels in place with stored values** (for example, turning `"Enabled"` into `"1"`) before returning rows to the frontend. When a user fixes other failing cells and clicks "Re-validate" or "Commit", the submitted rows already carry stored dictionary values in those columns.

The framework's built-in dictionary validation accepts both display labels and valid stored values. If you add extra validation for a dictionary column in `ValidateRowAsync`, it must accept both labels and stored values as well; otherwise rows that passed preview will fail re-validation or commit with error code `46006` (`ErrorCode.ImportCellDictInvalid`). In integration tests, pass the rows returned by `PreviewAsync` directly into `ValidateAsync` and `CommitAsync` to verify idempotency.
:::

### 2. Write the Import Controller Endpoints

Inject `IImportRunner`, `SampleDocImportProfile`, `IExcelTemplateBuilder`, `IExcelWriter`, `IDictTextResolver`, and `AdminExcelOptions` in the same business controller and mount the five import endpoints (see `backend/src/TenonAdmin.AspNetCore/Controllers/UserController.cs` for the complete reference):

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

    // 1. Download an import template with dictionary dropdown options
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
            SheetName = "Data",
            Columns = importProfile.Columns,
            DictOptions = dictOptions,
            MaxRows = excel.MaxImportRows,
        }, cancellationToken);

        return File(stream, XlsxContentType, "sample-doc-import-template.xlsx");
    }

    // 2. Upload an .xlsx file for full preview and validation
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

        // Copy to a seekable memory stream so the runner can read headers before data rows
        await using var stream = file.OpenReadStream();
        await using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken);
        ms.Position = 0;

        var preview = await importRunner.PreviewAsync(ms, map, importProfile, cancellationToken);
        return Result<ImportPreview>.Ok(preview);
    }

    // 3. Re-validate rows after inline edits in the frontend (no file re-upload needed)
    [HttpPost("import/validate")]
    [RolePermission]
    public async Task<Result<ImportPreview>> ImportValidate(
        ImportRowsInput input, CancellationToken cancellationToken)
    {
        var preview = await importRunner.ValidateAsync(input.Rows, importProfile, cancellationToken);
        return Result<ImportPreview>.Ok(preview);
    }

    // 4. Download an error report .xlsx with an error-reason column
    [HttpPost("import/error-report")]
    [RolePermission]
    public async Task<IActionResult> ImportErrorReport(
        ImportRowsInput input, CancellationToken cancellationToken)
    {
        AdminException.ThrowIf(input.Rows.Count > excel.MaxImportRows, ErrorCode.ImportRowLimitExceeded);

        var cols = importProfile.Columns
            .Select(c => new ExportColumn { Key = c.Key, Title = c.Title, Width = c.Width })
            .Append(new ExportColumn { Key = "_errors", Title = "Error Details", Width = 40 })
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
            SheetName = "Error Report",
            Columns = cols,
            Rows = rows,
        }, cancellationToken);

        return File(stream, XlsxContentType, "sample-doc-import-errors.xlsx");
    }

    // 5. Commit valid rows using the selected duplicate strategy (the server re-runs full validation)
    [HttpPost("import/commit")]
    [RolePermission]
    [OperationLog("Import sample docs")]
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

## Endpoint Permissions and Frontend Integration

Mount these six endpoints under each business resource's own controller route. Do **not** merge them into a generic `/import/{code}` controller: TenonAdmin permission codes are the normalized route itself, so a shared path would let anyone with user-import permission import other business tables as well.

| Method | Route Suffix | Auth Attribute | Notes |
|---|---|---|---|
| `GET` | `import/template` | `[ActiveSession]` | Download empty template; exposes only column headers and dictionary options, accessible to any signed-in user |
| `POST` | `import/preview` | `[RolePermission]` | Upload and preview validation; queries the database for duplicates, so it must be authorized per resource |
| `POST` | `import/validate` | `[RolePermission]` | Re-validate after fixing invalid rows |
| `POST` | `import/error-report` | `[RolePermission]` | Export error report `.xlsx` |
| `POST` | `import/commit` | `[RolePermission]` + `[OperationLog]` | Commit rows by strategy; server re-validates and skips invalid rows |
| `GET` | `export` | `[RolePermission]` + `[OperationLog]` | Full `.xlsx` export under the current filters |

Do not downgrade `import/preview` to `[ActiveSession]`. Because it invokes `FindExistingKeysAsync` to check whether business keys exist, downgrading it would allow unauthorized users to probe existing records in the system.

In Menu Management in the admin UI, create button permissions for the five `[RolePermission]` endpoints using the format `METHOD:/full-route` (for example, `POST:/api/v1/sample-doc/import/preview`), matching the controller route. When pre-seeding custom menus in code, start menu IDs from `TenonSeedIds.ConsumerMin` (`1000`) to avoid colliding with built-in framework menus. `import/template` does not require a separate button permission.

On the frontend, both `web/` (Vue) and `web-react/` (React) ship a complete import wizard and export column picker—refer to the user management page to reuse them. After adding backend endpoints, run `npm run gen:api` in your chosen frontend directory to regenerate types, then bind the permission codes with `v-auth` (Vue) or `<Can code>` (React).

## Pre-Launch Checklist

Verify the following items using a regular account (not a super admin):

1. Upload an `.xlsx` file containing valid rows, duplicate business keys, and invalid dictionary values for preview, and confirm invalid rows are flagged accurately.
2. Fix the failing cells in the import wizard and re-validate, confirming that dictionary columns that passed initially are not misflagged as invalid.
3. Commit the import and verify that valid rows are saved, unfixed invalid rows are skipped, and tampered invalid payloads are rejected by the server.
4. Apply filters on the list page and export, verifying that the exported row count matches the filtered dataset (not truncated at 200 rows) and excludes records outside the account's data scope.
