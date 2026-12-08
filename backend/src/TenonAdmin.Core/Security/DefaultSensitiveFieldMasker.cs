using System.Text;

namespace TenonAdmin.Core;

/// <summary>
/// 默认敏感字段展示脱敏器（零外部依赖，按 Unicode 码点安全切分，避免拆断代理对）。
/// 各分类规则方法均为 <c>virtual</c>，便于消费方局部覆写。
/// </summary>
public class DefaultSensitiveFieldMasker : ISensitiveFieldMasker
{
    /// <summary>无状态共享默认实例，供未注入自定义实现时的兜底调用避免重复分配。</summary>
    public static DefaultSensitiveFieldMasker Instance { get; } = new();

    /// <inheritdoc />
    public virtual string? Mask(string? value, SensitiveMaskKind kind = SensitiveMaskKind.Generic)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var trimmed = value.Trim();
        return kind switch
        {
            SensitiveMaskKind.Phone => MaskPhone(trimmed),
            SensitiveMaskKind.Email => MaskEmail(trimmed),
            SensitiveMaskKind.IdCard => MaskIdCard(trimmed),
            SensitiveMaskKind.BankCard => MaskBankCard(trimmed),
            SensitiveMaskKind.Name => MaskName(trimmed),
            _ => MaskGeneric(trimmed),
        };
    }

    /// <summary>手机号脱敏：长度≥8 保留前3后4；5~7 保留前2后2；2~4 仅留首字符+****；1位返回*。</summary>
    protected virtual string MaskPhone(string value)
    {
        var runes = ToRunes(value);
        return runes.Count switch
        {
            >= 8 => SliceRunes(runes, 0, 3) + "****" + SliceRunes(runes, runes.Count - 4, 4),
            >= 5 => SliceRunes(runes, 0, 2) + "****" + SliceRunes(runes, runes.Count - 2, 2),
            >= 2 => SliceRunes(runes, 0, 1) + "****",
            _ => "*",
        };
    }

    /// <summary>邮箱脱敏：本地部分 1 位→*，2 位→首字符+*，≥3 位→前2位+***，域名完整保留；非标准邮箱回落通用规则。</summary>
    protected virtual string MaskEmail(string value)
    {
        var at = value.IndexOf('@');
        if (at <= 0 || at == value.Length - 1)
            return MaskGeneric(value);

        var localRunes = ToRunes(value[..at]);
        var domain = value[at..];
        var maskedLocal = localRunes.Count switch
        {
            <= 1 => "*",
            2 => SliceRunes(localRunes, 0, 1) + "*",
            _ => SliceRunes(localRunes, 0, 2) + "***",
        };
        return maskedLocal + domain;
    }

    /// <summary>身份证号脱敏：长度≥10 保留前3后4（中间至少4个*），否则回落通用规则。</summary>
    protected virtual string MaskIdCard(string value)
    {
        var runes = ToRunes(value);
        if (runes.Count < 10) return MaskGeneric(value);
        return SliceRunes(runes, 0, 3)
            + new string('*', Math.Max(4, runes.Count - 7))
            + SliceRunes(runes, runes.Count - 4, 4);
    }

    /// <summary>银行卡号脱敏：长度≥10 保留前4后4，否则回落通用规则。</summary>
    protected virtual string MaskBankCard(string value)
    {
        var runes = ToRunes(value);
        if (runes.Count < 10) return MaskGeneric(value);
        return SliceRunes(runes, 0, 4) + "****" + SliceRunes(runes, runes.Count - 4, 4);
    }

    /// <summary>姓名脱敏：1字→*；2字→首字+*；≥3字→首字+中间*+末字。</summary>
    protected virtual string MaskName(string value)
    {
        var runes = ToRunes(value);
        return runes.Count switch
        {
            <= 1 => "*",
            2 => SliceRunes(runes, 0, 1) + "*",
            _ => SliceRunes(runes, 0, 1) + new string('*', runes.Count - 2) + SliceRunes(runes, runes.Count - 1, 1),
        };
    }

    /// <summary>通用文本脱敏：≤1→*；2→首字符+*；3~5→首尾各1+***；≥6→前2后2+****。</summary>
    protected virtual string MaskGeneric(string value)
    {
        var runes = ToRunes(value);
        return runes.Count switch
        {
            <= 1 => "*",
            2 => SliceRunes(runes, 0, 1) + "*",
            <= 5 => SliceRunes(runes, 0, 1) + "***" + SliceRunes(runes, runes.Count - 1, 1),
            _ => SliceRunes(runes, 0, 2) + "****" + SliceRunes(runes, runes.Count - 2, 2),
        };
    }

    private static List<Rune> ToRunes(string value)
    {
        var list = new List<Rune>(value.Length);
        foreach (var rune in value.EnumerateRunes())
            list.Add(rune);
        return list;
    }

    private static string SliceRunes(List<Rune> runes, int start, int count)
    {
        var sb = new StringBuilder(count * 2);
        var end = start + count;
        for (var i = start; i < end; i++)
            sb.Append(runes[i]);
        return sb.ToString();
    }
}
