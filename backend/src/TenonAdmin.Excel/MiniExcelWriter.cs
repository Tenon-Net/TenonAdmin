using System.Data;
using MiniExcelLibs;
using TenonAdmin.Core;

namespace TenonAdmin.Excel;

/// <summary>
/// <see cref="TenonAdmin.Core.IExcelWriter"/> 的 MiniExcel 实现:把已完成字典翻译的 <see cref="ExportSheet"/> 写成 xlsx 流。
/// </summary>
public sealed class MiniExcelWriter : IExcelWriter
{
    private static readonly char[] InvalidSheetNameChars = [':', '\\', '/', '?', '*', '[', ']'];

    /// <inheritdoc />
    public async Task<Stream> WriteAsync(ExportSheet sheet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        cancellationToken.ThrowIfCancellationRequested();
        AdminException.ThrowIf(sheet.Columns is null || sheet.Columns.Count == 0, ErrorCode.ExportColumnInvalid);

        var sheetName = SanitizeSheetName(sheet.SheetName);

        // DataTable 能在 0 数据行时仍写出表头(纯 Dictionary 列表空时 MiniExcel 不知道列)。
        // 同名 Title 自动消歧,并按列下标赋值,避免重复标题触发 DuplicateNameException。
        var table = new DataTable(sheetName);
        foreach (var col in sheet.Columns)
        {
            var baseTitle = string.IsNullOrWhiteSpace(col.Title) ? col.Key : col.Title;
            var name = baseTitle;
            var suffix = 2;
            while (table.Columns.Contains(name))
                name = $"{baseTitle} ({suffix++})";
            table.Columns.Add(name, typeof(object));
        }

        foreach (var row in sheet.Rows)
        {
            var dr = table.NewRow();
            for (var i = 0; i < sheet.Columns.Count; i++)
            {
                var col = sheet.Columns[i];
                if (row.TryGetValue(col.Key, out var val) && val is not null)
                    dr[i] = val is string s ? (object?)ExcelSanitizer.Escape(s) ?? DBNull.Value : val;
                else
                    dr[i] = DBNull.Value;
            }
            table.Rows.Add(dr);
        }

        var ms = new MemoryStream();
        await ms.SaveAsAsync(
            table,
            printHeader: true,
            sheetName: sheetName,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        ms.Position = 0;
        return ms;
    }

    internal static string SanitizeSheetName(string? raw, string fallback = "Sheet1")
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var chars = raw.Trim().Where(c => !InvalidSheetNameChars.Contains(c)).ToArray();
        var cleaned = new string(chars).Trim('\'');
        if (cleaned.Length == 0) return fallback;
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }
}
