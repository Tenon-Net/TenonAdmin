using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace TenonAdmin.Tests;

/// <summary>
/// 回环假 SMTP 服务器(单会话,测试用):不支持 STARTTLS,声明 AUTH LOGIN 但不强制。
/// 记录命令、AUTH 凭据、RCPT 列表与 DATA 原文,供集成测试断言真实报文。
/// <c>silent</c> 模式只接受连接、从不应答,用于超时测试。
/// </summary>
internal sealed class FakeSmtpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly bool _silent;
    private readonly X509Certificate2? _tlsCertificate;
    private readonly CancellationTokenSource _cts = new();

    /// <param name="silent">只接受连接、从不应答(超时测试)</param>
    /// <param name="implicitTlsCertificate">给出证书则连接即 TLS(模拟 465 隐式 TLS)</param>
    public FakeSmtpServer(bool silent = false, X509Certificate2? implicitTlsCertificate = null)
    {
        _silent = silent;
        _tlsCertificate = implicitTlsCertificate;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Completion = Task.Run(RunAsync);
    }

    public int Port { get; }

    /// <summary>会话结束(QUIT / 断开 / 释放)后完成</summary>
    public Task Completion { get; }

    public List<string> Commands { get; } = [];
    public List<string> Recipients { get; } = [];
    public string? MailFrom { get; private set; }
    public bool UsedImplicitTls { get; private set; }
    public bool AuthAttempted { get; private set; }
    public string? AuthUser { get; private set; }
    public string? AuthPassword { get; private set; }

    /// <summary>DATA 段原文(已还原点填充),即完整 RFC 5322 报文</summary>
    public string Data { get; private set; } = "";

    private async Task RunAsync()
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
            if (_silent)
            {
                await Task.Delay(Timeout.Infinite, _cts.Token);
                return;
            }

            Stream stream = client.GetStream();
            if (_tlsCertificate is not null)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions { ServerCertificate = _tlsCertificate }, _cts.Token);
                UsedImplicitTls = true;
                stream = ssl;
            }
            var latin1 = Encoding.Latin1;
            using var reader = new StreamReader(stream, latin1);
            await using var writer = new StreamWriter(stream, latin1) { NewLine = "\r\n", AutoFlush = true };

            await writer.WriteLineAsync("220 localhost ESMTP");
            while (await reader.ReadLineAsync(_cts.Token) is { } line)
            {
                lock (Commands) Commands.Add(line);
                var verb = line.Split(' ', 2)[0].ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                    case "HELO":
                        await writer.WriteLineAsync("250-localhost");
                        await writer.WriteLineAsync("250-AUTH LOGIN");
                        await writer.WriteLineAsync("250 8BITMIME");
                        break;
                    case "AUTH":
                        AuthAttempted = true;
                        await HandleAuthAsync(line, reader, writer);
                        break;
                    case "MAIL":
                        MailFrom = line;
                        await writer.WriteLineAsync("250 OK");
                        break;
                    case "RCPT":
                        lock (Recipients) Recipients.Add(ExtractAddress(line));
                        await writer.WriteLineAsync("250 OK");
                        break;
                    case "DATA":
                        await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                        Data = await ReadDataAsync(reader);
                        await writer.WriteLineAsync("250 OK queued");
                        break;
                    case "QUIT":
                        await writer.WriteLineAsync("221 Bye");
                        return;
                    default:
                        await writer.WriteLineAsync("250 OK");
                        break;
                }
            }
        }
        catch (Exception) when (_cts.IsCancellationRequested) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task HandleAuthAsync(string line, StreamReader reader, StreamWriter writer)
    {
        // AUTH LOGIN [initial-response]
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string user;
        if (parts.Length >= 3)
        {
            user = Decode(parts[2]);
        }
        else
        {
            await writer.WriteLineAsync("334 VXNlcm5hbWU6");
            user = Decode((await reader.ReadLineAsync(_cts.Token)) ?? "");
        }
        await writer.WriteLineAsync("334 UGFzc3dvcmQ6");
        var password = Decode((await reader.ReadLineAsync(_cts.Token)) ?? "");
        AuthUser = user;
        AuthPassword = password;
        await writer.WriteLineAsync("235 2.7.0 Authentication successful");
    }

    private static string Decode(string base64) => Encoding.UTF8.GetString(Convert.FromBase64String(base64));

    private async Task<string> ReadDataAsync(StreamReader reader)
    {
        var sb = new StringBuilder();
        while (await reader.ReadLineAsync(_cts.Token) is { } l)
        {
            if (l == ".") break;
            sb.Append(l.StartsWith("..", StringComparison.Ordinal) ? l[1..] : l).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string ExtractAddress(string rcptLine)
    {
        var start = rcptLine.IndexOf('<');
        var end = rcptLine.IndexOf('>');
        return start >= 0 && end > start ? rcptLine[(start + 1)..end] : rcptLine;
    }

    /// <summary>生成回环用自签证书(localhost / 127.0.0.1)</summary>
    public static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // 经 PFX 往返,让私钥落成 SslStream 能直接用的形态(Linux 上 CreateSelfSigned 的临时密钥有时不可用于 TLS)
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try { Completion.Wait(TimeSpan.FromSeconds(2)); } catch { /* 会话任务的异常不影响释放 */ }
        _cts.Dispose();
    }
}
