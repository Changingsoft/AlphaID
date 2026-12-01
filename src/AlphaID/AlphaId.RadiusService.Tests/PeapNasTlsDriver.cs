using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Eap;
using System.Net.Security;
using System.Security.Authentication;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 模拟 NAS（Network Access Server）的 PEAP TLS 驱动。
/// </summary>
/// <remarks>
/// <para>
/// 该驱动扮演「NAS + 无线客户端」一侧：它通过真实 <see cref="SslStream"/> 客户端驱动 PEAP 全流程，
/// 直接对接服务端的 <see cref="EapSessionManager"/>（public），绕过真实 UDP 传输，聚焦 PEAP/TLS 协议逻辑。
/// 这是阶段 D「NAS 联调」的基石——在可控的进程内环境中复现一个真实 supplicant 的 TLS 行为。
/// </para>
/// <para>职责边界（相对服务端职责的镜像）：</para>
/// <list type="bullet">
///   <item>组装 Access-Request（含 EAP-Message / Message-Authenticator / State 回带）。</item>
///   <item>解析 Access-Challenge / Accept / Reject 响应（含 253 字节 EAP-Message 分片重组）。</item>
///   <item>客户端侧真实 TLS 握手（SslStream 客户端），与服务端 <see cref="SslStreamPeapTlsHandler"/> 对握。</item>
///   <item>在隧道建立后读写内层 EAP 明文。</item>
/// </list>
/// <para>
/// 本阶段聚焦 TLS 隧道建立与内层明文可达性；内层 EAP-MSCHAPv2 响应由上层（模拟 NAS）按需填充，
/// 驱动预留 <see cref="InnerMsChap2ResponseBuilder"/> 扩展点。
/// </para>
/// </remarks>
public sealed class PeapNasTlsDriver : IDisposable
{
    private const string SharedSecret = "testing123";
    private readonly IRadiusTransport _transport;

    // 客户端 TLS 状态。
    private SslStream? _clientSsl;
    private DuplexPipe? _c2s; // 客户端密文 → 服务器
    private DuplexPipe? _s2c; // 服务器密文 → 客户端
    private Task? _clientHandshakeTask;

    // 认证器：首个请求用随机请求认证器，后续复用。
    private byte[] _requestAuthenticator = RadiusAuthenticator.CreateRequest();

    // 会话 State 令牌（随 Access-Challenge 下发，下一轮原样带回）。
    private byte[]? _state;

    /// <summary>
    /// 当前用户名（EAP-Identity 阶段提交给服务端）。
    /// </summary>
    public string? UserName { get; set; }

    /// <summary>
    /// TLS 隧道是否已建立（客户端侧握手完成）。
    /// </summary>
    public bool IsTlsEstablished => _clientSsl?.IsAuthenticated == true;

    /// <summary>
    /// 内层 EAP 身份响应构造器（用于填充隧道内 EAP-Identity 的用户名）。
    /// </summary>
    public Func<string>? InnerIdentityProvider { get; set; }

    /// <summary>
    /// 内层 EAP-MSCHAPv2 响应构造器。输入为隧道内 MS-CHAPv2 挑战（EAP-MSCHAPv2 挑战报文），
    /// 输出为隧道内 EAP-MSCHAPv2 响应报文。为空时使用内置构造器（依赖 <see cref="NtHash"/>）。
    /// </summary>
    public Func<byte[], byte[]>? InnerMsChap2ResponseBuilder { get; set; }

    /// <summary>
    /// 客户端用于内层 MS-CHAPv2 响应计算的 NT 密码哈希（16 字节）。
    /// 服务端通过 <see cref="IPasswordAuthenticator.GetNtHashAsync"/> 获取同名用户的 NT-Hash 并校验，
    /// 故本值必须与服务端持有的 NT-Hash 一致，否则校验失败。
    /// </summary>
    public byte[]? NtHash { get; set; }

    /// <summary>
    /// 创建一个模拟 NAS 驱动，通过给定的传输与 RADIUS 服务端交互。
    /// </summary>
    /// <param name="transport">
    /// 传输实现。进程内验证用 <see cref="InProcessRadiusTransport"/>（直调 EapSessionManager），
    /// 真实 UDP 联调用 <see cref="UdpRadiusTransport"/>。
    /// </param>
    public PeapNasTlsDriver(IRadiusTransport transport)
    {
        _transport = transport;
    }

    /// <summary>
    /// 发起 PEAP 认证：完成 Identity → PEAP 版本 → TLS 握手，直至隧道建立。
    /// </summary>
    /// <remarks>
    /// 服务端由 <see cref="EapSessionManager.ProcessAsync"/> 逐轮驱动；驱动侧每轮构造 Access-Request，
    /// 解析 Access-Challenge，提取 EAP-Message（含分片重组），用真实 SslStream 客户端与服务端 TLS handler 对握。
    /// </remarks>
    public async Task DriveTlsEstablishmentAsync(CancellationToken cancellationToken = default)
    {
        // 第一轮：直接提交 EAP-Response/Identity（真实 supplicant 主动发起，标识符回显 0）。
        // 服务器据此进入 Identity 分支，下发 PEAP 版本协商请求。
        var identityResponse = EapMessage.Build(
            EapMessage.CodeResponse,
            0,
            [EapMessage.TypeIdentity, .. System.Text.Encoding.UTF8.GetBytes(UserName ?? "anonymous")]);

        byte[] eapRequest = await RoundTripAsync(identityResponse, cancellationToken);
        AssertPeapType(eapRequest);

        // PEAP 版本响应（版本 0）。
        var versionResponse = EapMessage.Build(EapMessage.CodeResponse, eapRequest[1], [EapMessage.TypePeap, 0x00]);

        // 第二轮：提交版本 → 服务端下发 TLS Start（空负载）。
        eapRequest = await RoundTripAsync(versionResponse, cancellationToken);
        AssertPeapType(eapRequest);

        // 现在启动客户端 SslStream 握手，与服务端 TLS handler 多轮对握。
        await DriveTlsHandshakeAsync(eapRequest, cancellationToken);
    }

    /// <summary>
    /// 驱动 TLS 多轮握手：客户端 SslStream 与服务端 SslStreamPeapTlsHandler 交换握手数据，直至双方完成。
    /// 握手完成后，服务端会经隧道主动下发内层 EAP-Identity 请求（密文），本方法将其喂给客户端 SslStream
    /// 并读回内层明文，存入 <see cref="PendingInnerRequest"/> 供 <see cref="SendInnerResponseAsync"/> 使用。
    /// </summary>
    private async Task DriveTlsHandshakeAsync(byte[] tlsStartRequest, CancellationToken cancellationToken)
    {
        // 服务端已发出 TLS Start（空负载），客户端据此启动 SslStream 客户端。
        _c2s = new DuplexPipe();
        _s2c = new DuplexPipe();
        var bridge = new BridgeStream(read: _s2c, write: _c2s);
        _clientSsl = new SslStream(bridge, leaveInnerStreamOpen: false);

        _clientHandshakeTask = _clientSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        }, cancellationToken);

        // 客户端首轮产出 ClientHello，封装为 EAP-Response/PEAP 提交给服务端。
        byte[] clientHello = await DrainClientOutputAsync(cancellationToken);
        byte[] eapResponse = WrapPeapResponse(tlsStartRequest[1], clientHello);

        byte[] nextEapRequest = await RoundTripAsync(eapResponse, cancellationToken);
        AssertPeapType(nextEapRequest);

        // 多轮：把服务端下发的密文喂给客户端 SslStream，取出客户端新密文回送服务端。
        var deadline = DateTime.UtcNow.AddSeconds(30);
        int rounds = 0;
        while (DateTime.UtcNow < deadline && rounds < 500)
        {
            rounds++;

            // 服务端 → 客户端：把 EAP-Request/PEAP 中的 TLS 数据喂给客户端 SslStream。
            byte[] serverTlsData = ExtractPeapPayload(nextEapRequest);
            if (serverTlsData.Length > 0)
                _s2c!.Write(serverTlsData, 0, serverTlsData.Length);

            // 客户端 → 服务器：取出客户端新产出的握手数据。
            byte[] clientTlsData = await DrainClientOutputAsync(cancellationToken);

            if (clientTlsData.Length == 0)
            {
                // 客户端暂无输出；若双方均已握手完成则退出。
                if (IsTlsEstablished && _clientHandshakeTask!.IsCompleted)
                    break;

                await Task.Delay(5, cancellationToken);
                continue;
            }

            eapResponse = WrapPeapResponse(nextEapRequest[1], clientTlsData);
            nextEapRequest = await RoundTripAsync(eapResponse, cancellationToken);
            AssertPeapType(nextEapRequest);

            if (IsTlsEstablished && _clientHandshakeTask!.IsCompleted)
                break;
        }

        // 等待客户端握手任务确收（失败则抛出）。
        if (_clientHandshakeTask is { IsCompleted: true })
            await _clientHandshakeTask;

        if (!IsTlsEstablished)
            throw new InvalidOperationException($"TLS 隧道未能在 {rounds} 轮内建立。");

        // 握手完成那轮，服务端已经隧道下发内层 EAP-Identity 请求密文（在 nextEapRequest 中）。
        // 将最后一轮密文喂给客户端 SslStream，读回内层请求明文。
        byte[] trailingTlsData = ExtractPeapPayload(nextEapRequest);
        if (trailingTlsData.Length > 0)
        {
            _s2c!.Write(trailingTlsData, 0, trailingTlsData.Length);
            PendingInnerRequest = ReadPlaintextAsync(_clientSsl!);
        }
    }

    /// <summary>
    /// 握手完成后服务端下发、已解密的内层 EAP 请求明文（如内层 EAP-Identity / EAP-MSCHAPv2 挑战）。
    /// </summary>
    public byte[]? PendingInnerRequest { get; private set; }

    /// <summary>
    /// 提交一条内层 EAP 响应（明文），经隧道加密后回送服务端，并读回服务端下一条内层请求明文。
    /// </summary>
    /// <returns>服务端下一条内层请求明文；若服务端已结束（进入验证/最终阶段）返回 null，最终结果见 <see cref="LastFinalResult"/>。</returns>
    public async Task<byte[]?> SendInnerResponseAsync(byte[] innerResponsePlaintext, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_clientSsl == null || !_clientSsl.IsAuthenticated, this);

        // 客户端 → 服务器：把内层明文经 SslStream 加密写入管道。
        await _clientSsl.WriteAsync(innerResponsePlaintext, cancellationToken);
        await _clientSsl.FlushAsync(cancellationToken);

        // 取出加密后的密文，封装为 EAP-Response/PEAP 提交服务端。
        byte[] ciphertext = await DrainClientOutputAsync(cancellationToken);
        if (ciphertext.Length == 0)
            throw new InvalidOperationException("客户端未产出内层响应密文。");

        byte[] eapResponse = WrapPeapResponse(_lastEapRequestId, ciphertext);

        TransportResult result = await _transport.SendAsync(BuildAccessRequest(eapResponse), cancellationToken);
        _state = result.State;

        if (!result.IsChallenge)
        {
            // 服务端进入最终阶段（验证中 / Success / Failure）。
            LastFinalResult = result.Succeeded == true
                ? RadiusAuthenticationResult.Success()
                : RadiusAuthenticationResult.Fail("PEAP/MS-CHAPv2 认证失败");
            PendingInnerRequest = null;
            return null;
        }

        LastFinalResult = null;
        byte[] nextEapRequest = result.EapMessage!;
        // 记录服务端本轮外层 EAP-Request 标识符（内层交互同样遵循 RFC 3748 回显规则）。
        _lastEapRequestId = nextEapRequest[1];
        AssertPeapType(nextEapRequest);

        // 服务端下发的密文喂给客户端 SslStream，读回内层明文。
        byte[] serverTlsData = ExtractPeapPayload(nextEapRequest);
        if (serverTlsData.Length > 0)
            _s2c!.Write(serverTlsData, 0, serverTlsData.Length);

        PendingInnerRequest = ReadPlaintextAsync(_clientSsl!);
        return PendingInnerRequest;
    }

    /// <summary>
    /// 最近一次内层交互后服务端的最终认证结果（Access-Accept / Access-Reject 对应）。
    /// 仅当内层认证进入最终阶段（服务端完成内层 MS-CHAPv2 校验）时非空。
    /// </summary>
    public RadiusAuthenticationResult? LastFinalResult { get; private set; }

    /// <summary>
    /// 构造隧道内 EAP-MSCHAPv2 响应报文（RFC 2759 附录 A）。
    /// </summary>
    /// <param name="innerChallenge">隧道内 EAP-MSCHAPv2 挑战报文（服务端 BuildInnerChallenge 生成）。</param>
    /// <returns>隧道内 EAP-MSCHAPv2 响应报文。</returns>
    /// <remarks>
    /// <para>挑战报文布局：</para>
    /// <code>
    ///   Code(1) + Identifier(1) + Length(2) + Type(26) + OpCode(1=Challenge) + MSCHAPv2-ID(1) + MS-Length(2) + Value-Size(16) + Challenge(16)
    /// </code>
    /// <para>响应报文布局（与服务端 MsChapV2Support.ExtractResponse 严格对齐）：</para>
    /// <code>
    ///   Code(2) + Identifier(1) + Length(2) + Type(26) + OpCode(2=Response) + MSCHAPv2-ID(1) + MS-Length(2) + Value-Size(49) + Value(49)
    ///   Value = Flags(1) + Peer-Challenge(16) + Reserved(8) + NT-Response(24)
    /// </code>
    /// </remarks>
    public byte[] BuildInnerMsChap2Response(byte[] innerChallenge)
    {
        if (NtHash == null)
            throw new InvalidOperationException("未设置 NtHash，无法构造内层 MS-CHAPv2 响应。");

        if (innerChallenge.Length < 26 || innerChallenge[4] != EapMessage.TypeMsChapV2 || innerChallenge[5] != 0x01)
            throw new InvalidOperationException("内层挑战报文不是合法的 EAP-MSCHAPv2 Challenge。");

        // 解析挑战：Identifier 回显、MSCHAPv2-ID 复用、16 字节 Challenge。
        byte identifier = innerChallenge[1];
        byte msChapId = innerChallenge[6];
        byte[] challenge = innerChallenge.AsSpan(10, 16).ToArray();

        // 生成 16 字节 Peer-Challenge。
        var peerChallenge = new byte[16];
        System.Security.Cryptography.RandomNumberGenerator.Fill(peerChallenge);

        // 计算 24 字节 NT-Response。
        string userName = UserName ?? "anonymous";
        byte[] ntResponse = MsChapV2.ChallengeResponse(challenge, peerChallenge, userName, NtHash);

        // 组装 Value(49) = Flags(1) + PeerChallenge(16) + Reserved(8) + NTResponse(24)。
        var value = new byte[49];
        value[0] = 0x00; // Flags
        peerChallenge.CopyTo(value, 1);
        // Reserved[17..24] 保持 0。
        ntResponse.CopyTo(value, 25);

        // 组装 MS-CHAPv2 负载：Type(26) + OpCode(2) + MSCHAPv2-ID + MS-Length(2) + Value-Size(49) + Value(49)。
        var payload = new byte[6 + 49];
        payload[0] = EapMessage.TypeMsChapV2;
        payload[1] = 0x02; // OpCode = Response
        payload[2] = msChapId;
        payload[3] = 0x00;          // MS-Length 高字节
        payload[4] = 0x36;          // MS-Length 低字节 = 54
        payload[5] = 49;            // Value-Size
        value.CopyTo(payload, 6);

        return EapMessage.Build(EapMessage.CodeResponse, identifier, payload);
    }

    /// <summary>
    /// 完成一轮 Access-Request / Access-Challenge 往返，返回服务端下发的 EAP-Request 报文（已重组分片）。
    /// </summary>
    private async Task<byte[]> RoundTripAsync(byte[] eapMessage, CancellationToken cancellationToken)
    {
        RadiusPacket request = BuildAccessRequest(eapMessage);

        TransportResult result = await _transport.SendAsync(request, cancellationToken);

        if (!result.IsChallenge || result.EapMessage == null)
            throw new InvalidOperationException($"期望 Access-Challenge，实际 Code={result.Code}（Succeeded={result.Succeeded}）。");

        _state = result.State;
        // 记录服务端本轮外层 EAP-Request 的标识符，供下一轮响应回显（RFC 3748）。
        _lastEapRequestId = result.EapMessage[1];
        return result.EapMessage;
    }

    /// <summary>服务端最近一次外层 EAP-Request 的标识符（客户端响应必须回显）。</summary>
    private byte _lastEapRequestId;

    /// <summary>
    /// 构造携带 EAP-Message（含分片）与 Message-Authenticator 的 Access-Request。
    /// </summary>
    private RadiusPacket BuildAccessRequest(byte[] eapMessage)
    {
        var attributes = new List<RadiusAttribute>();
        byte identifier = NextIdentifier();

        // EAP-Message：按 253 字节分片（RFC 3579）。
        AddEapMessageAttributes(attributes, eapMessage);

        // State：回带服务端上一轮下发的令牌。
        if (_state != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.State, _state));

        // 主叫站标识，供服务端会话记录。
        attributes.Add(new RadiusAttribute(RadiusAttributeType.CallingStationId, "00-11-22-33-44-55"));

        // Message-Authenticator：必须放在所有其他属性之后（RFC 3579），
        // 且计算时覆盖报文全部属性（含 State、CallingStationId），否则服务器校验失败。
        var messageAuth = new RadiusAttribute(RadiusAttributeType.MessageAuthenticator, new byte[RadiusAuthenticator.Length]);
        attributes.Add(messageAuth);
        byte[] messageAuthValue = RadiusAuthenticator.ComputeMessageAuthenticator(
            RadiusCode.AccessRequest, identifier, _requestAuthenticator, attributes, SharedSecret);
        int index = attributes.IndexOf(messageAuth);
        attributes[index] = new RadiusAttribute(RadiusAttributeType.MessageAuthenticator, messageAuthValue);

        return new RadiusPacket(RadiusCode.AccessRequest, identifier, _requestAuthenticator, attributes);
    }

    private byte _identifier;

    private byte NextIdentifier() => _identifier++;

    /// <summary>
    /// 封装 EAP-Response/PEAP（flags=0，无分片标志；服务端侧由 RADIUS 层做属性分片）。
    /// </summary>
    private static byte[] WrapPeapResponse(byte identifier, byte[] tlsData)
    {
        var result = new byte[6 + tlsData.Length];
        result[0] = EapMessage.CodeResponse;
        result[1] = identifier;
        int length = result.Length;
        result[2] = (byte)(length >> 8);
        result[3] = (byte)(length & 0xFF);
        result[4] = EapMessage.TypePeap;
        result[5] = 0x00; // flags
        tlsData.CopyTo(result, 6);
        return result;
    }

    /// <summary>
    /// 从 EAP-Request/PEAP 报文中提取 PEAP 负载（TLS 数据）。
    /// </summary>
    private static byte[] ExtractPeapPayload(byte[] eapRequest)
    {
        if (eapRequest.Length < 6 || eapRequest[4] != EapMessage.TypePeap)
            return [];

        return eapRequest.AsSpan(6).ToArray();
    }

    private static void AssertPeapType(byte[] eapRequest)
    {
        if (eapRequest.Length < 5 || eapRequest[0] != EapMessage.CodeRequest || eapRequest[4] != EapMessage.TypePeap)
            throw new InvalidOperationException("期望 EAP-Request/PEAP 报文。");
    }

    /// <summary>
    /// 从客户端管道取出客户端新产出的 TLS 密文（非阻塞，最多等待短暂时间）。
    /// </summary>
    private async Task<byte[]> DrainClientOutputAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16384];
        var deadline = DateTime.UtcNow.AddMilliseconds(100);
        while (DateTime.UtcNow < deadline)
        {
            int n = _c2s!.ReadAvailable(buffer);
            if (n > 0)
                return buffer.AsSpan(0, n).ToArray();
            await Task.Delay(1, cancellationToken);
        }
        return [];
    }

    private static byte[] ReadPlaintextAsync(SslStream sslStream)
    {
        var header = new byte[4];
        int headerRead = ReadFully(sslStream, header, 0, 4);
        if (headerRead < 4)
            return [];

        int length = (header[2] << 8) | header[3];
        var buffer = new byte[length];
        header.CopyTo(buffer, 0);
        int restRead = ReadFully(sslStream, buffer, 4, length - 4);
        return restRead < length - 4 ? [] : buffer;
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

    private static void AddEapMessageAttributes(List<RadiusAttribute> attributes, byte[] eapMessage)
    {
        const int maxAttributeValueLength = 253;
        int offset = 0;
        while (offset < eapMessage.Length)
        {
            int count = Math.Min(maxAttributeValueLength, eapMessage.Length - offset);
            attributes.Add(new RadiusAttribute(RadiusAttributeType.EapMessage, eapMessage.AsSpan(offset, count)));
            offset += count;
        }
    }

    public void Dispose()
    {
        _clientSsl?.Dispose();
        _c2s?.Dispose();
        _s2c?.Dispose();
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

        public override void Flush()
        {
        }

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
