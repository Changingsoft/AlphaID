using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 基于 BouncyCastle 的 PEAP TLS 客户端，作为模拟 NAS 一侧的 TLS 隧道端点。
/// </summary>
/// <remarks>
/// <para>
/// 与服务端 <c>BouncyCastlePeapTlsHandler</c> 镜像：两者均使用 BouncyCastle 的 TlsProtocol，
/// 通过一对 <see cref="PeapTlsPipe"/> 双向桥接，握手由后台线程驱动、主线程逐轮喂入/取出数据。
/// 之所以不用 <see cref="System.Net.Security.SslStream"/>，是因为 SslStream（Schannel）与服务端
/// BouncyCastle 握手时存在时序竞争（证书处理耗时导致 ServerHello 分片写出的时序不固定），
/// 无法稳定收敛；改用同一 TLS 实现后握手是确定性的。
/// </para>
/// </remarks>
internal sealed class BouncyCastlePeapTlsClient : IDisposable
{
    private readonly PeapTlsPipe _serverToClient; // 服务端密文 → 客户端（客户端从读）
    private readonly PeapTlsPipe _clientToServer; // 客户端密文 → 服务端（客户端向写）
    private readonly TlsClientProtocol _protocol;
    private readonly Task _connectTask;
    private bool _disposed;

    public BouncyCastlePeapTlsClient()
    {
        _serverToClient = new PeapTlsPipe();
        _clientToServer = new PeapTlsPipe();

        var crypto = new BcTlsCrypto(new SecureRandom());
        var client = new BcPeapClient(crypto);
        _protocol = new TlsClientProtocol(_serverToClient, _clientToServer);
        _connectTask = Task.Run(() => _protocol.Connect(client));
    }

    /// <summary>客户端侧 TLS 握手是否已完成。</summary>
    public bool IsHandshakeComplete => _connectTask is { IsCompletedSuccessfully: true };

    /// <summary>取出客户端当前产出的握手密文（首轮为 ClientHello）。</summary>
    public byte[] DrainClientOutput()
        => _clientToServer.DrainWithWait(_connectTask, TimeSpan.FromSeconds(5));

    /// <summary>喂入服务端下发的握手密文，返回客户端新一轮产出的握手密文。</summary>
    public byte[] ProcessHandshake(ReadOnlySpan<byte> serverData)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _serverToClient.Write(serverData);
        byte[] output = _clientToServer.DrainWithWait(_connectTask, TimeSpan.FromSeconds(5));

        if (_connectTask.IsCompleted)
        {
            // 捕获可能的握手异常。
            _connectTask.GetAwaiter().GetResult();
        }

        return output;
    }

    /// <summary>向隧道内写入内层 EAP 明文（加密后进入客户端→服务端队列）。</summary>
    public void WriteInner(byte[] plaintext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _protocol.WriteApplicationData(plaintext, 0, plaintext.Length);
    }

    /// <summary>喂入服务端发来的内层密文，读回解密后的内层 EAP 明文。</summary>
    public byte[] ReadInner(ReadOnlySpan<byte> ciphertext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _serverToClient.Write(ciphertext);
        return ReadApplicationDataBlocking();
    }

    /// <summary>取出客户端当前待发送的全部密文（非阻塞）。</summary>
    public byte[] DrainClientSend() => _clientToServer.Drain();

    private byte[] ReadApplicationDataBlocking()
    {
        // 一次 Read 读一个 TLS 应用数据 record 的全部明文。
        // 内层 EAP 报文（MS-PEAP 压缩格式）可能只有 1 字节（如内层 EAP-Identity 请求），
        // 若沿用「ReadByte + Read(4096)」模式，Read(4096) 会尝试读下一个 record 而阻塞
        // （服务端只发了一个 record）。TlsStream 一次 Read 即返回一个 record 的完整明文。
        var buffer = new byte[4096];
        int n = _protocol.Stream.Read(buffer, 0, buffer.Length);
        return n <= 0 ? [] : buffer.AsSpan(0, n).ToArray();
    }

    /// <summary>BouncyCastle 的 PEAP TLS 客户端：接受任意服务器证书（测试环境）。</summary>
    private sealed class BcPeapClient : DefaultTlsClient
    {
        public BcPeapClient(TlsCrypto crypto) : base(crypto)
        {
        }

        public override TlsAuthentication GetAuthentication()
            => new AcceptAllTlsAuthentication();
    }

    /// <summary>接受任意服务器证书的认证器（测试环境不校验证书链）。</summary>
    private sealed class AcceptAllTlsAuthentication : TlsAuthentication
    {
        public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
            // 测试环境：不做证书校验。
        }

        public TlsCredentials GetClientCredentials(CertificateRequest certificateRequest)
        {
            // 测试环境：无需客户端证书。
            return null!;
        }
    }

    /// <summary>
    /// 阻塞式桥接流（与服务端 BouncyCastlePeapTlsHandler 的 PeapTlsPipe 同构）：
    /// 读空时 Monitor.Wait 阻塞等待，而非返回 EOF。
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

        public override void Write(ReadOnlySpan<byte> data)
        {
            lock (_lock)
            {
                foreach (byte b in data)
                    _queue.Enqueue(b);
                Monitor.PulseAll(_lock);
            }
        }

        public byte[] Drain()
        {
            lock (_lock)
            {
                byte[] result = _queue.ToArray();
                _queue.Clear();
                return result;
            }
        }

        /// <summary>取出队列字节；若为空则等待至有数据或握手完成（带超时），聚合连续写入。</summary>
        public byte[] DrainWithWait(Task handshakeTask, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow.Add(timeout);
            var collected = new List<byte>();
            DateTime lastDataAt = DateTime.UtcNow;

            while (DateTime.UtcNow < deadline)
            {
                byte[] output = Drain();
                if (output.Length > 0)
                {
                    collected.AddRange(output);
                    lastDataAt = DateTime.UtcNow;
                    continue;
                }

                if (handshakeTask.IsCompleted)
                    break;

                if (collected.Count > 0 && DateTime.UtcNow - lastDataAt >= QuietPeriod)
                    break;

                Thread.Sleep(5);
            }

            return collected.ToArray();
        }

        private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(50);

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

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _serverToClient.Dispose();
        _clientToServer.Dispose();
    }
}
