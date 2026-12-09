using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Eap;
using System.Net;
using System.Text;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 针对 <see cref="EapSessionStore"/> State 令牌防伪造（HMAC 签名）与来源 IP 绑定的单元测试。
/// </summary>
public sealed class EapSessionStoreTests
{
    private static readonly IPAddress Loopback = IPAddress.Loopback;

    private static EapSession NewSession() => new()
    {
        UserName = "alice",
        CallingStationId = "AA-BB-CC-DD-EE-FF",
        SharedSecret = "testing123",
        SourceIpAddress = Loopback,
        StateMachine = new PeapStateMachine(new NullTlsHandler()),
    };

    private sealed class NullTlsHandler : IPeapTlsHandler
    {
        public byte[] StartHandshake() => [];

        public byte[] ProcessHandshake(ReadOnlySpan<byte> data) => [];

        public bool IsHandshakeComplete => true;

        public byte[] DrainServerOutput() => [];

        public void WriteInner(byte[] plaintext)
        {
        }

        public byte[] ReadInner(ReadOnlySpan<byte> ciphertext) => [];

        public void SetInnerAuthenticationResult(bool success)
        {
        }

        public byte[]? GetMsk() => null;
    }

    [Fact]
    public void Create_ReturnsSignedState_ThatCanRoundTrip()
    {
        var store = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("test-signing-key"));
        string state = store.Create(NewSession());

        // State 形如 "32位hex.64位hex签名"（签名十六进制可大写或小写）。
        Assert.Matches(@"^[0-9a-fA-F]{32}\.[0-9a-fA-F]{64}$", state);

        // 合法令牌 + 正确来源 IP 可正常取回会话。
        EapSession? retrieved = store.Get(state, Loopback);
        Assert.NotNull(retrieved);
        Assert.Equal("alice", retrieved!.UserName);
    }

    [Fact]
    public void Get_WithForgedState_ReturnsNull()
    {
        var store = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("test-signing-key"));

        // 攻击者伪造一个格式合法但签名错误的 State（会话 ID 随机、签名为全零）。
        string forged = "00000000000000000000000000000000" + "." + new string('0', 64);
        Assert.Null(store.Get(forged, Loopback));
    }

    [Fact]
    public void Get_WithTamperedState_ReturnsNull()
    {
        var store = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("test-signing-key"));
        string state = store.Create(NewSession());

        // 篡改会话 ID（但保留原签名）：签名应不匹配。
        string tamperedId = "ffffffffffffffffffffffffffffffff" + state[32..];
        Assert.Null(store.Get(tamperedId, Loopback));
    }

    [Fact]
    public void Get_WithDifferentSigningKey_ReturnsNull()
    {
        // 用一个密钥签发，用另一个密钥校验：签名不匹配。
        var storeA = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("key-A"));
        var storeB = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("key-B"));

        string state = storeA.Create(NewSession());
        Assert.Null(storeB.Get(state, Loopback));
    }

    [Fact]
    public void Get_WithMalformedState_ReturnsNull()
    {
        var store = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("test-signing-key"));

        // 各种畸形输入都不应抛异常，而是返回 null。
        Assert.Null(store.Get(null, Loopback));
        Assert.Null(store.Get("", Loopback));
        Assert.Null(store.Get("not-a-token", Loopback));
        Assert.Null(store.Get("short.abc", Loopback));
        Assert.Null(store.Get("00000000000000000000000000000000", Loopback)); // 缺少签名段
        Assert.Null(store.Get("xyz." + new string('0', 64), Loopback));       // 会话 ID 含非十六进制字符
    }

    [Fact]
    public void Remove_WithForgedState_DoesNotRemoveAnything()
    {
        var store = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("test-signing-key"));
        string state = store.Create(NewSession());

        // 伪造令牌移除不应删除真实会话。
        Assert.Null(store.Remove("00000000000000000000000000000000" + "." + new string('0', 64), Loopback));
        Assert.NotNull(store.Get(state, Loopback));

        // 合法令牌移除应成功。
        Assert.NotNull(store.Remove(state, Loopback));
        Assert.Null(store.Get(state, Loopback));
    }

    [Fact]
    public void Get_WithDifferentSourceIp_ReturnsNull()
    {
        var store = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("test-signing-key"));
        string state = store.Create(NewSession());

        // 正确来源 IP 可取回。
        Assert.NotNull(store.Get(state, Loopback));

        // 不同来源 IP（即使令牌合法）应返回 null，防止跨 IP 续接/劫持会话。
        Assert.Null(store.Get(state, IPAddress.Parse("10.0.0.1")));
    }

    [Fact]
    public void Remove_WithDifferentSourceIp_DoesNotRemove()
    {
        var store = new EapSessionStore(signingKey: Encoding.UTF8.GetBytes("test-signing-key"));
        string state = store.Create(NewSession());

        // 不同来源 IP 移除不应删除真实会话。
        Assert.Null(store.Remove(state, IPAddress.Parse("10.0.0.1")));
        Assert.NotNull(store.Get(state, Loopback));
    }

    [Fact]
    public void Get_ExpiredSession_ReturnsNull()
    {
        // 极短超时，便于测试过期语义。
        var store = new EapSessionStore(sessionTimeout: TimeSpan.FromMilliseconds(20), signingKey: Encoding.UTF8.GetBytes("test-signing-key"));
        string state = store.Create(NewSession());

        // 会话刚创建时有效。
        Assert.NotNull(store.Get(state, Loopback));

        // 等待超过超时周期后，命中即检查过期：应返回 null（即使节流清理尚未触发）。
        Thread.Sleep(60);
        Assert.Null(store.Get(state, Loopback));
    }

    [Fact]
    public void Create_AfterThrottleInterval_RemovesExpiredSessions()
    {
        // 极短超时 + 节流间隔 = 超时/2 = 0.5ms，确保每次 Create 都能触发清理扫描。
        var store = new EapSessionStore(sessionTimeout: TimeSpan.FromMilliseconds(2), signingKey: Encoding.UTF8.GetBytes("test-signing-key"));

        // 创建两个会话。
        string state1 = store.Create(NewSession());
        store.Create(NewSession());
        Assert.Equal(2, store.Count);

        // 等待两个会话都过期（> 2ms），再 Create 一次触发节流清理。
        Thread.Sleep(20);
        store.Create(NewSession());

        // 两个过期会话应已被清理，只剩新创建的那个。
        Assert.Equal(1, store.Count);
        Assert.Null(store.Get(state1, Loopback));
    }
}
