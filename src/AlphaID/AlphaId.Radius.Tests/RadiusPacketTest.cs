using AlphaId.Radius;
using Xunit;

namespace AlphaId.Radius.Tests;

public class RadiusPacketTest
{
    [Fact]
    public void Encode_Parse_RoundTrip()
    {
        var packet = new RadiusPacket(
            RadiusCode.AccessRequest,
            identifier: 42,
            authenticator: Enumerable.Repeat((byte)0xAB, 16).ToArray(),
            attributes:
            [
                new RadiusAttribute(RadiusAttributeType.UserName, "alice"),
                new RadiusAttribute(RadiusAttributeType.UserPassword, new byte[] { 1, 2, 3, 4 }),
            ]);

        byte[] encoded = packet.Encode();
        RadiusPacket parsed = RadiusPacketParser.Parse(encoded);

        Assert.Equal(RadiusCode.AccessRequest, parsed.Code);
        Assert.Equal(42, parsed.Identifier);
        Assert.Equal(16, parsed.Authenticator.Length);
        Assert.Equal(2, parsed.Attributes.Count);
        Assert.Equal("alice", parsed.GetString(RadiusAttributeType.UserName));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, parsed.GetAttribute(RadiusAttributeType.UserPassword)!.Value);
    }

    [Fact]
    public void Parse_TooShort_Throws()
    {
        var data = new byte[10];
        Assert.Throws<RadiusFormatException>(() => RadiusPacketParser.Parse(data));
    }

    [Fact]
    public void Parse_InvalidLength_Throws()
    {
        var data = new byte[30];
        data[0] = (byte)RadiusCode.AccessRequest;
        data[2] = 0xFF; // 长度高位
        data[3] = 0xFF; // 长度低位 → 65535，非法
        Assert.Throws<RadiusFormatException>(() => RadiusPacketParser.Parse(data));
    }

    [Fact]
    public void Parse_AttributeLengthBeyondBoundary_Throws()
    {
        var data = new byte[22];
        data[0] = (byte)RadiusCode.AccessRequest;
        data[2] = 0;
        data[3] = 22; // 报文长度 22（头 20 + 属性 2）
        data[20] = 1;  // 属性类型
        data[21] = 10; // 属性长度 10，超出 22 边界（属性应从 20 到 30，但报文只有 22 字节）
        Assert.Throws<RadiusFormatException>(() => RadiusPacketParser.Parse(data));
    }

    [Fact]
    public void Authenticator_ComputeResponse_ShouldBeDeterministic()
    {
        byte[] requestAuth = Enumerable.Repeat((byte)0x12, 16).ToArray();
        var attributes = new List<RadiusAttribute> { new(RadiusAttributeType.ReplyMessage, "ok") };

        byte[] a = RadiusAuthenticator.ComputeResponse(RadiusCode.AccessAccept, 7, requestAuth, attributes, "secret");
        byte[] b = RadiusAuthenticator.ComputeResponse(RadiusCode.AccessAccept, 7, requestAuth, attributes, "secret");

        Assert.Equal(16, a.Length);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Password_Encrypt_Decrypt_RoundTrip()
    {
        byte[] requestAuth = Enumerable.Repeat((byte)0x55, 16).ToArray();
        const string password = "P@ssw0rd!";
        const string secret = "shared-secret";

        byte[] encrypted = RadiusAuthenticator.EncryptPassword(password, secret, requestAuth);
        string decrypted = RadiusAuthenticator.DecryptPassword(encrypted, secret, requestAuth);

        Assert.Equal(password, decrypted);
    }
}
