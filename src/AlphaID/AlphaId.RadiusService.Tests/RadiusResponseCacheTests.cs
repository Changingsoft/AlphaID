using System.Net;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 针对 <see cref="RadiusResponseCache"/> 重传去重（指纹构造、命中、过期）的单元测试。
/// </summary>
public sealed class RadiusResponseCacheTests
{
    private static readonly IPAddress Ip = IPAddress.Parse("10.0.0.5");
    private const int Port = 1812;
    private const byte Identifier = 7;
    private static readonly byte[] Authenticator = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();

    [Fact]
    public void BuildFingerprint_SameInputs_ProduceSameKey()
    {
        string a = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);
        string b = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);

        Assert.Equal(a, b);
    }

    [Fact]
    public void BuildFingerprint_DifferentFields_ProduceDifferentKeys()
    {
        string baseline = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);

        // 不同来源 IP。
        Assert.NotEqual(baseline, RadiusResponseCache.BuildFingerprint(IPAddress.Parse("10.0.0.6"), Port, Identifier, Authenticator));
        // 不同源端口。
        Assert.NotEqual(baseline, RadiusResponseCache.BuildFingerprint(Ip, 1813, Identifier, Authenticator));
        // 不同 Identifier。
        Assert.NotEqual(baseline, RadiusResponseCache.BuildFingerprint(Ip, Port, (byte)8, Authenticator));
        // 不同 Request Authenticator。
        byte[] otherAuth = Authenticator.ToArray();
        otherAuth[0] ^= 0xFF;
        Assert.NotEqual(baseline, RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, otherAuth));
    }

    [Fact]
    public void Store_ThenTryGet_ReturnsResponse()
    {
        var cache = new RadiusResponseCache(ttlSeconds: 10);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);
        byte[] response = [1, 2, 3, 4];

        cache.Store(fingerprint, response);

        Assert.Equal(response, cache.TryGet(fingerprint));
    }

    [Fact]
    public void TryGet_UnknownFingerprint_ReturnsNull()
    {
        var cache = new RadiusResponseCache(ttlSeconds: 10);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);

        Assert.Null(cache.TryGet(fingerprint));
    }

    [Fact]
    public void TryGet_ExpiredEntry_ReturnsNull()
    {
        // 极短 TTL（1ms），配合等待验证过期语义。
        var cache = new RadiusResponseCache(ttlSeconds: 1);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);
        cache.Store(fingerprint, [9, 9]);

        // 等待超过 TTL（1 秒）。
        Thread.Sleep(1100);

        Assert.Null(cache.TryGet(fingerprint));
    }

    [Fact]
    public void Store_Overwrite_SameFingerprint_Replaces()
    {
        var cache = new RadiusResponseCache(ttlSeconds: 10);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);

        cache.Store(fingerprint, [1, 1]);
        cache.Store(fingerprint, [2, 2, 2]);

        Assert.Equal([2, 2, 2], cache.TryGet(fingerprint));
    }

    [Fact]
    public void StoreSequence_TryGetSequence_ReturnsSequence()
    {
        var cache = new RadiusResponseCache(ttlSeconds: 10);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);
        IReadOnlyList<byte[]> fragments = [[1, 2], [3, 4, 5], [6]];

        cache.Store(fingerprint, fragments);

        IReadOnlyList<byte[]>? result = cache.TryGetSequence(fingerprint);
        Assert.NotNull(result);
        Assert.Equal(3, result!.Count);
        Assert.Equal([1, 2], result[0]);
        Assert.Equal([3, 4, 5], result[1]);
        Assert.Equal([6], result[2]);
    }

    [Fact]
    public void StoreSequence_SingleElement_TryGet_ReturnsSingleResponse()
    {
        var cache = new RadiusResponseCache(ttlSeconds: 10);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);

        cache.Store(fingerprint, new List<byte[]> { new byte[] { 7, 8 } });

        // 单元素序列视为单响应，TryGet 应返回该响应。
        Assert.Equal(new byte[] { 7, 8 }, cache.TryGet(fingerprint));
    }

    [Fact]
    public void StoreSequence_MultiElement_TryGet_ReturnsNull()
    {
        var cache = new RadiusResponseCache(ttlSeconds: 10);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);

        cache.Store(fingerprint, new List<byte[]> { new byte[] { 1 }, new byte[] { 2 } });

        // 多元素序列非单响应，TryGet 应返回 null，须用 TryGetSequence。
        Assert.Null(cache.TryGet(fingerprint));
    }

    [Fact]
    public void StoreSequence_EmptySequence_Throws()
    {
        var cache = new RadiusResponseCache(ttlSeconds: 10);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);

        Assert.Throws<ArgumentException>(() => cache.Store(fingerprint, new List<byte[]>()));
    }

    [Fact]
    public void TryGetSequence_ExpiredEntry_ReturnsNull()
    {
        var cache = new RadiusResponseCache(ttlSeconds: 1);
        string fingerprint = RadiusResponseCache.BuildFingerprint(Ip, Port, Identifier, Authenticator);
        cache.Store(fingerprint, new List<byte[]> { new byte[] { 1 }, new byte[] { 2 } });

        Thread.Sleep(1100);

        Assert.Null(cache.TryGetSequence(fingerprint));
    }
}
