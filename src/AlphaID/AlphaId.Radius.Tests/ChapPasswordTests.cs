using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace AlphaId.Radius.Tests;

/// <summary>
/// 针对 <see cref="ChapPassword"/> 编解码与密码学原语的单元测试（RFC 2865 §5.3 / §5.7）。
/// </summary>
public sealed class ChapPasswordTests
{
    [Fact]
    public void Build_ThenParse_RoundTrips()
    {
        byte ident = 0x2A;
        byte[] response = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();

        byte[] value = ChapPassword.Build(ident, response);
        (byte parsedIdent, byte[] parsedResponse) = ChapPassword.Parse(value);

        Assert.Equal(ident, parsedIdent);
        Assert.Equal(response, parsedResponse);
    }

    [Fact]
    public void Parse_InvalidLength_Throws()
    {
        // 长度不是 17 字节应抛异常。
        Assert.Throws<ArgumentException>(() => ChapPassword.Parse([1, 2, 3]));
    }

    [Fact]
    public void Build_InvalidResponseLength_Throws()
    {
        // Response 不是 16 字节应抛异常。
        Assert.Throws<ArgumentException>(() => ChapPassword.Build(0x01, [1, 2, 3]));
    }

    [Fact]
    public void ComputeResponse_MatchesKnownMd5()
    {
        // 用独立的 MD5 计算验证：MD5(Ident + Password + Challenge)。
        byte ident = 0x01;
        const string password = "password123";
        byte[] challenge = Enumerable.Repeat((byte)0xAA, 16).ToArray();

        byte[] expected = MD5.HashData(
            [ident, .. Encoding.UTF8.GetBytes(password), .. challenge]);

        byte[] actual = ChapPassword.ComputeResponse(ident, password, challenge);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void VerifyResponse_CorrectPassword_ReturnsTrue()
    {
        byte ident = 0x05;
        const string password = "secret";
        byte[] challenge = Enumerable.Repeat((byte)0x11, 16).ToArray();
        byte[] response = ChapPassword.ComputeResponse(ident, password, challenge);

        Assert.True(ChapPassword.VerifyResponse(response, ident, password, challenge));
    }

    [Fact]
    public void VerifyResponse_WrongPassword_ReturnsFalse()
    {
        byte ident = 0x05;
        byte[] challenge = Enumerable.Repeat((byte)0x11, 16).ToArray();
        byte[] response = ChapPassword.ComputeResponse(ident, "secret", challenge);

        Assert.False(ChapPassword.VerifyResponse(response, ident, "wrong", challenge));
    }

    [Fact]
    public void GetChallenge_WithChapChallengeAttribute_ReturnsAttributeValue()
    {
        byte[] challengeValue = Enumerable.Repeat((byte)0x42, 16).ToArray();
        var request = new RadiusPacket(
            RadiusCode.AccessRequest, 1, RadiusAuthenticator.CreateRequest(),
            [new RadiusAttribute(RadiusAttributeType.ChapChallenge, challengeValue)]);

        Assert.Equal(challengeValue, ChapPassword.GetChallenge(request));
    }

    [Fact]
    public void GetChallenge_WithoutChapChallenge_FallsBackToAuthenticator()
    {
        byte[] authenticator = Enumerable.Repeat((byte)0x99, 16).ToArray();
        var request = new RadiusPacket(
            RadiusCode.AccessRequest, 1, authenticator, []);

        // 无 CHAP-Challenge 属性时，回退到 Request Authenticator。
        Assert.Equal(authenticator, ChapPassword.GetChallenge(request));
    }
}
