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
    public byte[]? TryGet(string fingerprint)
    {
        CleanupExpired();

        if (_entries.TryGetValue(fingerprint, out CacheEntry? entry))
        {
            if (DateTimeOffset.UtcNow - entry.CreatedAt > _ttl)
            {
                _entries.TryRemove(fingerprint, out _);
                return null;
            }
            return entry.Response;
        }

        return null;
    }

    /// <summary>
    /// 缓存一个请求的响应字节。
    /// </summary>
    public void Store(string fingerprint, byte[] response)
    {
        _entries[fingerprint] = new CacheEntry(response, DateTimeOffset.UtcNow);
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

    private sealed record CacheEntry(byte[] Response, DateTimeOffset CreatedAt);
}
