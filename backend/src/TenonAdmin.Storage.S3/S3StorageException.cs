using System.Net;

namespace TenonAdmin.Storage.S3;

/// <summary>
/// 调用 S3 兼容存储接口返回非预期 HTTP 状态或 XML 错误体时抛出的异常，附带结构化诊断上下文。
/// </summary>
public class S3StorageException : InvalidOperationException
{
    /// <summary>初始化 S3 存储异常。</summary>
    public S3StorageException(string message, HttpStatusCode? statusCode = null, string? errorCode = null, string? requestId = null, Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        RequestId = requestId;
    }

    /// <summary>S3 网关返回的 HTTP 状态码（如有）。</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>S3 XML 错误响应中的 <c>&lt;Code&gt;</c> 字段（如 <c>NoSuchBucket</c>、<c>SignatureDoesNotMatch</c>）。</summary>
    public string? ErrorCode { get; }

    /// <summary>S3 返回的 <c>RequestId</c> 或 <c>x-amz-request-id</c> 头。</summary>
    public string? RequestId { get; }
}
