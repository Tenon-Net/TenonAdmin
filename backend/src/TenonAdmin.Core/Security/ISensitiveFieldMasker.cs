namespace TenonAdmin.Core;

/// <summary>
/// 敏感字段展示脱敏器（扩展点）。
/// <para>默认实现 <see cref="DefaultSensitiveFieldMasker"/> 按字段类别保留必要识别前缀/后缀，其余以星号掩码；
/// 消费方可在 <c>AddTenonAdmin()</c> 之前注册自定义实现接管全站脱敏格式。</para>
/// </summary>
public interface ISensitiveFieldMasker
{
    /// <summary>按指定敏感类别对展示文本进行脱敏；空字符串或空白文本原样返回。</summary>
    /// <param name="value">原始文本。</param>
    /// <param name="kind">敏感字段类别。</param>
    /// <returns>脱敏后的文本。</returns>
    string? Mask(string? value, SensitiveMaskKind kind = SensitiveMaskKind.Generic);
}
