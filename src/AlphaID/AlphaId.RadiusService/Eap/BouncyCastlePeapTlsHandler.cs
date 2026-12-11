using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Eap;

/// <summary>
/// 基于 BouncyCastle 的 PEAP TLS 隧道处理器。
/// </summary>
/// <remarks>
/// <para>
/// .NET 的 <see cref="System.Net.Security.SslStream"/> 无法导出 TLS master secret，而 PEAP 的
/// 802.1X PMK 必须由 TLS 会话导出的 MSK（RFC 5216）派生。因此改用 BouncyCastle 实现 TLS 服务器，
/// 在 <c>NotifyHandshakeComplete</c> 回调中提取 master secret 与双方随机数，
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
    private bool _disposed;

    public BouncyCastlePeapTlsHandler(ICertificateProvider certificateProvider, ILogger? logger = null)
    {
        _certificateProvider = certificateProvider;
        _logger = logger ?? NullLogger.Instance;
    }

    public bool IsHandshakeComplete => _acceptTask is { IsCompletedSuccessfully: true };

    public byte[] StartHandshake()
    {
        // TLS Start：空负载，等待客户端 ClientHello。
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
        }

        // 喂入客户端握手数据。
        _clientToServer!.Write(data);

        // 等待服务器产出握手数据（带超时，避免死锁）。
        // 收敛信号：服务端 BouncyCastle 写完本批后转去等客户端输入（_clientToServer 出现等待读者）。
        // 超时给到 30 秒：CI 双核 runner 高负载下 RSA 证书签名 + ECDHE-RSA 握手单批可能远超 5 秒，
        // 过短的超时会提前返回不完整数据、破坏握手（对端死等剩余字节而永久死锁）。
        byte[] output = _serverToClient!.DrainWithWait(_acceptTask!, TimeSpan.FromSeconds(30), _clientToServer);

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
        private readonly ILogger _logger;
        private byte[]? _msk;

        // 握手过程中 GetCredentials 会被 BouncyCastle 在后台 Accept 线程回调。证书结构转换与 RSA
        // 密钥参数导出（DotNetUtilities.GetKeyPair）耗时数百毫秒，若在回调里现做，会导致 ServerHello
        // 与 Certificate 消息之间出现长时间停顿——主线程的 DrainWithWait 会误以为 ServerHello 已写完整
        // 而提前取走，把一条半截 ServerHello 发给客户端，最终握手死锁。故在构造时一次性预加载缓存。
        private readonly Certificate _chain;
        private readonly AsymmetricKeyParameter _privateKey;

        public BcPeapServer(BcTlsCrypto crypto, X509Certificate2 certificate, ILogger logger) : base(crypto)
        {
            _logger = logger;

            var bcCert = DotNetUtilities.FromX509Certificate(certificate);
            var tlsCert = new BcTlsCertificate((BcTlsCrypto)Crypto, bcCert.CertificateStructure);
            _chain = new Certificate([tlsCert]);
            using var rsaKey = certificate.GetRSAPrivateKey();
            _privateKey = DotNetUtilities.GetKeyPair(rsaKey).Private;
        }

        /// <summary>握手完成后导出的 64 字节 MSK（RFC 5216）。</summary>
        public byte[]? Msk => _msk;

        protected override ProtocolVersion[] GetSupportedVersions()
        {
            // 仅支持 TLS 1.2：与 wpa_supplicant 的 PEAP 行为一致，且下方 cipher suite 均为 TLS 1.2 套件。
            // 若允许 TLS 1.3，SslStream 客户端会优先发起 TLS 1.3 握手，但无对应 TLS 1.3 套件，握手无法收敛。
            return [ProtocolVersion.TLSv12];
        }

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
            // 证书链与私钥已在构造时预加载（避免握手回调里的耗时密钥导出导致消息间停顿）。
            var sigAlg = new SignatureAndHashAlgorithm(HashAlgorithm.sha256, SignatureAlgorithm.rsa);
            return new BcDefaultTlsCredentialedSigner(
                new TlsCryptoParameters(m_context), (BcTlsCrypto)Crypto, _privateKey, _chain, sigAlg);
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

        // 正在阻塞等待读数据的消费者数量。BouncyCastle 后台线程调用 Read 且队列为空时会进入
        // Monitor.Wait，此时递增；读到数据返回时递减。该计数反映「生产者（BouncyCastle）已写完
        // 一批握手数据、转去等对端输入」的确定性状态，用于取代时间窗口猜测。
        private int _readersWaiting;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>是否至少有一个消费者正阻塞在 Read 等待数据（即生产者已写完、转去等对端输入）。</summary>
        public bool HasReaderWaiting
        {
            get
            {
                lock (_lock)
                {
                    return _readersWaiting > 0;
                }
            }
        }

        public override void Flush()
        {
        }

        public override void Write(ReadOnlySpan<byte> data)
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

        /// <summary>
        /// 取出队列字节；若为空则等待至有数据或握手完成（带超时）。
        /// </summary>
        /// <param name="handshakeTask">握手后台任务，完成即表示握手结束。</param>
        /// <param name="timeout">最长等待时长（兜底，正常应在确定性信号出现时提前返回）。</param>
        /// <param name="peerPipe">
        /// 对端 pipe。其 <see cref="HasReaderWaiting"/> 表示「生产者已写完本批数据、阻塞等待对端下一批输入」。
        /// 这是本批数据已写完整的确定性信号——BouncyCastle 写完 ServerHello+Certificate+ServerHelloDone
        /// 后，必然转去 Read 等客户端下一批（ClientKeyExchange），此时对端 pipe 出现等待读者。
        /// </param>
        /// <remarks>
        /// BouncyCastle 的 <see cref="TlsServerProtocol.Accept"/> 写一条握手消息（如 ServerHello 含扩展字段）
        /// 时会分多次 <see cref="Write(ReadOnlySpan{byte})"/>，而非一次性写完。若取到首批字节就立即返回，会把一条不完整的
        /// TLS record 拆给客户端，导致对端一直等待剩余数据而握手死锁。因此这里收集到「生产者转去等对端输入」
        /// 这一确定性信号为止，不再依赖 50ms 静默窗口的时间猜测。
        /// </remarks>
        public byte[] DrainWithWait(Task handshakeTask, TimeSpan timeout, PeapTlsPipe peerPipe)
        {
            var deadline = DateTime.UtcNow.Add(timeout);
            var collected = new List<byte>();

            while (DateTime.UtcNow < deadline)
            {
                byte[] output = Drain();
                if (output.Length > 0)
                {
                    collected.AddRange(output);
                    // 若生产者已转去等对端输入（对端 pipe 出现等待读者），说明本批已写完，可返回。
                    if (peerPipe.HasReaderWaiting)
                        break;
                    continue;
                }

                // 队列空闲：握手完成，或已收集到数据且生产者转去等输入，则返回累积数据。
                if (handshakeTask.IsCompleted)
                    break;

                if (collected.Count > 0 && peerPipe.HasReaderWaiting)
                    break;

                Thread.Sleep(2);
            }

            // 超时兜底：若直到超时握手仍未完成、且没能等到「生产者转去等对端」的确定性信号，
            // 说明本批数据可能不完整（如 RSA 证书签名被 CPU 争抢拖慢、只写了一半）。此时绝不能把
            // 半截 TLS record 返回给对端——对端会永久阻塞等剩余字节，导致握手死锁。直接抛异常快速失败。
            if (collected.Count > 0 && !handshakeTask.IsCompleted && !peerPipe.HasReaderWaiting)
            {
                throw new InvalidOperationException(
                    $"DrainWithWait 超时（{timeout.TotalSeconds} 秒）且未收到「本批写完」信号，数据可能不完整（已收集 {collected.Count} 字节），为避免握手死锁主动失败。");
            }

            return collected.ToArray();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                while (_queue.Count == 0)
                {
                    if (_closed)
                        return 0;
                    _readersWaiting++;
                    try
                    {
                        Monitor.Wait(_lock);
                    }
                    finally
                    {
                        _readersWaiting--;
                    }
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
