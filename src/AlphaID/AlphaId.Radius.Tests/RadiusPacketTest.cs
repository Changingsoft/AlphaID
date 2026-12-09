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

    [Fact]
    public void Password_Encrypt_AtMaxLength_Succeeds()
    {
        // 恰好 128 字节（RFC 2865 §5.2 上限）应被接受，并生成 128 字节密文。
        byte[] requestAuth = Enumerable.Repeat((byte)0x55, 16).ToArray();
        string password = new string('a', RadiusAuthenticator.MaxPasswordLength);

        byte[] encrypted = RadiusAuthenticator.EncryptPassword(password, "secret", requestAuth);

        Assert.Equal(RadiusAuthenticator.MaxPasswordLength, encrypted.Length);
    }

    [Fact]
    public void Password_Encrypt_OverMaxLength_Throws()
    {
        // 超过 128 字节应抛出异常，避免生成越界的 User-Password 属性。
        byte[] requestAuth = Enumerable.Repeat((byte)0x55, 16).ToArray();
        string password = new string('a', RadiusAuthenticator.MaxPasswordLength + 1);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => RadiusAuthenticator.EncryptPassword(password, "secret", requestAuth));
    }

    [Fact]
    public void MessageAuthenticator_Compute_Verify_RoundTrip()
    {
        byte[] requestAuth = Enumerable.Repeat((byte)0x12, 16).ToArray();
        const string secret = "shared-secret";

        // 构造含 EAP-Message 与 Message-Authenticator 的属性集（先放占位零值）。
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.EapMessage, new byte[] { 0x02, 0x00, 0x00, 0x05, 0x01, 0x00 }),
            new(RadiusAttributeType.MessageAuthenticator, new byte[RadiusAuthenticator.Length]),
        };

        byte[] messageAuth = RadiusAuthenticator.ComputeMessageAuthenticator(
            RadiusCode.AccessChallenge, 7, requestAuth, attributes, secret);

        // 用计算出的值替换占位。
        int index = attributes.FindIndex(a => a.Type == RadiusAttributeType.MessageAuthenticator);
        attributes[index] = new RadiusAttribute(RadiusAttributeType.MessageAuthenticator, messageAuth);

        // 校验应通过。
        Assert.True(RadiusAuthenticator.VerifyMessageAuthenticator(
            RadiusCode.AccessChallenge, 7, requestAuth, attributes, secret, messageAuth));

        // 篡改一个字节应失败。
        byte[] tampered = (byte[])messageAuth.Clone();
        tampered[0] ^= 0xFF;
        Assert.False(RadiusAuthenticator.VerifyMessageAuthenticator(
            RadiusCode.AccessChallenge, 7, requestAuth, attributes, secret, tampered));
    }

    [Fact]
    public void MessageAuthenticator_Deterministic()
    {
        byte[] requestAuth = Enumerable.Repeat((byte)0x12, 16).ToArray();
        const string secret = "shared-secret";
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.EapMessage, new byte[] { 0x01, 0x00, 0x00, 0x05, 0x01 }),
            new(RadiusAttributeType.MessageAuthenticator, new byte[RadiusAuthenticator.Length]),
        };

        byte[] a = RadiusAuthenticator.ComputeMessageAuthenticator(RadiusCode.AccessChallenge, 7, requestAuth, attributes, secret);
        byte[] b = RadiusAuthenticator.ComputeMessageAuthenticator(RadiusCode.AccessChallenge, 7, requestAuth, attributes, secret);

        Assert.Equal(16, a.Length);
        Assert.Equal(a, b);
    }

    [Fact]
    public void EncryptMppeKey_ProducesSaltWithHighBitSet()
    {
        byte[] requestAuth = Enumerable.Repeat((byte)0x55, 16).ToArray();
        byte[] key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

        byte[] encrypted = RadiusAuthenticator.EncryptMppeKey(key, "shared-secret", requestAuth);

        // 结构：Salt(2，最高位置 1) + 密文(1 + 32 = 33 补齐到 48)。
        Assert.Equal(2 + 48, encrypted.Length);
        Assert.True((encrypted[0] & 0x80) != 0, "Salt 最高位必须置 1（RFC 2548）");
    }

    [Fact]
    public void EncryptMppeKey_UsesRandomSaltPerCall()
    {
        byte[] requestAuth = Enumerable.Repeat((byte)0x55, 16).ToArray();
        byte[] key = Enumerable.Repeat((byte)0xAB, 32).ToArray();

        byte[] a = RadiusAuthenticator.EncryptMppeKey(key, "shared-secret", requestAuth);
        byte[] b = RadiusAuthenticator.EncryptMppeKey(key, "shared-secret", requestAuth);

        // 随机 salt 导致两次密文不同（即便密钥与认证器相同）。
        Assert.NotEqual(Convert.ToHexString(a), Convert.ToHexString(b));
    }
}
