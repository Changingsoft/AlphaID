using AlphaId.Radius;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading;

namespace AlphaId.RadiusService.Eap;

/// <summary>
/// EAP/PEAP 认证会话存储。维护跨多轮 UDP 请求的认证会话状态。
/// </summary>
/// <remarks>
/// <para>
/// EAP 认证是多轮交互：服务器在每轮 Access-Challenge 中下发一个 opaque 的 State 令牌，
/// 客户端在下一轮 Access-Request 中原样带回。本存储以 State 令牌为键管理会话，
/// 并支持过期清理，防止内存泄漏。
/// </para>
/// <para>
/// State 令牌采用 <c>会话ID.HMAC-SHA256签名</c> 结构，签名密钥由构造参数提供。这样即使攻击者
/// 能构造格式合法的 State 字符串，也无法通过签名校验伪造会话，从而杜绝会话串扰/劫持。
/// </para>
/// </remarks>
public sealed class EapSessionStore
{
    private readonly ConcurrentDictionary<string, EapSession> _sessions = new();
    private readonly TimeSpan _sessionTimeout;
    private readonly byte[] _signingKey;

    // 上次全表清理的时间戳（Environment.TickCount64）。用于惰性节流清理，避免每次 Create 都全表扫描。
    // 用 0 表示「尚未清理过」，首次 Create 即触发一次清理。
    private long _lastCleanupTick;

    /// <summary>
    /// 创建会话存储。
    /// </summary>
    /// <param name="sessionTimeout">会话过期时长，默认 5 分钟。</param>
    /// <param name="signingKey">
    /// State 令牌的 HMAC-SHA256 签名密钥（用于防伪造）。为 null 时使用一次性随机密钥——
    /// 适用于测试或单进程短期运行；生产环境应通过配置 <c>RadiusServer:StateSigningKey</c> 提供稳定密钥，
    /// 以保证多实例部署或进程重启后已下发 State 仍可校验。
    /// </param>
    public EapSessionStore(TimeSpan? sessionTimeout = null, byte[]? signingKey = null)
    {
        _sessionTimeout = sessionTimeout ?? TimeSpan.FromMinutes(5);
        _signingKey = signingKey ?? GenerateRandomKey();
    }

    /// <summary>当前存活的会话数（含尚未被节流清理扫到的已过期会话）。可用于监控。</summary>
    public int Count => _sessions.Count;

    /// <summary>
    /// 创建一个新会话，返回其 State 令牌（含 HMAC 签名）。
    /// </summary>
    public string Create(EapSession session)
    {
        CleanupExpired();
        string sessionId = Guid.NewGuid().ToString("N");
        string state = Sign(sessionId);
        session.State = state;
        session.LastActivity = DateTimeOffset.UtcNow;
        _sessions[state] = session;
        return state;
    }

    /// <summary>
    /// 按 State 令牌查找会话；不存在、签名无效、来源 IP 不符或已过期返回 null。
    /// </summary>
    /// <param name="state">State 令牌。</param>
    /// <param name="remoteIp">当前请求的来源 IP，须与创建会话时的来源一致，防止令牌泄露后被跨 IP 续接。</param>
    public EapSession? Get(string? state, System.Net.IPAddress remoteIp)
    {
        if (state == null || !TryVerify(state))
            return null;

        if (_sessions.TryGetValue(state, out EapSession? session))
        {
            if (!session.SourceIpAddress.Equals(remoteIp))
                return null;

            // 命中即检查过期：已过期但尚未被节流清理扫到的会话应视为不存在，
            // 防止过期会话被继续用于续接（RFC 2865 State 有明确的时效边界）。
            if (DateTimeOffset.UtcNow - session.LastActivity > _sessionTimeout)
            {
                _sessions.TryRemove(state, out _);
                return null;
            }

            session.LastActivity = DateTimeOffset.UtcNow;
            return session;
        }

        return null;
    }

    /// <summary>
    /// 移除并返回指定会话；签名无效或来源 IP 不符时返回 null 且不移除任何内容。
    /// </summary>
    /// <param name="state">State 令牌。</param>
    /// <param name="remoteIp">当前请求的来源 IP，须与创建会话时的来源一致。</param>
    public EapSession? Remove(string? state, System.Net.IPAddress remoteIp)
    {
        if (state == null || !TryVerify(state))
            return null;

        if (_sessions.TryGetValue(state, out EapSession? session) && session.SourceIpAddress.Equals(remoteIp))
        {
            _sessions.TryRemove(state, out _);
            return session;
        }

        return null;
    }

    /// <summary>
    /// 生成 <c>会话ID.签名</c> 形式的 State 令牌。
    /// </summary>
    private string Sign(string sessionId)
    {
        byte[] signature = HMACSHA256.HashData(_signingKey, System.Text.Encoding.UTF8.GetBytes(sessionId));
        return $"{sessionId}.{Convert.ToHexString(signature)}";
    }

    /// <summary>
    /// 校验 State 令牌签名是否有效（防伪造）。
    /// </summary>
    private bool TryVerify(string state)
    {
        int dot = state.LastIndexOf('.');
        if (dot <= 0 || dot == state.Length - 1)
            return false;

        string sessionId = state[..dot];
        string signatureHex = state[(dot + 1)..];

        // 会话 ID 必须是 32 位十六进制（Guid.ToString("N")），签名必须是 64 位十六进制（SHA-256 的 32 字节）。
        if (sessionId.Length != 32 || signatureHex.Length != 64)
            return false;

        if (!IsHex(sessionId) || !IsHex(signatureHex))
            return false;

        byte[] expected = HMACSHA256.HashData(_signingKey, System.Text.Encoding.UTF8.GetBytes(sessionId));
        byte[] actual = Convert.FromHexString(signatureHex);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static bool IsHex(string s)
    {
        foreach (char c in s)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        }
        return true;
    }

    private static byte[] GenerateRandomKey()
    {
        var key = new byte[32];
        RandomNumberGenerator.Fill(key);
        return key;
    }

    private void CleanupExpired()
    {
        // 惰性节流：仅在距上次清理超过半个超时周期时才全表扫描，避免每次 Create 都 O(n)。
        // 会话建立（Create）是高频路径，逐次全表扫描会导致 O(n²) 退化；节流后为 O(n·m)。
        long nowTick = Environment.TickCount64;
        long intervalTicks = (long)_sessionTimeout.TotalMilliseconds / 2;

        // 首次清理（_lastCleanupTick == 0）或距上次已超间隔才执行。
        if (_lastCleanupTick != 0 && nowTick - _lastCleanupTick < intervalTicks)
            return;

        _lastCleanupTick = nowTick;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var kv in _sessions)
        {
            if (now - kv.Value.LastActivity > _sessionTimeout)
                _sessions.TryRemove(kv.Key, out _);
        }
    }
}

/// <summary>
/// 表示一个进行中的 EAP/PEAP 认证会话。
/// </summary>
public sealed class EapSession
{
    /// <summary>State 令牌。</summary>
    public string State { get; set; } = string.Empty;

    /// <summary>用户名（EAP-Identity 或内层认证中获知）。</summary>
    public string? UserName { get; set; }

    /// <summary>主叫站标识（客户端 MAC）。</summary>
    public string? CallingStationId { get; set; }

    /// <summary>会话创建时请求的来源 IP 地址。用于防止 State 令牌泄露后被跨 IP 续接/劫持会话。</summary>
    public System.Net.IPAddress SourceIpAddress { get; set; } = System.Net.IPAddress.None;

    /// <summary>NAS 客户端共享密钥（响应报文认证器计算需要）。</summary>
    public string SharedSecret { get; set; } = string.Empty;

    /// <summary>PEAP 会话状态机。</summary>
    public AlphaId.Radius.Eap.PeapStateMachine StateMachine { get; set; } = null!;

    /// <summary>内层 MS-CHAPv2 派生出的 MS-MPPE 发送密钥（32 字节）。内层校验通过后填充，最终轮下发。</summary>
    public byte[]? MppeSendKey { get; set; }

    /// <summary>内层 MS-CHAPv2 派生出的 MS-MPPE 接收密钥（32 字节）。内层校验通过后填充，最终轮下发。</summary>
    public byte[]? MppeRecvKey { get; set; }

    /// <summary>
    /// 客户端 PEAP 协议层分片的重组器（RFC 2716 flags 位 L/M）。
    /// 客户端在 TLS 握手阶段回传的大块数据（ClientKeyExchange 等）会按 RFC 2716 拆成
    /// 多个 PEAP 分片，须跨多轮 Access-Request 累积重组后再喂给状态机。
    /// </summary>
    public AlphaId.Radius.Eap.PeapFragmentation.Reassembler ClientReassembler { get; } = new();

    /// <summary>最近活动时间。</summary>
    public DateTimeOffset LastActivity { get; set; }

    /// <summary>
    /// 会话级串行化锁。EAP 多轮认证的每轮处理会驱动同一个有状态的 <see cref="StateMachine"/>
    /// 及其内部的 SslStream（TLS 解密状态机）。RADIUS 客户端在超时后会重传同一报文，若无串行化，
    /// 两个重传会并发进入 <see cref="EapSessionManager.ProcessAsync"/> 对同一 SslStream 并发 Read，
    /// 触发 Schannel「another read operation is pending」并破坏解密状态（0x80090330）。
    /// 用 <see cref="SemaphoreSlim"/>（而非 lock）是因为处理路径含 await。
    /// </summary>
    internal SemaphoreSlim ProcessingLock { get; } = new(1, 1);
}
