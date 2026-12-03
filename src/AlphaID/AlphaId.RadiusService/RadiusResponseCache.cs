using System.Collections.Concurrent;

namespace AlphaId.RadiusService;

/// <summary>
/// RADIUS 认证响应缓存：用于请求重传去重（RFC 2865 §2.5）。
/// </summary>
/// <remarks>
/// <para>
/// RADIUS 基于 UDP，NAS 在未收到响应时会重传请求。RFC 2865 §2.5 规定：对同一服务器重传的请求
/// 必须保持相同的 Request Authenticator、ID 与源端口。因此
/// <c>(来源 IP:源端口, Identifier, Request Authenticator)</c> 唯一标识一个逻辑请求及其重传。
/// </para>
/// <para>
/// 服务端对重传请求应返回与首次相同的响应，而非重新处理——否则会出现「一次 Access-Accept、
/// 一次 Access-Reject」的不一致，并重复执行认证副作用（如重复累计登录失败次数触发锁定）。
/// 本缓存以请求指纹为键缓存编码后的响应字节，命中即直接重发。
/// </para>
/// </remarks>
public sealed class RadiusResponseCache
{
    /// <summary>默认响应缓存 TTL（秒）。覆盖 NAS 典型的秒级重传窗口。</summary>
    public const int DefaultTtlSeconds = 10;

    private readonly ConcurrentDictionary<string, CacheEntry> _entries = new();
    private readonly TimeSpan _ttl;

    // 上次全表清理的时间戳（Environment.TickCount64），用于惰性节流清理，避免每次读写都全表扫描。
    private long _lastCleanupTick;

    /// <summary>
    /// 创建响应缓存。
    /// </summary>
    /// <param name="ttlSeconds">缓存项存活时长（秒）。</param>
    public RadiusResponseCache(int ttlSeconds = DefaultTtlSeconds)
    {
        _ttl = TimeSpan.FromSeconds(ttlSeconds);
    }

    /// <summary>当前缓存项数量（含尚未被节流清理扫到的已过期项）。可用于监控。</summary>
    public int Count => _entries.Count;

    /// <summary>
    /// 构造请求指纹。指纹由来源 IP、源端口、Identifier 与 Request Authenticator 组成，
    /// 唯一标识一个逻辑请求及其重传。
    /// </summary>
    public static string BuildFingerprint(System.Net.IPAddress remoteIp, int remotePort, byte identifier, ReadOnlySpan<byte> requestAuthenticator)
    {
        byte[] ipBytes = remoteIp.GetAddressBytes();
        // IP(4/16 字节) + 端口(2) + Identifier(1) + Authenticator(16)，统一转 hex 作为字典键。
        var buffer = new byte[ipBytes.Length + 2 + 1 + requestAuthenticator.Length];
        ipBytes.CopyTo(buffer, 0);
        buffer[ipBytes.Length] = (byte)(remotePort >> 8);
        buffer[ipBytes.Length + 1] = (byte)(remotePort & 0xFF);
        buffer[ipBytes.Length + 2] = identifier;
        requestAuthenticator.CopyTo(buffer.AsSpan(ipBytes.Length + 3));

        return Convert.ToHexString(buffer);
    }

    /// <summary>
    /// 尝试获取已缓存的响应字节；未命中或已过期返回 null。
    /// </summary>
    /// <remarks>
    /// 仅当缓存条目为单响应（通过 <see cref="Store(string, byte[])"/> 写入）时返回该响应；
    /// 若条目为分片序列（通过 <see cref="Store(string, IReadOnlyList{byte[]})"/> 写入），返回 null，
    /// 应改调 <see cref="TryGetSequence"/> 取完整序列。
    /// </remarks>
    public byte[]? TryGet(string fingerprint)
    {
        return TryGetSequence(fingerprint) is { Count: 1 } single ? single[0] : null;
    }

    /// <summary>
    /// 尝试获取已缓存的响应序列；未命中或已过期返回 null。
    /// </summary>
    /// <remarks>
    /// 返回序列即为首次处理该请求时下发的完整响应序列（单响应为单元素序列，分片响应为多元素序列）。
    /// 调用方应原样重发整个序列，保证重传响应与首次完全一致。
    /// </remarks>
    public IReadOnlyList<byte[]>? TryGetSequence(string fingerprint)
    {
        CleanupExpired();

        if (_entries.TryGetValue(fingerprint, out CacheEntry? entry))
        {
            if (DateTimeOffset.UtcNow - entry.CreatedAt > _ttl)
            {
                _entries.TryRemove(fingerprint, out _);
                return null;
            }
            return entry.Responses;
        }

        return null;
    }

    /// <summary>
    /// 缓存一个请求的响应字节。
    /// </summary>
    /// <remarks>等价于缓存一个单元素响应序列，见 <see cref="Store(string, IReadOnlyList{byte[]})"/>。</remarks>
    public void Store(string fingerprint, byte[] response)
    {
        Store(fingerprint, [response]);
    }

    /// <summary>
    /// 缓存一个请求的响应序列（一个或多个响应字节，按发送顺序）。
    /// </summary>
    /// <remarks>
    /// EAP 挑战轮的一个逻辑响应可能因 PEAP TLS 数据过大被拆成多个 Access-Challenge 分片，
    /// 需把完整分片序列作为整体缓存；重传命中后按原顺序重发全部片段，保证与首次响应一致。
    /// </remarks>
    public void Store(string fingerprint, IReadOnlyList<byte[]> responses)
    {
        if (responses.Count == 0)
            throw new ArgumentException("响应序列不能为空。", nameof(responses));

        _entries[fingerprint] = new CacheEntry(responses, DateTimeOffset.UtcNow);
    }

    private void CleanupExpired()
    {
        long nowTick = Environment.TickCount64;
        long intervalTicks = (long)_ttl.TotalMilliseconds / 2;

        // 首次清理（_lastCleanupTick == 0）或距上次已超间隔才执行，避免每次读写都全表扫描。
        if (_lastCleanupTick != 0 && nowTick - _lastCleanupTick < intervalTicks)
            return;

        _lastCleanupTick = nowTick;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var kv in _entries)
        {
            if (now - kv.Value.CreatedAt > _ttl)
                _entries.TryRemove(kv.Key, out _);
        }
    }

    private sealed record CacheEntry(IReadOnlyList<byte[]> Responses, DateTimeOffset CreatedAt);
}
