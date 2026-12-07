namespace TenonAdmin.Storage.S3;

/// <summary>
/// S3 预签名 URL 生成能力（供需要前端直传或浏览器临时下载的消费方注入使用）。
/// <para>默认由 <see cref="S3FileStorage"/> 实现；内核 <c>IFileStorage</c> 保持零云厂商概念，两者各自通过 DI 暴露。</para>
/// </summary>
public interface IS3FilePresigner
{
    /// <summary>
    /// 生成对象读取预签名 URL（<c>GET</c>）。路径会先经越界校验并受 <see cref="S3StorageOptions.PublicEndpoint"/> 控制域名。
    /// </summary>
    /// <param name="relativePath">存储相对路径（与 <c>SysFile.StoragePath</c> 一致）。</param>
    /// <param name="expires">有效期（须在 1 秒..7 天之间；为空则取 <see cref="S3StorageOptions.DefaultPresignExpirySeconds"/>）。</param>
    /// <param name="downloadFileName">可选下载保存文件名；设置后会追加签名后的 <c>response-content-disposition=attachment; ...</c>。</param>
    /// <param name="contentType">可选覆盖响应的 MIME 类型（追加 <c>response-content-type</c>）。</param>
    string CreateDownloadUrl(string relativePath, TimeSpan? expires = null, string? downloadFileName = null, string? contentType = null);

    /// <summary>
    /// 生成对象直传预签名 URL（<c>PUT</c>）。如指定 <paramref name="contentType"/>，客户端上传时必须带一致的 <c>Content-Type</c> 头。
    /// </summary>
    /// <param name="relativePath">目标存储相对路径。</param>
    /// <param name="expires">有效期（须在 1 秒..7 天之间；为空则取 <see cref="S3StorageOptions.DefaultPresignExpirySeconds"/>）。</param>
    /// <param name="contentType">可选固定上传 MIME 类型（参与签名）。</param>
    string CreateUploadUrl(string relativePath, TimeSpan? expires = null, string? contentType = null);
}
