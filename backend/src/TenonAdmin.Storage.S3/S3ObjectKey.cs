namespace TenonAdmin.Storage.S3;

/// <summary>
/// 对象键与相对路径安全归一化（纵深防御 §14）：无论上游是否已重写文件名，在存储层再堵死路径穿越、绝对路径、反斜杠与空段。
/// </summary>
internal static class S3ObjectKey
{
    /// <summary>规范化调用方传入的相对路径，越界或含危险字符时抛出 <see cref="InvalidOperationException"/>。</summary>
    public static string NormalizeRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new InvalidOperationException("存储相对路径不能为空。");

        if (relativePath.StartsWith('/') || relativePath.StartsWith('\\') ||
            relativePath.Contains('\\') || relativePath.Contains(':') ||
            relativePath.Any(char.IsControl))
        {
            throw new InvalidOperationException($"非法存储路径（不允许根路径、反斜杠、盘符或控制字符）：{relativePath}");
        }

        var segments = relativePath.Split('/');
        foreach (var seg in segments)
        {
            if (string.IsNullOrEmpty(seg) || seg is "." or "..")
                throw new InvalidOperationException($"非法存储路径（不允许空段或相对跳转段）：{relativePath}");
        }

        return string.Join('/', segments);
    }

    /// <summary>规范化可选的桶内目录前缀（允许首尾斜杠并自动剥除，内部逐段禁空/禁跳转）。</summary>
    public static string NormalizePrefix(string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix)) return string.Empty;

        if (prefix.Contains('\\') || prefix.Contains(':') || prefix.Any(char.IsControl))
            throw new InvalidOperationException($"非法 KeyPrefix（不允许反斜杠、盘符或控制字符）：{prefix}");

        var trimmed = prefix.Trim('/');
        if (string.IsNullOrEmpty(trimmed)) return string.Empty;

        var segments = trimmed.Split('/');
        foreach (var seg in segments)
        {
            if (string.IsNullOrEmpty(seg) || seg is "." or "..")
                throw new InvalidOperationException($"非法 KeyPrefix（不允许空段或相对跳转段）：{prefix}");
        }

        return string.Join('/', segments);
    }

    /// <summary>把已规范化的前缀与相对路径安全拼接为对象键。</summary>
    public static string Combine(string normalizedPrefix, string normalizedRelativePath) =>
        string.IsNullOrEmpty(normalizedPrefix)
            ? normalizedRelativePath
            : $"{normalizedPrefix}/{normalizedRelativePath}";
}
