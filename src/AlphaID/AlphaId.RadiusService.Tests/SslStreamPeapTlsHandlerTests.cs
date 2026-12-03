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
/// 使用真实 <see cref="SslStream"/> 客户端驱动生产侧的 <see cref="SslStreamPeapTlsHandler"/>，
/// 通过 <see cref="DuplexPipe"/> + <see cref="BridgeStream"/> 双向对接完成完整 TLS 握手，
/// 验证协调流不抛异常、能真实完成握手并支持后续内层明文读写（P0-3）。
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
    public async Task SslStreamPeapTlsHandler_CompletesFullHandshake_WithRealClient()
    {
        // 直接驱动 SslStreamPeapTlsHandler：验证其协调流能真实完成完整 TLS 握手。
        // 这是 P0-3 修复（CoordinationStream.Read 流式语义 + StartHandshake 惰性初始化）的直接验证。
        var handler = new SslStreamPeapTlsHandler(new TestCertificateProvider());
        handler.StartHandshake(); // 返回空（TLS Start）

        // 真实 SslStream 客户端，通过管道对接 handler 的轮询式接口。
        var c2s = new DuplexPipe();   // 客户端密文 → 服务器
        var s2c = new DuplexPipe();   // 服务器密文 → 客户端
        var bridge = new BridgeStream(read: s2c, write: c2s);
        using var clientSsl = new SslStream(bridge, leaveInnerStreamOpen: false);

        Task clientHandshake = clientSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            // 固定 TLS 1.2：进程内客户端/服务器同时启用 TLS 1.3 时偶发 SSPI 算法协商失败，
            // 与协调流逻辑无关，固定协议可消除该偶发。
            EnabledSslProtocols = SslProtocols.Tls12,
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        }, TestContext.Current.CancellationToken);

        var buf = new byte[8192];
        var deadline = DateTime.UtcNow.AddSeconds(15);
        int rounds = 0;

        // 主动等待客户端写出首个握手数据（ClientHello）。
        int initial = 0;
        var waitDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < waitDeadline && initial == 0)
        {
            initial = c2s.ReadAvailable(buf);
            if (initial == 0)
                await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(initial > 0, "客户端未产出 ClientHello");

        byte[] clientHello = buf.AsSpan(0, initial).ToArray();
        byte[] serverHello = handler.ProcessHandshake(clientHello);
        if (serverHello.Length > 0)
            s2c.Write(serverHello, 0, serverHello.Length);

        // 后续多轮握手：客户端 → 服务器 → 客户端。
        while (DateTime.UtcNow < deadline && rounds < 200 && !(handler.IsHandshakeComplete && clientHandshake.IsCompleted))
        {
            rounds++;

            // 客户端 → 服务器。
            int c2sLen = c2s.ReadAvailable(buf);
            if (c2sLen > 0)
            {
                byte[] clientData = buf.AsSpan(0, c2sLen).ToArray();
                byte[] handshakeOutput = handler.ProcessHandshake(clientData);
                if (handshakeOutput.Length > 0)
                    s2c.Write(handshakeOutput, 0, handshakeOutput.Length);
            }

            // 服务器 → 客户端（残留输出）。
            byte[] serverOutput = handler.DrainServerOutput();
            if (serverOutput.Length > 0)
                s2c.Write(serverOutput, 0, serverOutput.Length);

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        if (!clientHandshake.IsCompleted)
        {
            byte[] serverOutput = handler.DrainServerOutput();
            if (serverOutput.Length > 0)
                s2c.Write(serverOutput, 0, serverOutput.Length);
            await Task.WhenAny(clientHandshake, Task.Delay(3000, TestContext.Current.CancellationToken));
        }

        Assert.True(handler.IsHandshakeComplete, $"服务器握手未完成（{rounds} 轮）");
        Assert.True(clientHandshake.IsCompletedSuccessfully, $"客户端握手未成功（{rounds} 轮）：{clientHandshake.Exception?.InnerException?.Message}");

        // 握手完成后验证内层明文可经 handler 的 WriteInner/DrainServerOutput 与客户端 SslStream 双向读写。
        byte[] innerPlain = AlphaId.Radius.Eap.EapMessage.Build(
            AlphaId.Radius.Eap.EapMessage.CodeRequest, 3, [AlphaId.Radius.Eap.EapMessage.TypeIdentity]);
        handler.WriteInner(innerPlain);
        byte[] serverCipher = handler.DrainServerOutput();
        Assert.NotEmpty(serverCipher);

        s2c.Write(serverCipher, 0, serverCipher.Length);
        var readBack = new byte[innerPlain.Length];
        int got = 0;
        while (got < innerPlain.Length)
        {
            int n = clientSsl.Read(readBack, got, innerPlain.Length - got);
            if (n <= 0)
                break;
            got += n;
        }
        Assert.Equal(innerPlain.Length, got);
        Assert.Equal(innerPlain, readBack);

        handler.Dispose();
    }
}
