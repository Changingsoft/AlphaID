using AlphaId.Radius;
using Xunit;

namespace AlphaId.Radius.Tests;

public class VendorSpecificAttributeTest
{
    [Fact]
    public void EncodeValue_ProducesCorrectWireFormat()
    {
        // 构造 MS-CHAP-Challenge（Vendor-Id=311, Vendor-Type=11, 16 字节挑战）。
        byte[] challenge = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var vsa = VendorSpecificAttribute.Create(VendorSpecificAttribute.MicrosoftVendorId, MsChapVendorTypes.MsChapChallenge, challenge);

        byte[] encoded = vsa.EncodeValue();

        // Vendor-Id = 311 = 0x00000137（大端序 4 字节）。
        Assert.Equal(0x00, encoded[0]);
        Assert.Equal(0x00, encoded[1]);
        Assert.Equal(0x01, encoded[2]);
        Assert.Equal(0x37, encoded[3]);
        // Vendor-Type = 11。
        Assert.Equal(11, encoded[4]);
        // Vendor-Length = 2 + 16 = 18。
        Assert.Equal(18, encoded[5]);
        // 挑战值。
        Assert.Equal(challenge, encoded.Skip(6).ToArray());
    }

    [Fact]
    public void Parse_RoundTrip()
    {
        byte[] value = Enumerable.Range(0, 20).Select(i => (byte)(i * 3)).ToArray();
        var vsa = VendorSpecificAttribute.Create(311, 25, value);

        byte[] encoded = vsa.EncodeValue();
        var parsed = VendorSpecificAttribute.Parse(encoded);

        Assert.Equal(311u, parsed.VendorId);
        Assert.Single(parsed.SubAttributes);
        Assert.Equal((byte)25, parsed.SubAttributes[0].Key);
        Assert.Equal(value, parsed.SubAttributes[0].Value);
        Assert.Equal(value, parsed.Get(25));
    }

    [Fact]
    public void Parse_MultipleSubAttributes_WithSameVendorId()
    {
        var vsa = new VendorSpecificAttribute(311);
        vsa.Add(11, new byte[] { 1, 2, 3 });
        vsa.Add(25, new byte[] { 4, 5, 6, 7 });

        byte[] encoded = vsa.EncodeValue();
        var parsed = VendorSpecificAttribute.Parse(encoded);

        Assert.Equal(2, parsed.SubAttributes.Count);
        Assert.Equal(new byte[] { 1, 2, 3 }, parsed.Get(11));
        Assert.Equal(new byte[] { 4, 5, 6, 7 }, parsed.Get(25));
    }

    [Fact]
    public void ToRadiusAttribute_WrapsAsType26()
    {
        var vsa = VendorSpecificAttribute.Create(311, 26, new byte[] { 0x01 });
        RadiusAttribute attr = vsa.ToRadiusAttribute();

        Assert.Equal(RadiusAttributeType.VendorSpecific, attr.Type);
        // 值 = 4（Vendor-Id）+ 2 + 1 = 7。
        Assert.Equal(7, attr.Value.Length);
    }

    [Fact]
    public void Parse_TooShort_Throws()
    {
        Assert.Throws<RadiusFormatException>(() => VendorSpecificAttribute.Parse(new byte[] { 0x00, 0x00, 0x01 }));
    }

    [Fact]
    public void Parse_InvalidSubLength_Throws()
    {
        // Vendor-Id(4) + Vendor-Type(1) + Vendor-Length(1，非法值 1 < 2)。
        var data = new byte[] { 0x00, 0x00, 0x01, 0x37, 0x0B, 0x01 };
        Assert.Throws<RadiusFormatException>(() => VendorSpecificAttribute.Parse(data));
    }

    [Fact]
    public void Packet_Encode_Parse_WithVsa_RoundTrip()
    {
        byte[] challenge = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var vsa = VendorSpecificAttribute.Create(VendorSpecificAttribute.MicrosoftVendorId, MsChapVendorTypes.MsChapChallenge, challenge);

        var packet = new RadiusPacket(
            RadiusCode.AccessChallenge,
            identifier: 7,
            authenticator: Enumerable.Repeat((byte)0xAB, 16).ToArray(),
            attributes:
            [
                vsa.ToRadiusAttribute(),
            ]);

        byte[] encoded = packet.Encode();
        RadiusPacket parsed = RadiusPacketParser.Parse(encoded);

        RadiusAttribute attr = parsed.GetAttribute(RadiusAttributeType.VendorSpecific)!;
        Assert.NotNull(attr);

        var parsedVsa = VendorSpecificAttribute.Parse(attr.Value);
        Assert.Equal(VendorSpecificAttribute.MicrosoftVendorId, parsedVsa.VendorId);
        Assert.Equal(challenge, parsedVsa.Get(MsChapVendorTypes.MsChapChallenge));
    }
}
