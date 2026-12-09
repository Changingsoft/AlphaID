using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Eap;

/// <summary>
/// 基于 BouncyCastle 的 PEAP TLS 隧道处理器，替代 <see cref="SslStreamPeapTlsHandler"/>。
/// </summary>
/// <remarks>
/// <para>
/// .NET 的 <see cref="System.Net.Security.SslStream"/> 无法导出 TLS master secret，而 PEAP 的
/// 802.1X PMK 必须由 TLS 会话导出的 MSK（RFC 5216）派生。因此改用 BouncyCastle 实现 TLS 服务器，
/// 在 <see cref="DefaultTlsServer.NotifyHandshakeComplete"/> 回调中提取 master secret 与双方随机数，
/// 导出 64 字节 MSK，供上层在 Access-Accept 中下发 MS-MPPE-Send/Recv-Key。
/// </para>
/// <para>
/// BouncyCastle 的 <see cref="TlsServerProtocol"/> 通过阻塞式桥接流（见 <see cref="PeapTlsPipe"/>）
/// 交换 TLS 记录。握手由后台线程执行 <c>Accept</c>，主线程（状态机驱动线程）通过
/// <c>OfferInput</c> / 读取桥接流输出逐轮喂数据。内层应用数据通过 <c>ReadApplicationData</c> /
/// <c>WriteApplicationData</c> 读写。
/// </para>
/// </remarks>
public sealed class BouncyCastlePeapTlsHandler : IPeapTlsHandler, IDisposable
{
    private readonly ICertificateProvider _certificateProvider;
    private readonly ILogger _logger;

    private X509Certificate2? _certificate;
    private TlsServerProtocol? _protocol;
    private PeapTlsPipe? _serverToClient; // 服务器输出 → 客户端
    private PeapTlsPipe? _clientToServer; // 客户端输入 → 服务器
    private Task? _acceptTask;
    private BcPeapServer? _server;
    private bool _handshakeStarted;
    private bool _disposed;

    public BouncyCastlePeapTlsHandler(ICertificateProvider certificateProvider, ILogger? logger = null)
    {
        _certificateProvider = certificateProvider;
        _logger = logger ?? NullLogger.Instance;
    }

    public bool IsHandshakeComplete => _acceptTask is { IsCompletedSuccessfully: true };

    public byte[] StartHandshake()
    {
        _handshakeStarted = false;
        // TLS Start：空负载，等待客户端 ClientHello（与 SslStreamPeapTlsHandler 一致）。
        return [];
    }

    public byte[] ProcessHandshake(ReadOnlySpan<byte> data)
    {
        if (_protocol == null)
        {
            // 首次收到 ClientHello：初始化证书、BouncyCastle 服务器与协议实例，启动后台握手。
            _certificate = _certificateProvider.GetServerCertificateAsync().GetAwaiter().GetResult();
            var crypto = new BcTlsCrypto(new SecureRandom());
            _server = new BcPeapServer(crypto, _certificate, _logger);

            _clientToServer = new PeapTlsPipe();
            _serverToClient = new PeapTlsPipe();
            _protocol = new TlsServerProtocol(_clientToServer, _serverToClient);

            _acceptTask = Task.Run(() => _protocol.Accept(_server));
            _handshakeStarted = true;
        }

        // 喂入客户端握手数据。
        _clientToServer!.Write(data);

        // 等待服务器产出握手数据（带超时，避免死锁）。
        byte[] output = _serverToClient!.DrainWithWait(_acceptTask!, TimeSpan.FromSeconds(5));

        if (_acceptTask!.IsCompleted)
        {
            // 彻底等待握手完成，捕获可能的异常。
            try
            {
                _acceptTask.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.LogWarning("BouncyCastle TLS 握手失败：{Message}", ex.Message);
                throw;
            }
        }

        return output;
    }

    public void WriteInner(byte[] plaintext)
    {
        ObjectDisposedException.ThrowIf(_protocol == null, this);
        _protocol!.WriteApplicationData(plaintext, 0, plaintext.Length);
    }

    public byte[] ReadInner(ReadOnlySpan<byte> ciphertext)
    {
        ObjectDisposedException.ThrowIf(_protocol == null, this);

        // 喂入客户端发来的内层密文。
        _clientToServer!.Write(ciphertext);

        // 从应用数据流读取解密后的内层明文。
        return ReadApplicationDataBlocking();
    }

    public byte[] DrainServerOutput()
        => _serverToClient?.Drain() ?? [];

    public void SetInnerAuthenticationResult(bool success)
    {
        // 内层结果由上层状态机维护。
    }

    public byte[]? GetMsk() => _server?.Msk;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _clientToServer?.Dispose();
        _serverToClient?.Dispose();
    }

    /// <summary>
    /// 从 BouncyCastle 应用数据流读取内层明文（阻塞直到有数据）。
    /// </summary>
    private byte[] ReadApplicationDataBlocking()
    {
        // TlsServerProtocol 继承 TlsProtocol，Stream 属性暴露应用数据流。
        Stream appStream = _protocol!.Stream;
        int first = appStream.ReadByte();
        if (first < 0)
            return [];

        var rest = new byte[4096];
        int restRead = appStream.Read(rest, 0, rest.Length);

        var buffer = new byte[1 + restRead];
        buffer[0] = (byte)first;
        Array.Copy(rest, 0, buffer, 1, restRead);
        return buffer;
    }

    /// <summary>
    /// BouncyCastle 的 PEAP TLS 服务器实现，捕获 master secret 与随机数，导出 MSK。
    /// </summary>
    private sealed class BcPeapServer : DefaultTlsServer
    {
        private readonly X509Certificate2 _certificate;
        private readonly ILogger _logger;
        private byte[]? _msk;

        public BcPeapServer(BcTlsCrypto crypto, X509Certificate2 certificate, ILogger logger) : base(crypto)
        {
            _certificate = certificate;
            _logger = logger;
        }

        /// <summary>握手完成后导出的 64 字节 MSK（RFC 5216）。</summary>
        public byte[]? Msk => _msk;

        protected override int[] GetSupportedCipherSuites()
        {
            // 与 wpa_supplicant / SslStream 客户端兼容的 TLS 1.2 ECDHE-RSA 套件。
            return
            [
                CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
                CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
                CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA,
                CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA,
            ];
        }

        public override TlsCredentials GetCredentials()
        {
            var bcCert = DotNetUtilities.FromX509Certificate(_certificate);
            var tlsCert = new BcTlsCertificate((BcTlsCrypto)Crypto, bcCert.CertificateStructure);
            var chain = new Certificate([tlsCert]);
            using var rsaKey = _certificate.GetRSAPrivateKey();
            _logger.LogDebug("BouncyCastle GetCredentials：私钥类型={KeyType}，HasPrivateKey={HasPrivate}",
                rsaKey?.GetType().FullName, _certificate.HasPrivateKey);
            var keyPair = DotNetUtilities.GetKeyPair(rsaKey);
            var sigAlg = new SignatureAndHashAlgorithm(HashAlgorithm.sha256, SignatureAlgorithm.rsa);
            return new BcDefaultTlsCredentialedSigner(
                new TlsCryptoParameters(m_context), (BcTlsCrypto)Crypto, keyPair.Private, chain, sigAlg);
        }

        public override void NotifyHandshakeComplete()
        {
            base.NotifyHandshakeComplete();

            // 必须在回调内同步提取：回调返回后 SecurityParameters.MasterSecret 会被清空。
            SecurityParameters sp = m_context.SecurityParameters;
            byte[] seed = new byte[sp.ClientRandom.Length + sp.ServerRandom.Length];
            sp.ClientRandom.CopyTo(seed, 0);
            sp.ServerRandom.CopyTo(seed, sp.ClientRandom.Length);

            TlsSecret keyMaterial = sp.MasterSecret.DeriveUsingPrf(
                PrfAlgorithm.tls_prf_sha256, "client EAP encryption", seed, 64);
            _msk = keyMaterial.Extract();

            _logger.LogDebug(
                "BouncyCastle PEAP 握手完成：CipherSuite={CipherSuite}，导出 MSK 64 字节",
                sp.CipherSuite);
        }
    }

    /// <summary>
    /// 阻塞式桥接流：BouncyCastle 的 TlsServerProtocol 通过它交换 TLS 记录。
    /// 读空时用 Monitor.Wait 阻塞等待，而非返回 EOF（否则握手在 SafeReadRecord 报 "Failed to read record"）。
    /// </summary>
    private sealed class PeapTlsPipe : Stream
    {
        private readonly object _lock = new();
        private readonly Queue<byte> _queue = new();
        private bool _closed;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public void Write(ReadOnlySpan<byte> data)
        {
            lock (_lock)
            {
                foreach (byte b in data)
                    _queue.Enqueue(b);
                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>取出当前队列中的全部字节（非阻塞）。</summary>
        public byte[] Drain()
        {
            lock (_lock)
            {
                byte[] result = _queue.ToArray();
                _queue.Clear();
                return result;
            }
        }

        /// <summary>取出队列字节；若为空则等待至有数据或握手完成（带超时）。</summary>
        public byte[] DrainWithWait(Task handshakeTask, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow.Add(timeout);
            while (DateTime.UtcNow < deadline)
            {
                byte[] output = Drain();
                if (output.Length > 0)
                    return output;
                if (handshakeTask.IsCompleted)
                    return [];
                Thread.Sleep(5);
            }
            return [];
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                while (_queue.Count == 0)
                {
                    if (_closed)
                        return 0;
                    Monitor.Wait(_lock);
                }

                int toRead = Math.Min(count, _queue.Count);
                for (int i = 0; i < toRead; i++)
                    buffer[offset + i] = _queue.Dequeue();
                return toRead;
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                for (int i = 0; i < count; i++)
                    _queue.Enqueue(buffer[offset + i]);
                Monitor.PulseAll(_lock);
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                lock (_lock)
                {
                    _closed = true;
                    Monitor.PulseAll(_lock);
                }
            }
            base.Dispose(disposing);
        }
    }
}
