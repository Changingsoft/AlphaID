using AlphaId.Radius.Authentication;
using IdSubjects;
using System.Text;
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
        // RFC 2759 §9.2 官方测试向量（逐字段硬编码期望值，锚定正确性）。
        byte[] authenticatorChallenge = "5B5D7C7D7B3F2F3E3C2C602132262628".ToHexBytes();
        byte[] peerChallenge = "21402324255E262A28295F2B3A337C7E".ToHexBytes();
        const string userName = "User";
        const string password = "clientPass";

        // 中间值锚点。
        Assert.Equal("44EBBA8D5312B8D611474411F56989AE",
            Convert.ToHexString(MsChapV2.NtPasswordHash(password)));

        byte[] response = MsChapV2.ChallengeResponse(authenticatorChallenge, peerChallenge, userName, password);

        Assert.Equal(24, response.Length);
        // RFC 2759 §9.2 官方 NT-Response。
        Assert.Equal("82309ECD8D708B5EA08FAA3981CD83544233114A3D85D6DF", Convert.ToHexString(response));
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
    public void AuthenticatorResponse_MatchesRfc2759Vector()
    {
        // RFC 2759 §9.2 官方测试向量。
        byte[] authenticatorChallenge = "5B5D7C7D7B3F2F3E3C2C602132262628".ToHexBytes();
        byte[] peerChallenge = "21402324255E262A28295F2B3A337C7E".ToHexBytes();
        const string userName = "User";
        byte[] ntHash = MsChapV2.NtPasswordHash("clientPass");
        byte[] ntResponse = MsChapV2.ChallengeResponse(authenticatorChallenge, peerChallenge, userName, ntHash);

        byte[] authResponse = MsChapV2.AuthenticatorResponse(
            ntHash, ntResponse, peerChallenge, authenticatorChallenge, userName);

        // 42 字节："S=" + 40 位大写十六进制 ASCII。
        string actual = Encoding.ASCII.GetString(authResponse);
        Assert.Equal(42, authResponse.Length);
        Assert.Equal("S=407A5589115FD0D6209F510FE9C04566932CDA56", actual);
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
        // 后续 40 字节必须是可打印的十六进制 ASCII（A-F 大写）。
        string hexPart = Encoding.ASCII.GetString(authResponse, 2, 40);
        Assert.Matches("^[0-9A-F]{40}$", hexPart);
    }

    [Fact]
    public void GetMasterKey_MatchesRfc3079Vector()
    {
        // RFC 3079 §3.5 官方测试向量（基于 RFC 2759 §9.2 的 User/clientPass 输入）。
        byte[] ntHash = MsChapV2.NtPasswordHash("clientPass");
        byte[] ntResponse = "82309ECD8D708B5EA08FAA3981CD83544233114A3D85D6DF".ToHexBytes();

        byte[] masterKey = MsChapV2.GetMasterKey(ntHash, ntResponse);

        Assert.Equal(16, masterKey.Length);
        // RFC 3079 官方 MasterKey 期望值。
        Assert.Equal("FDECE3717A8C838CB388E527AE3CDD31", Convert.ToHexString(masterKey));
    }

    [Fact]
    public void HashNtPasswordHash_MatchesRfc3079Vector()
    {
        // RFC 3079 §3.5：PasswordHashHash = MD4(PasswordHash)。
        byte[] ntHash = MsChapV2.NtPasswordHash("clientPass");
        byte[] passwordHashHash = MsChapV2.HashNtPasswordHash(ntHash);

        Assert.Equal("41C00C584BD2D91C4017A2A12FA59F3F", Convert.ToHexString(passwordHashHash));
    }

    [Fact]
    public void DeriveMppeKeys_ProducesDeterministic32ByteKeys()
    {
        byte[] ntHash = MsChapV2.NtPasswordHash("clientPass");
        byte[] ntResponse = "82309ECD8D708B5EA08FAA3981CD83544233114A3D85D6DF".ToHexBytes();

        (byte[] sendKey, byte[] recvKey) = MsChapV2.DeriveMppeKeys(ntHash, ntResponse);

        Assert.Equal(32, sendKey.Length);
        Assert.Equal(32, recvKey.Length);
        // 发送/接收密钥必须不同（分走 Magic2/Magic3 两个支路）。
        Assert.NotEqual(Convert.ToHexString(sendKey), Convert.ToHexString(recvKey));

        // 确定性：相同输入两次派生结果一致。
        (byte[] sendKey2, byte[] recvKey2) = MsChapV2.DeriveMppeKeys(ntHash, ntResponse);
        Assert.Equal(sendKey, sendKey2);
        Assert.Equal(recvKey, recvKey2);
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
