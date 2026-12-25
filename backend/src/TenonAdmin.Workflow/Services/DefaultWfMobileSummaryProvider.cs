using System.Globalization;
using System.Text.Json;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.Workflow;

/// <summary>
/// <see cref="IWfMobileSummaryProvider"/> 默认实现：基于发布快照的动态表单 Schema 与当前节点字段权限投影只读摘要和附件签名直链。
/// 严格排除标记为 <see cref="WfFormPermAccess.Hidden"/> 的字段与附件。
/// </summary>
public class DefaultWfMobileSummaryProvider(
    ISqlSugarClient db,
    IFileUrlSigner? fileUrlSigner = null) : IWfMobileSummaryProvider
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico",
    };

    /// <inheritdoc />
    public virtual async Task<WfMobileSummaryProjection> BuildAsync(
        WfMobileSummaryContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(context.VisibleVariablesJson))
            return new WfMobileSummaryProjection();

        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(context.VisibleVariablesJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new WfMobileSummaryProjection();
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return new WfMobileSummaryProjection();
        }

        var schema = context.Model.FormSchema;
        if (schema is null || schema.Fields.Count == 0)
            return new WfMobileSummaryProjection { Fields = BuildFallbackFields(root) };

        var hidden = (context.Node.Props?.FormPerms ?? [])
            .Where(p => p is not null && p.Access == WfFormPermAccess.Hidden)
            .Select(p => p.Field)
            .ToHashSet(StringComparer.Ordinal);

        var userIds = new HashSet<long>();
        var fileIds = new HashSet<long>();
        foreach (var field in schema.Fields)
        {
            if (hidden.Contains(field.Key) || !root.TryGetProperty(field.Key, out var value))
                continue;
            if (field.Type == WfFormFieldType.User) CollectIds(value, userIds);
            else if (field.Type == WfFormFieldType.Attachment) CollectIds(value, fileIds);
        }

        var userMap = userIds.Count == 0
            ? new Dictionary<long, string>()
            : await WfListText.UserNamesAsync(db, userIds, cancellationToken);
        var fileMap = fileIds.Count == 0
            ? new Dictionary<long, SysFile>()
            : (await db.Queryable<SysFile>()
                .Where(f => fileIds.Contains(f.Id))
                .ToListAsync(cancellationToken))
                .ToDictionary(f => f.Id);

        var fields = new List<WfMobileSummaryFieldOutput>();
        var attachments = new List<WfMobileAttachmentOutput>();
        foreach (var field in schema.Fields)
        {
            if (hidden.Contains(field.Key) || !root.TryGetProperty(field.Key, out var value))
                continue;

            var label = string.IsNullOrWhiteSpace(field.Label) ? field.Key : field.Label.Trim();
            if (field.Type == WfFormFieldType.Attachment)
            {
                var ids = ExtractIds(value);
                foreach (var id in ids)
                {
                    if (!fileMap.TryGetValue(id, out var file))
                        continue;
                    attachments.Add(new WfMobileAttachmentOutput
                    {
                        Id = file.Id,
                        FieldLabel = label,
                        OriginalName = file.OriginalName,
                        Extension = file.Extension,
                        SizeBytes = file.SizeBytes,
                        PreviewKind = ResolvePreviewKind(file.Extension),
                        ViewUrl = fileUrlSigner?.BuildUrl(file.Id),
                    });
                }
                continue;
            }

            var formatted = FormatFieldValue(field, value, userMap);
            if (formatted is null)
                continue;

            fields.Add(new WfMobileSummaryFieldOutput
            {
                Key = field.Key,
                Label = label,
                Value = formatted,
                Kind = field.Type switch
                {
                    WfFormFieldType.Money => "money",
                    WfFormFieldType.Number => "number",
                    WfFormFieldType.Date or WfFormFieldType.Datetime => "date",
                    WfFormFieldType.Select or WfFormFieldType.MultiSelect => "select",
                    WfFormFieldType.User => "user",
                    _ => "text",
                },
            });
        }

        return new WfMobileSummaryProjection
        {
            Fields = fields,
            Attachments = attachments,
        };
    }

    private static string? ResolvePreviewKind(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return null;
        if (ImageExtensions.Contains(extension))
            return "image";
        if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
            return "pdf";
        return null;
    }

    private static List<WfMobileSummaryFieldOutput> BuildFallbackFields(JsonElement root)
    {
        var list = new List<WfMobileSummaryFieldOutput>();
        foreach (var prop in root.EnumerateObject())
        {
            var text = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.Number => prop.Value.GetRawText(),
                JsonValueKind.True => "是",
                JsonValueKind.False => "否",
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(text))
                continue;
            list.Add(new WfMobileSummaryFieldOutput
            {
                Key = prop.Name,
                Label = prop.Name,
                Value = text.Trim(),
                Kind = "text",
            });
        }
        return list;
    }

    private static string? FormatFieldValue(
        WfFormField field,
        JsonElement value,
        IReadOnlyDictionary<long, string> userMap)
    {
        switch (field.Type)
        {
            case WfFormFieldType.Money:
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var money))
                    return money.ToString("N2", CultureInfo.InvariantCulture);
                return value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

            case WfFormFieldType.Number:
                return value.ValueKind == JsonValueKind.Number
                    ? value.GetRawText()
                    : value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

            case WfFormFieldType.Date:
            case WfFormFieldType.Datetime:
                if (value.ValueKind != JsonValueKind.String) return null;
                var rawDate = value.GetString()?.Trim();
                if (string.IsNullOrEmpty(rawDate)) return null;
                if (field.Type == WfFormFieldType.Datetime
                    && DateTimeOffset.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
                    return dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                return rawDate;

            case WfFormFieldType.Select:
                if (value.ValueKind != JsonValueKind.String) return null;
                var code = value.GetString();
                return string.IsNullOrWhiteSpace(code) ? null : ResolveOptionLabel(field, code);

            case WfFormFieldType.MultiSelect:
                if (value.ValueKind != JsonValueKind.Array) return null;
                var labels = value.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => ResolveOptionLabel(field, item.GetString()!))
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToList();
                return labels.Count == 0 ? null : string.Join("、", labels);

            case WfFormFieldType.User:
                var names = ExtractIds(value)
                    .Select(id => userMap.TryGetValue(id, out var name) ? name : $"#{id}")
                    .ToList();
                return names.Count == 0 ? null : string.Join("、", names);

            default:
                var text = value.ValueKind == JsonValueKind.String
                    ? value.GetString()
                    : value.ValueKind == JsonValueKind.Number
                        ? value.GetRawText()
                        : value.ValueKind is JsonValueKind.True ? "是"
                        : value.ValueKind is JsonValueKind.False ? "否"
                        : null;
                return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
    }

    private static string ResolveOptionLabel(WfFormField field, string value)
    {
        if (field.Props?.TryGetValue("options", out var options) == true
            && options.ValueKind == JsonValueKind.Array)
        {
            foreach (var option in options.EnumerateArray())
            {
                if (option.TryGetProperty("value", out var v)
                    && v.ValueKind == JsonValueKind.String
                    && string.Equals(v.GetString(), value, StringComparison.Ordinal)
                    && option.TryGetProperty("label", out var l)
                    && l.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(l.GetString()))
                {
                    return l.GetString()!;
                }
            }
        }
        return value;
    }

    private static void CollectIds(JsonElement value, HashSet<long> target)
    {
        foreach (var id in ExtractIds(value))
            target.Add(id);
    }

    private static List<long> ExtractIds(JsonElement value)
    {
        var ids = new List<long>();
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                if (TryReadId(item, out var id)) ids.Add(id);
        }
        else if (TryReadId(value, out var single))
        {
            ids.Add(single);
        }
        return ids;
    }

    private static bool TryReadId(JsonElement element, out long id)
    {
        id = 0;
        if (element.ValueKind == JsonValueKind.Number)
            return element.TryGetInt64(out id) && id > 0;
        if (element.ValueKind != JsonValueKind.String)
            return false;
        return long.TryParse(element.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
    }
}
