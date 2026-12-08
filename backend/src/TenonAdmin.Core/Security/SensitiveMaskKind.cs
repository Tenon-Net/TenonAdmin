namespace TenonAdmin.Core;

/// <summary>
/// 敏感字段脱敏类别（供 <see cref="ISensitiveFieldMasker"/> 识别常见展示格式）。
/// </summary>
public enum SensitiveMaskKind
{
    /// <summary>手机号（保留前 3 后 4，其余掩码）。</summary>
    Phone = 0,

    /// <summary>电子邮箱（保留本地部分前 2 位与域名，其余掩码）。</summary>
    Email = 1,

    /// <summary>身份证号（保留前 3 后 4，其余掩码）。</summary>
    IdCard = 2,

    /// <summary>银行卡号（保留前 4 后 4，其余掩码）。</summary>
    BankCard = 3,

    /// <summary>人员姓名（两字掩末位，三字及以上仅留首尾）。</summary>
    Name = 4,

    /// <summary>通用敏感文本。</summary>
    Generic = 5,
}
