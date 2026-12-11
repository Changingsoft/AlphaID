using AlphaId.Radius.Authentication;
using Xunit;

namespace AlphaId.Radius.Tests;

public class AuthenticatorTest
{
    private sealed class StubPasswordAuthenticator : IPasswordAuthenticator
    {
        public bool VerifyResult { get; set; } = true;
        public string? NtHashHex { get; set; }

        public Task<PasswordVerificationResult> VerifyAsync(string userName, string password, CancellationToken cancellationToken = default)
            => Task.FromResult(VerifyResult ? PasswordVerificationResult.Succeeded : PasswordVerificationResult.Failed("bad"));

        public Task<string?> GetNtHashAsync(string userName, CancellationToken cancellationToken = default)
            => Task.FromResult(NtHashHex);
    }

    private sealed class StubMacAuthenticator : IMacAuthenticator
    {
        public bool Allowed { get; set; } = true;
        public Task<bool> IsAllowedAsync(string macAddress, CancellationToken cancellationToken = default)
            => Task.FromResult(Allowed);
    }

    [Fact]
    public async Task PapAuthenticator_Success()
    {
        var stub = new StubPasswordAuthenticator { VerifyResult = true };
        var auth = new PapAuthenticator(stub);

        Assert.True(auth.CanHandle(new RadiusAuthenticationContext { UserName = "alice", Password = "secret" }));

        var result = await auth.AuthenticateAsync(new RadiusAuthenticationContext { UserName = "alice", Password = "secret" }, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task PapAuthenticator_Fail()
    {
        var stub = new StubPasswordAuthenticator { VerifyResult = false };
        var auth = new PapAuthenticator(stub);

        var result = await auth.AuthenticateAsync(new RadiusAuthenticationContext { UserName = "alice", Password = "wrong" }, TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public void PapAuthenticator_CannotHandleWithoutPassword()
    {
        var auth = new PapAuthenticator(new StubPasswordAuthenticator());
        Assert.False(auth.CanHandle(new RadiusAuthenticationContext { UserName = "alice" }));
    }

    [Fact]
    public async Task MsChapV2Authenticator_Success_WhenNtHashPresent()
    {
        const string userName = "alice";
        const string password = "clientPass";
        var stub = new StubPasswordAuthenticator
        {
            NtHashHex = IdSubjects.NtHash.Compute(password),
        };
        var auth = new MsChapV2Authenticator(stub);

        byte[] authenticatorChallenge = "0123456789abcdef0123456789abcdef".ToHexBytes();
        byte[] peerChallenge = "fedcba9876543210fedcba9876543210".ToHexBytes();
        byte[] ntResponse = AlphaId.Radius.Authentication.MsChapV2.ChallengeResponse(authenticatorChallenge, peerChallenge, userName, password);

        // 构造 50 字节 Ms-Chap2-Response。
        var response = new byte[50];
        response[0] = 1; // Ident
        response[1] = 0; // Flags
        peerChallenge.CopyTo(response, 2);
        ntResponse.CopyTo(response, 26);

        var context = new RadiusAuthenticationContext
        {
            UserName = userName,
            MsChapChallenge = authenticatorChallenge,
            MsChap2Response = response,
        };

        Assert.True(auth.CanHandle(context));
        var result = await auth.AuthenticateAsync(context, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded);
        Assert.NotNull(result.MsChapSuccess);
        // 单轮 MS-CHAPv2 认证成功须下发 MS-MPPE 会话密钥（RFC 2548），否则客户端无法完成 WPA 握手。
        Assert.NotNull(result.MppeSendKey);
        Assert.NotNull(result.MppeRecvKey);
        Assert.Equal(32, result.MppeSendKey!.Length);
        Assert.Equal(32, result.MppeRecvKey!.Length);
    }

    [Fact]
    public async Task MsChapV2Authenticator_Fail_WhenNoNtHash()
    {
        var stub = new StubPasswordAuthenticator { NtHashHex = null }; // 历史用户无 NT 哈希
        var auth = new MsChapV2Authenticator(stub);

        var response = new byte[50];
        response[0] = 1;
        var context = new RadiusAuthenticationContext
        {
            UserName = "alice",
            MsChapChallenge = "0123456789abcdef".ToHexBytes(),
            MsChap2Response = response,
        };

        var result = await auth.AuthenticateAsync(context, TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task MacAuthenticator_Success()
    {
        var stub = new StubMacAuthenticator { Allowed = true };
        var auth = new MacAuthenticator(stub);

        var context = new RadiusAuthenticationContext { CallingStationId = "AA:BB:CC:DD:EE:FF" };
        Assert.True(auth.CanHandle(context));

        var result = await auth.AuthenticateAsync(context, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task MacAuthenticator_Fail_WhenNotAllowed()
    {
        var stub = new StubMacAuthenticator { Allowed = false };
        var auth = new MacAuthenticator(stub);

        var context = new RadiusAuthenticationContext { UserName = "aabbccddeeff" };
        Assert.True(auth.CanHandle(context));

        var result = await auth.AuthenticateAsync(context, TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public void MacAuthenticator_CannotHandleNonMac()
    {
        var auth = new MacAuthenticator(new StubMacAuthenticator());
        Assert.False(auth.CanHandle(new RadiusAuthenticationContext { UserName = "not-a-mac" }));
    }

    [Fact]
    public void MacAuthenticator_NormalizeMac()
    {
        Assert.Equal("aabbccddeeff", MacAuthenticator.NormalizeMac("AA:BB:CC:DD:EE:FF"));
        Assert.Equal("aabbccddeeff", MacAuthenticator.NormalizeMac("AA-BB-CC-DD-EE-FF"));
        Assert.Equal("aabbccddeeff", MacAuthenticator.NormalizeMac("aabb.ccdd.eeff"));
    }

    [Fact]
    public async Task MacAuthenticator_HandlesPapStyleMab()
    {
        // 消费级 AP 把 MAB 实现成 PAP：User-Name 与 User-Password 都是同一个 MAC。
        var stub = new StubMacAuthenticator { Allowed = true };
        var auth = new MacAuthenticator(stub);

        var context = new RadiusAuthenticationContext
        {
            UserName = "d8150db1c31f",
            Password = "D8-15-0D-B1-C3-1F",
        };

        Assert.True(auth.CanHandle(context));
        var result = await auth.AuthenticateAsync(context, TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public void MacAuthenticator_RejectsMacUserWithDifferentPassword()
    {
        // 用户名像 MAC、但密码不是同一个 MAC，属于真实账号的 PAP，不能当成 MAB。
        var auth = new MacAuthenticator(new StubMacAuthenticator());
        var context = new RadiusAuthenticationContext
        {
            UserName = "aabbccddeeff",
            Password = "some-password",
        };

        Assert.False(auth.CanHandle(context));
    }

    [Fact]
    public void MacAuthenticator_RejectsMsChapV2()
    {
        var auth = new MacAuthenticator(new StubMacAuthenticator());
        var context = new RadiusAuthenticationContext
        {
            UserName = "aabbccddeeff",
            MsChap2Response = new byte[50],
        };

        Assert.False(auth.CanHandle(context));
    }
}
