using AlphaId.Radius.Eap;
using Xunit;

namespace AlphaId.Radius.Tests;

public class EapMessageTest
{
    [Fact]
    public void ParseHeader_ValidRequest_ReturnsCorrectHeader()
    {
        byte[] message = EapMessage.Build(EapMessage.CodeRequest, 7, [EapMessage.TypeIdentity]);

        EapMessage.Header header = EapMessage.ParseHeader(message);

        Assert.Equal(EapMessage.CodeRequest, header.Code);
        Assert.Equal(7, header.Identifier);
        Assert.Equal(message.Length, header.Length);
    }

    [Fact]
    public void Build_RequestIdentity_HasCorrectLength()
    {
        // EAP-Request/Identity：4 字节头 + 1 字节 type = 5 字节。
        byte[] message = EapMessage.Build(EapMessage.CodeRequest, 0, [EapMessage.TypeIdentity]);

        Assert.Equal(5, message.Length);
        Assert.Equal(EapMessage.CodeRequest, message[0]);
        Assert.Equal(EapMessage.TypeIdentity, message[4]);
    }

    [Fact]
    public void ParseHeader_TooShort_Throws()
    {
        var data = new byte[] { EapMessage.CodeRequest, 0, 0, 0 };

        Assert.Throws<EapFormatException>(() => EapMessage.ParseHeader(data));
    }

    [Fact]
    public void ParseHeader_LengthBeyondData_Throws()
    {
        var data = new byte[] { EapMessage.CodeRequest, 0, 0, 100 };

        Assert.Throws<EapFormatException>(() => EapMessage.ParseHeader(data));
    }

    [Fact]
    public void Build_Success_HasNoPayload()
    {
        byte[] message = EapMessage.Build(EapMessage.CodeSuccess, 3);

        Assert.Equal(4, message.Length);
        Assert.Equal(EapMessage.CodeSuccess, message[0]);
    }
}
