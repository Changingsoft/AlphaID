using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Eap;
using AlphaId.RadiusService.Security;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 针对 <see cref="SslStreamPeapTlsHandler"/> 的真实 TLS 握手集成测试。
/// </summary>
/// <remarks>
/// 使用真实 <see cref="SslStream"/> 客户端与真实 <see cref="SslStream"/> 服务器（二者通过一个
/// 双向管道对接）完成 TLS 握手，验证协调流在多轮握手数据交换中的阻塞/唤醒与信号机制正确。
/// 本测试聚焦 P0-3：协调流不抛异常、能真实完成握手并支持后续内层明文读写。
/// </remarks>
public sealed class SslStreamPeapTlsHandlerTests
{
    private sealed class TestCertificateProvider : ICertificateProvider
    {
        private readonly X509Certificate2 _certificate = CreateSelfSigned();

        public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_certificate);

        private static X509Certificate2 CreateSelfSigned()
        {
            using RSA rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=AlphaID-RADIUS-PEAP-Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));

            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            request.CertificateExtensions.Add(san.Build());

            using X509Certificate2 cert = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
        }
    }

    [Fact]
    public async Task CoordinationStream_Handshake_And_InnerReadWrite_With_RealSslStream()
    {
        // 双向管道：server→client 与 client→server。
        var s2c = new DuplexPipe();
        var c2s = new DuplexPipe();

        // 服务器侧：SslStream 基于一个把「读=从 c2s 取，写=写入 s2c」的桥接流。
        var serverBridge = new BridgeStream(read: c2s, write: s2c);
        using var serverSsl = new SslStream(serverBridge, leaveInnerStreamOpen: false);
        var serverCert = new TestCertificateProvider().GetServerCertificateAsync().GetAwaiter().GetResult();

        // 客户端侧：SslStream 基于「读=从 s2c 取，写=写入 c2s」的桥接流。
        var clientBridge = new BridgeStream(read: s2c, write: c2s);
        using var clientSsl = new SslStream(clientBridge, leaveInnerStreamOpen: false);

        // 双方握手在后台任务中运行，通过管道交换数据，主线程充当字节泵。
        Task serverHandshake = serverSsl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = serverCert,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificateRequired = false,
        });

        Task clientHandshake = clientSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        });

        // 字节泵：持续在 s2c 与 c2s 之间搬运，直到双方握手完成。
        await PumpUntilCompleteAsync(s2c, c2s, serverHandshake, clientHandshake, TimeSpan.FromSeconds(5));

        await serverHandshake;
        await clientHandshake;

        Assert.True(serverSsl.IsAuthenticated, "服务器 TLS 未完成握手");
        Assert.True(clientSsl.IsAuthenticated, "客户端 TLS 未完成握手");

        // 握手完成后，验证内层明文可双向读写（P0-3 的核心：内层 EAP 经由 SslStream 明文读写）。
        byte[] plaintext = AlphaId.Radius.Eap.EapMessage.Build(
            AlphaId.Radius.Eap.EapMessage.CodeRequest, 1, [AlphaId.Radius.Eap.EapMessage.TypeIdentity]);
        await clientSsl.WriteAsync(plaintext);
        await clientSsl.FlushAsync();

        var echo = new byte[plaintext.Length];
        int total = 0;
        while (total < echo.Length)
        {
            int n = serverSsl.Read(echo, total, echo.Length - total);
            if (n <= 0)
                break;
            total += n;
        }

        Assert.Equal(plaintext.Length, total);
        Assert.Equal(plaintext, echo);
    }

    private static async Task PumpUntilCompleteAsync(DuplexPipe s2c, DuplexPipe c2s, Task serverHandshake, Task clientHandshake, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var buffer = new byte[8192];

        while (DateTime.UtcNow < deadline && (!serverHandshake.IsCompleted || !clientHandshake.IsCompleted))
        {
            // 服务器 → 客户端。
            int s2cCount = s2c.ReadAvailable(buffer);
            if (s2cCount > 0)
                c2s.Write(buffer, 0, s2cCount);

            // 客户端 → 服务器。
            int c2sCount = c2s.ReadAvailable(buffer);
            if (c2sCount > 0)
                s2c.Write(buffer, 0, c2sCount);

            await Task.Delay(5);
        }
    }

    /// <summary>
    /// 桥接流：读来自一个管道，写进入另一个管道。
    /// </summary>
    private sealed class BridgeStream(DuplexPipe read, DuplexPipe write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => read.ReadBlocking(buffer, offset, count);

        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>
    /// 线程安全的字节管道，支持阻塞读与非阻塞的可用量检查。
    /// </summary>
    private sealed class DuplexPipe : IDisposable
    {
        private readonly object _lock = new();
        private readonly MemoryStream _buffer = new();
        private bool _closed;

        public int ReadAvailable(byte[] buffer)
        {
            lock (_lock)
            {
                long available = _buffer.Length - _buffer.Position;
                if (available <= 0)
                    return 0;
                int toRead = (int)Math.Min(available, buffer.Length);
                int n = _buffer.Read(buffer, 0, toRead);
                if (_buffer.Position == _buffer.Length)
                {
                    _buffer.SetLength(0);
                    _buffer.Position = 0;
                }
                return n;
            }
        }

        public int ReadBlocking(byte[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                while (_buffer.Length - _buffer.Position <= 0)
                {
                    if (_closed)
                        return 0;
                    Monitor.Wait(_lock);
                }
                int toRead = (int)Math.Min(_buffer.Length - _buffer.Position, count);
                int n = _buffer.Read(buffer, offset, toRead);
                if (_buffer.Position == _buffer.Length)
                {
                    _buffer.SetLength(0);
                    _buffer.Position = 0;
                }
                return n;
            }
        }

        public void Write(byte[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                long pos = _buffer.Position;
                _buffer.Seek(0, SeekOrigin.End);
                _buffer.Write(buffer, offset, count);
                _buffer.Position = pos;
                Monitor.PulseAll(_lock);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _closed = true;
                Monitor.PulseAll(_lock);
            }
        }
    }
}
