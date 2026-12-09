using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Eap;

/// <summary>
/// 基于 <see cref="SslStream"/> 的 PEAP TLS 隧道处理器。
/// </summary>
/// <remarks>
/// <para>
/// PEAP 的 TLS 握手数据在 RADIUS 的 EAP 消息中传递（UDP 无连接），因此使用内存流桥接
/// <see cref="SslStream"/> 的读写。服务器产生的密文进入待发送队列（<see cref="DrainServerOutput"/> 取出），
/// 客户端发来的密文喂入 <see cref="ProcessHandshake"/> / <see cref="ReadInner"/> 供 SslStream 解密。
/// </para>
/// <para>
/// 握手时序（对齐 FreeRADIUS / wpa_supplicant 的 PEAP 实现）：
/// <list type="number">
///   <item>服务器发出 TLS Start 信号（空负载的 EAP-Request/PEAP）。</item>
///   <item>客户端回 ClientHello。</item>
///   <item>服务器此时启动 <c>SslStream.AuthenticateAsServerAsync</c>，产出 ServerHello + 证书等。</item>
///   <item>多轮交换握手数据，直至握手完成。</item>
/// </list>
/// 之所以在收到 ClientHello 后才启动服务器握手，是因为 .NET <see cref="SslStream"/> 服务器端
/// 握手是「先读 ClientHello，再写 ServerHello」，必须由客户端先发起。
/// </para>
/// <para>
/// 握手完成后，内层 EAP 通过同步的 <c>SslStream.Read</c> / <c>SslStream.Write</c>
/// 在协调流上读写明文。
/// </para>
/// <para>
/// <b>关键不变量：只覆盖 <c>Read</c>，绝不覆盖 <c>ReadAsync</c>。</b>
/// 若同时覆盖 <c>Read</c> 与 <c>ReadAsync</c>，SslStream 会在异步握手（走 <c>ReadAsync</c>）
/// 与握手后的内层读（走同步 <c>Read</c>）之间混用两套读机制，破坏 Schannel 的解密状态，
/// 导致内层应用数据解密失败（<c>0x80090330 SEC_E_DECRYPT_FAILURE</c>）。协调流只实现同步
/// <c>Read</c>，让 SslStream 全程走同一套同步读路径（与测试驱动 <c>BridgeStream</c> 的成功模式一致）。
/// </para>
/// </remarks>
public sealed class SslStreamPeapTlsHandler : IPeapTlsHandler, IDisposable
{
    private readonly ICertificateProvider _certificateProvider;
    private readonly ILogger _logger;
    private readonly CoordinationStream _coordination;
    private X509Certificate2? _certificate;
    private SslStream? _sslStream;
    private Task? _handshakeTask;
    private bool _handshakeStarted;

    // volatile：握手完成标志由 ProcessHandshake 所在线程写入，由 IsHandshakeComplete 在
    // 状态机驱动的其他线程上读取。跨线程读写必须保证内存可见性，否则读取侧可能看不到
    // 已写入的 true（.NET 内存模型下非 volatile 字段的跨线程可见性无保证）。
    private volatile bool _handshakeComplete;
    private bool _disposed;

    public SslStreamPeapTlsHandler(ICertificateProvider certificateProvider, ILogger? logger = null)
    {
        _certificateProvider = certificateProvider;
        _logger = logger ?? NullLogger.Instance;
        _coordination = new CoordinationStream(_logger);
    }

    public bool IsHandshakeComplete => _handshakeComplete;

    /// <summary>
    /// 启动 TLS 握手阶段：返回一个空负载（TLS Start 信号），提示客户端先发 ClientHello。
    /// </summary>
    /// <remarks>
    /// 证书的获取延迟到首次 <see cref="ProcessHandshake"/>（收到 ClientHello）时才进行，
    /// 避免在同步上下文中通过 <c>GetAwaiter().GetResult()</c> 阻塞获取，导致线程池饥饿/死锁。
    /// </remarks>
    public byte[] StartHandshake()
    {
        _handshakeStarted = false;

        // TLS Start：空负载，等待客户端 ClientHello。
        return [];
    }

    public byte[] ProcessHandshake(ReadOnlySpan<byte> data)
    {
        // 首次收到 ClientHello 时，惰性初始化 SslStream 与证书。
        if (_sslStream == null)
        {
            // 证书获取在服务器握手启动线程上同步完成。StoreCertificateProvider 从证书库读取，
            // 无真正的异步 IO，同步等待是安全的（避免跨线程上下文切换）。
            _certificate = _certificateProvider.GetServerCertificateAsync().GetAwaiter().GetResult();
            _sslStream = new SslStream(_coordination, leaveInnerStreamOpen: false);
        }

        // 喂入客户端握手数据，唤醒阻塞中的 SslStream 继续握手。
        _coordination.WriteClientData(data);

        // 若尚未启动服务器握手，则在收到首个 ClientHello 后启动。
        if (!_handshakeStarted)
        {
            _handshakeStarted = true;
            _handshakeTask = _sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate!,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificateRequired = false,
            });
        }

        // 返回服务器新产生的握手数据（可能为空，表示仍等待更多客户端数据）。
        byte[] output = DrainServerOutputWithWait();

        // 检查握手是否完成。
        if (_handshakeTask is { IsCompleted: true })
        {
            // 彻底等待握手任务完成，确保 SslStream 内部读状态机（_nestedRead 标志）完整复位。
            _handshakeTask.GetAwaiter().GetResult();
            _handshakeComplete = true;

            // 诊断：握手完成时客户端数据队列是否仍有残留字节（若 >0，说明客户端 Finished
            // 未被完整消费，读密钥切换可能不完整）。
            _logger.LogDebug(
                "[诊断] 握手完成时残留 ClientData={Residual}，挂起读={PendingReaders}",
                _coordination.ClientDataLength, _coordination.PendingReadCount);

            _logger.LogDebug(
                "[诊断] 握手完成：TaskStatus={Status}，IsAuthenticated={Auth}，" +
                "SslProtocol={SslProtocol}，CipherSuite={CipherSuite}，CipherAlg={CipherAlg}，CipherStrength={CipherStrength}，" +
                "HashAlg={HashAlg}，KeyExchangeAlg={KeyExchangeAlg}，KeyExchangeStrength={KeyExchangeStrength}",
                _handshakeTask.Status, _sslStream.IsAuthenticated,
                _sslStream.SslProtocol, _sslStream.NegotiatedCipherSuite,
                _sslStream.CipherAlgorithm, _sslStream.CipherStrength,
                _sslStream.HashAlgorithm, _sslStream.KeyExchangeAlgorithm, _sslStream.KeyExchangeStrength);
        }

        return output;
    }

    public void WriteInner(byte[] plaintext)
    {
        ObjectDisposedException.ThrowIf(_sslStream == null, this);
        _logger.LogDebug("[诊断] WriteInner：明文长度={PlainLen}，明文HEX={PlainHex}",
            plaintext.Length, Convert.ToHexString(plaintext));
        _sslStream.Write(plaintext);
        _sslStream.Flush();
    }

    public byte[] ReadInner(ReadOnlySpan<byte> ciphertext)
    {
        ObjectDisposedException.ThrowIf(_sslStream == null, this);

        // 喂入客户端发来的密文。
        _coordination.WriteClientData(ciphertext);

        _logger.LogDebug(
            "[诊断] ReadInner：喂入后 ClientData={ClientData}，IsAuthenticated={Auth}，挂起读={PendingReaders}",
            _coordination.ClientDataLength, _sslStream.IsAuthenticated, _coordination.PendingReadCount);

        // 从 SslStream 读取解密后的内层明文。
        return _coordination.ReadPlaintextFromSslStream(_sslStream);
    }

    public byte[] DrainServerOutput() => _coordination.DrainServerOutput();

    public void SetInnerAuthenticationResult(bool success)
    {
        // 内层结果由上层状态机维护；此处预留以便未来发送内层 EAP-Success/Failure。
    }

    /// <summary>
    /// SslStream 无法导出 TLS master secret，因此本实现不支持导出 MSK，恒返回 null。
    /// PEAP 的 MS-MPPE 密钥必须改用 <see cref="BouncyCastlePeapTlsHandler"/>。
    /// </summary>
    public byte[]? GetMsk() => null;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _coordination.Dispose();
        _sslStream?.Dispose();
    }

    /// <summary>
    /// 取出服务器待发送的密文；若暂时为空则等待 SslStream 产出（带超时，避免死锁）。
    /// </summary>
    private byte[] DrainServerOutputWithWait()
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            byte[] output = _coordination.DrainServerOutput();
            if (output.Length > 0)
                return output;

            // 若握手任务已完成（可能失败）则立即返回空。
            if (_handshakeTask is { IsCompleted: true })
                return [];

            Thread.Sleep(10);
        }

        return [];
    }

    /// <summary>
    /// 协调流：桥接 SslStream 的阻塞读写与 RADIUS 的逐轮数据交换。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    ///   <item>SslStream 读取（Read）：从客户端数据队列取数据；若为空则阻塞等待下一轮。</item>
    ///   <item>SslStream 写入（Write）：进入服务器输出队列，由 <see cref="DrainServerOutput"/> 取出。</item>
    /// </list>
    /// 信号统一使用 <c>Monitor.Wait</c> / <c>Monitor.PulseAll</c>，保证读写两侧同步。
    /// 只覆盖同步 <c>Read</c>，不覆盖 <c>ReadAsync</c>（见类级注释的「关键不变量」）。
    /// </remarks>
    private sealed class CoordinationStream : Stream
    {
        private readonly object _lock = new();
        private readonly Queue<byte> _clientData = new();
        private readonly MemoryStream _serverOutput = new();
        private readonly ILogger _logger;
        private int _pendingReaders;
        private bool _closed;

        public CoordinationStream(ILogger logger)
        {
            _logger = logger;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>当前客户端数据队列中的字节数（诊断用）。</summary>
        public int ClientDataLength
        {
            get
            {
                lock (_lock)
                    return _clientData.Count;
            }
        }

        /// <summary>当前阻塞在 Read 等待数据上的读操作数（诊断用：握手完成后应为 0，否则有悬挂预读）。</summary>
        public int PendingReadCount
        {
            get
            {
                lock (_lock)
                    return _pendingReaders;
            }
        }

        public override void Flush()
        {
        }

        /// <summary>
        /// 喂入客户端发来的数据（密文）。
        /// </summary>
        public void WriteClientData(ReadOnlySpan<byte> data)
        {
            lock (_lock)
            {
                foreach (byte b in data)
                    _clientData.Enqueue(b);

                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>
        /// 从 SslStream 读取解密后的内层明文。调用者需保证 SslStream 已完成握手。
        /// </summary>
        /// <remarks>
        /// MS-PEAP 内层 EAP 报文是「压缩」格式（§3.1.5.6）：移除了 Code/Identifier/Length
        /// 三个字段，直接以 Type 字节开头。因此这里不能按「完整 EAP 头（4 字节 + Length）」
        /// 去解析——那样会把 Type 误读成头、算出垃圾长度。
        ///
        /// 正确的读取方式：内层一条 EAP 报文恰好对应一条 TLS 记录，解密后明文一次性进入
        /// SslStream 内部缓冲。因此先读 1 字节 Type，再读一个足够大的缓冲拿剩余明文即可
        /// （SslStream 的 Read 在有内部缓冲明文时立即返回、不阻塞）。
        /// </remarks>
        public byte[] ReadPlaintextFromSslStream(SslStream sslStream)
        {
            // 先读 1 字节 Type。
            int first = sslStream.ReadByte();
            if (first < 0)
                return [];

            var rest = new byte[4096];
            int restRead = sslStream.Read(rest, 0, rest.Length);

            var buffer = new byte[1 + restRead];
            buffer[0] = (byte)first;
            Array.Copy(rest, 0, buffer, 1, restRead);

            _logger.LogDebug(
                "[跟踪] 内层明文（压缩格式，Type 开头）HEX={PlainHex}",
                Convert.ToHexString(buffer));
            return buffer;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            // 流式读取语义：有多少返回多少（至少 1 字节），而非阻塞读满 count。
            // 否则 SslStream 的 TLS 握手会因「等待读满」而与被对端「等待 ServerHello」形成死锁。
            lock (_lock)
            {
                _pendingReaders++;
                try
                {
                    while (_clientData.Count == 0)
                    {
                        if (_closed)
                            return 0;
                        Monitor.Wait(_lock);
                    }

                    int toRead = Math.Min(count, _clientData.Count);
                    for (int i = 0; i < toRead; i++)
                    {
                        buffer[offset + i] = _clientData.Dequeue();
                    }
                    return toRead;
                }
                finally
                {
                    _pendingReaders--;
                }
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                _serverOutput.Write(buffer, offset, count);
                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>
        /// 取出服务器待发送的密文。
        /// </summary>
        public byte[] DrainServerOutput()
        {
            lock (_lock)
            {
                if (_serverOutput.Length == 0)
                    return [];

                byte[] result = _serverOutput.ToArray();
                _serverOutput.SetLength(0);
                return result;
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
                    // 唤醒所有挂起的读，让它们以 0（流结束）返回。
                    Monitor.PulseAll(_lock);
                }
            }
            base.Dispose(disposing);
        }
    }
}
