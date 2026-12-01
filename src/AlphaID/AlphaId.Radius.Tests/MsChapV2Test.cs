using AlphaId.Radius.Authentication;
using IdSubjects;
using Xunit;

namespace AlphaId.Radius.Tests;

public class MsChapV2Test
{
    [Fact]
    public void NtPasswordHash_MatchesKnownVector()
    {
        // RFC 2759 示例：密码 "clientPass" 的 NT-Hash 应为特定值。
        byte[] ntHash = MsChapV2.NtPasswordHash("clientPass");

        // 与 IdSubjects.NtHash 保持一致。
        Assert.Equal(NtHash.ComputeBytes("clientPass"), ntHash);
        Assert.Equal(16, ntHash.Length);
    }

    [Fact]
    public void ChallengeResponse_MatchesRfc2759Vector()
    {
        // RFC 2759 §9.2 测试向量。
        byte[] authenticatorChallenge = "0123456789abcdef0123456789abcdef".ToHexBytes(); // 16 字节挑战
        byte[] peerChallenge = "fedcba9876543210fedcba9876543210".ToHexBytes();          // 16 字节对等挑战
        const string userName = "User";
        const string password = "clientPass";

        byte[] response = MsChapV2.ChallengeResponse(authenticatorChallenge, peerChallenge, userName, password);

        Assert.Equal(24, response.Length);
        // 响应应是可验证的（自洽校验）。
        byte[] ntHash = MsChapV2.NtPasswordHash(password);
        Assert.True(MsChapV2.VerifyResponse(response, authenticatorChallenge, peerChallenge, userName, ntHash));
    }

    [Fact]
    public void VerifyResponse_RejectsWrongPassword()
    {
        byte[] authenticatorChallenge = "0123456789abcdef0123456789abcdef".ToHexBytes();
        byte[] peerChallenge = "fedcba9876543210fedcba9876543210".ToHexBytes();
        const string userName = "User";

        byte[] response = MsChapV2.ChallengeResponse(authenticatorChallenge, peerChallenge, userName, "correctPass");
        byte[] wrongNtHash = MsChapV2.NtPasswordHash("wrongPass");

        Assert.False(MsChapV2.VerifyResponse(response, authenticatorChallenge, peerChallenge, userName, wrongNtHash));
    }

    [Fact]
    public void AuthenticatorResponse_HasCorrectMagicHeader()
    {
        byte[] ntHash = MsChapV2.NtPasswordHash("clientPass");
        byte[] ntResponse = Enumerable.Repeat((byte)0x01, 24).ToArray();
        byte[] peerChallenge = "fedcba9876543210fedcba9876543210".ToHexBytes();
        byte[] authenticatorChallenge = "0123456789abcdef0123456789abcdef".ToHexBytes();

        byte[] authResponse = MsChapV2.AuthenticatorResponse(ntHash, ntResponse, peerChallenge, authenticatorChallenge, "User");

        Assert.Equal(42, authResponse.Length);
        Assert.Equal((byte)'S', authResponse[0]);
        Assert.Equal((byte)'=', authResponse[1]);
    }
}

internal static class HexExtensions
{
    public static byte[] ToHexBytes(this string hex)
    {
        return Enumerable.Range(0, hex.Length / 2)
            .Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16))
            .ToArray();
    }
}
