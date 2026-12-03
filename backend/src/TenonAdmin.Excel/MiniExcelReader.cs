using System.Globalization;
using System.Runtime.CompilerServices;
using MiniExcelLibs;
using TenonAdmin.Core;

namespace TenonAdmin.Excel;

/// <summary>
/// <see cref="TenonAdmin.Core.IExcelReader"/> 的 MiniExcel 实现:流式读表头与数据行,不整表 ToList。
/// <para>表头与数据行统一走 <c>useHeaderRow: false</c> 按列标(A/B/C…)对齐,避免首行含首尾空格或同名表头时
/// 读写口径漂移;数值与日期按 <see cref="CultureInfo.InvariantCulture"/> 格式化,避免容器与本地区域设置差异。</para>
/// </summary>
public sealed class MiniExcelReader : IExcelReader
{
    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ReadHeadersAsync(Stream file, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureReadable(file);

        // useHeaderRow:false → 首行是数据,键为 A/B/C…,值为表头文本
        var first = MiniExcel.Query(file, useHeaderRow: false).Cast<IDictionary<string, object?>>().FirstOrDefault();
        if (first is null)
            return Task.FromResult<IReadOnlyList<string>>([]);

        // 按列序(A,B,C…)取表头;尾部全空列丢弃
        var headers = first.Values
            .Select(v => v?.ToString()?.Trim() ?? string.Empty)
            .ToList();
        while (headers.Count > 0 && headers[^1].Length == 0)
            headers.RemoveAt(headers.Count - 1);

        return Task.FromResult<IReadOnlyList<string>>(headers);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<IReadOnlyDictionary<string, string?>> ReadRowsAsync(
        Stream file,
        IReadOnlyDictionary<string, string> headerToKey,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        EnsureReadable(file);
        ArgumentNullException.ThrowIfNull(headerToKey);

        // 统一走 useHeaderRow:false:首行建「列标 → 目标列 Key」索引,与 ReadHeadersAsync 的 Trim 口径完全一致
        List<(string ColLetter, string Key)>? colBindings = null;
        var targetKeys = new List<string>(headerToKey.Count);

        foreach (var raw in MiniExcel.Query(file, useHeaderRow: false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (raw is not IDictionary<string, object?> dict)
                continue;

            if (colBindings is null)
            {
                colBindings = [];
                var claimedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 同时备一份 Trim 后的映射(兜底调用方传入带空格键或首行带首尾空格的情况)
                var trimmedMap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (h, k) in headerToKey)
                {
                    if (string.IsNullOrWhiteSpace(k)) continue;
                    var trimmedH = h.Trim();
                    trimmedMap.TryAdd(trimmedH, k.Trim());
                }

                foreach (var (colLetter, cell) in dict)
                {
                    var rawHeader = cell?.ToString() ?? string.Empty;
                    var trimmedHeader = rawHeader.Trim();
                    string? targetKey = null;
                    if (headerToKey.TryGetValue(rawHeader, out var exact) && !string.IsNullOrWhiteSpace(exact))
                        targetKey = exact.Trim();
                    else if (trimmedHeader.Length > 0 && trimmedMap.TryGetValue(trimmedHeader, out var byTrim))
                        targetKey = byTrim;

                    if (targetKey is null || !claimedKeys.Add(targetKey))
                        continue;

                    colBindings.Add((colLetter, targetKey));
                    targetKeys.Add(targetKey);
                }

                // 补齐已声明但未在表头出现的目标列(值为 null,保持与旧契约一致)
                foreach (var k in headerToKey.Values)
                {
                    if (string.IsNullOrWhiteSpace(k)) continue;
                    var tk = k.Trim();
                    if (claimedKeys.Add(tk))
                        targetKeys.Add(tk);
                }
                continue;
            }

            // 整行皆空 → 跳过(Excel 尾部常有空行)
            if (dict.Values.All(v => v is null || string.IsNullOrWhiteSpace(v.ToString())))
                continue;

            var row = new Dictionary<string, string?>(targetKeys.Count, StringComparer.Ordinal);
            foreach (var key in targetKeys)
                row[key] = null;

            foreach (var (colLetter, key) in colBindings)
            {
                if (dict.TryGetValue(colLetter, out var cell) && cell is not null)
                    row[key] = FormatCell(cell);
            }

            yield return row;
            // 让出一点调度点,便于取消令牌在密集读时生效
            await Task.Yield();
        }
    }

    private static string? FormatCell(object cell)
    {
        var text = cell switch
        {
            string s => s,
            DateTime dt => dt.TimeOfDay == TimeSpan.Zero
                ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            // Excel 数字格常把手机号/编码存成 double;安全整数范围内输出十进制整数,避免科学计数法
            double d when !double.IsNaN(d) && !double.IsInfinity(d) && Math.Truncate(d) == d && Math.Abs(d) < 1e15
                => ((long)d).ToString(CultureInfo.InvariantCulture),
            double d => d.ToString("G15", CultureInfo.InvariantCulture),
            decimal m => m.ToString("G29", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => cell.ToString(),
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static void EnsureReadable(Stream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!file.CanRead)
            throw new ArgumentException("导入流不可读。", nameof(file));
        if (file.CanSeek)
            file.Position = 0;
    }
}
