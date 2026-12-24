namespace TenonAdmin.Core;

/// <summary>导入模板生成(codec 层)。字典列要出真下拉,故此实现走 OpenXml 而非 MiniExcel(§2)。</summary>
public interface IExcelTemplateBuilder
{
    /// <summary>按给定模板规格生成带字段说明与下拉校验的 Excel 模板流。</summary>
    Task<Stream> BuildAsync(TemplateSpec spec, CancellationToken cancellationToken = default);
}
