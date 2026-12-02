using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Security;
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
///   <item>服务器此时启动 <see cref="SslStream.AuthenticateAsServerAsync"/>，产出 ServerHello + 证书等。</item>
///   <item>多轮交换握手数据，直至握手完成。</item>
/// </list>
/// 之所以在收到 ClientHello 后才启动服务器握手，是因为 .NET <see cref="SslStream"/> 服务器端
/// 握手是「先读 ClientHello，再写 ServerHello」，必须由客户端先发起。
/// </para>
/// <para>
/// 握手完成后，内层 EAP 通过同步的 <see cref="SslStream.Read"/> / <see cref="SslStream.Write"/>
/// 在协调流上读写明文。
/// </para>
/// </remarks>
public sealed class SslStreamPeapTlsHandler : IPeapTlsHandler, IDisposable
{
    private readonly ICertificateProvider _certificateProvider;
    private readonly CoordinationStream _coordination = new();
    private X509Certificate2? _certificate;
    private SslStream? _sslStream;
    private Task? _handshakeTask;
    private bool _handshakeStarted;

    // volatile：握手完成标志由 ProcessHandshake 所在线程写入，由 IsHandshakeComplete 在
    // 状态机驱动的其他线程上读取。跨线程读写必须保证内存可见性，否则读取侧可能看不到
    // 已写入的 true（.NET 内存模型下非 volatile 字段的跨线程可见性无保证）。
    private volatile bool _handshakeComplete;
    private bool _disposed;

    public SslStreamPeapTlsHandler(ICertificateProvider certificateProvider)
    {
        _certificateProvider = certificateProvider;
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
            _handshakeTask.GetAwaiter().GetResult();
            _handshakeComplete = true;
        }

        return output;
    }

    public void WriteInner(byte[] plaintext)
    {
        ObjectDisposedException.ThrowIf(_sslStream == null, this);
        _sslStream.Write(plaintext);
        _sslStream.Flush();
    }

    public byte[] ReadInner(ReadOnlySpan<byte> ciphertext)
    {
        ObjectDisposedException.ThrowIf(_sslStream == null, this);

        // 喂入客户端发来的密文。
        _coordination.WriteClientData(ciphertext);

        // 从 SslStream 读取解密后的内层明文。
        return _coordination.ReadPlaintextFromSslStream(_sslStream);
    }

    public byte[] DrainServerOutput() => _coordination.DrainServerOutput();

    public void SetInnerAuthenticationResult(bool success)
    {
        // 内层结果由上层状态机维护；此处预留以便未来发送内层 EAP-Success/Failure。
    }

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
    /// 信号统一使用 <see cref="Monitor.Wait"/> / <see cref="Monitor.PulseAll"/>，保证读写两侧同步。
    /// </remarks>
    private sealed class CoordinationStream : Stream
    {
        private readonly object _lock = new();
        private readonly Queue<byte> _clientData = new();
        private readonly MemoryStream _serverOutput = new();
        private bool _closed;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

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
        /// 内层 EAP 报文有明确的长度前缀（EAP Length 字段），据此读取完整报文：
        /// 先读 4 字节 EAP 头（Code + Identifier + Length），再读剩余长度。
        /// </remarks>
        public byte[] ReadPlaintextFromSslStream(SslStream sslStream)
        {
            var header = new byte[4];
            int headerRead = ReadFully(sslStream, header, 0, 4);
            if (headerRead < 4)
                return [];

            int length = (header[2] << 8) | header[3];
            if (length < 4 || length > 65535)
                throw new EapFormatException($"内层 EAP 长度字段非法：{length}。");

            var buffer = new byte[length];
            header.CopyTo(buffer, 0);
            int restRead = ReadFully(sslStream, buffer, 4, length - 4);
            if (restRead < length - 4)
                return [];

            return buffer;
        }

        private static int ReadFully(SslStream sslStream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = sslStream.Read(buffer, offset + total, count - total);
                if (n <= 0)
                    break;
                total += n;
            }
            return total;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            // 流式读取语义：有多少返回多少（至少 1 字节），而非阻塞读满 count。
            // 否则 SslStream 的 TLS 握手会因「等待读满」而与被对端「等待 ServerHello」形成死锁。
            lock (_lock)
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
                    Monitor.PulseAll(_lock);
                }
            }
            base.Dispose(disposing);
        }
    }
}
