using AlphaId.Radius.Accounting;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace AlphaId.Radius.Tests;

/// <summary>
/// 针对 Accounting-Request 认证器（RFC 2866 §3）与 Accounting-Request 解析的单元测试。
/// </summary>
public class RadiusAccountingTests
{
    private const string SharedSecret = "testing123";

    [Fact]
    public void ComputeAccountingRequest_IsDeterministic()
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [1]),
            new(RadiusAttributeType.AcctSessionId, "session-1"),
        };

        byte[] a = RadiusAuthenticator.ComputeAccountingRequest(7, attributes, SharedSecret);
        byte[] b = RadiusAuthenticator.ComputeAccountingRequest(7, attributes, SharedSecret);

        Assert.Equal(a, b);
        Assert.Equal(RadiusAuthenticator.Length, a.Length);
    }

    [Fact]
    public void ComputeAccountingRequest_DiffersFromResponseAlgorithm()
    {
        // Accounting-Request 认证器（整包置零 MD5）应不同于响应认证器算法（请求认证器参与计算）。
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [1]),
        };
        byte[] requestAuthenticator = RadiusAuthenticator.CreateRequest();

        byte[] accounting = RadiusAuthenticator.ComputeAccountingRequest(7, attributes, SharedSecret);
        byte[] responseStyle = RadiusAuthenticator.ComputeResponse(
            RadiusCode.AccountingRequest, 7, requestAuthenticator, attributes, SharedSecret);

        Assert.NotEqual(accounting, responseStyle);
    }

    [Fact]
    public void VerifyAccountingRequest_Correct_ReturnsTrue()
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [1]),
            new(RadiusAttributeType.AcctSessionId, "abc123"),
        };
        byte[] authenticator = RadiusAuthenticator.ComputeAccountingRequest(3, attributes, SharedSecret);

        Assert.True(RadiusAuthenticator.VerifyAccountingRequest(3, attributes, SharedSecret, authenticator));
    }

    [Fact]
    public void VerifyAccountingRequest_Tampered_ReturnsFalse()
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [1]),
        };
        byte[] authenticator = RadiusAuthenticator.ComputeAccountingRequest(3, attributes, SharedSecret);
        authenticator[0] ^= 0xFF;

        Assert.False(RadiusAuthenticator.VerifyAccountingRequest(3, attributes, SharedSecret, authenticator));
    }

    [Fact]
    public void ComputeAccountingResponse_MatchesRfc2866ResponseAuthenticator()
    {
        // RFC 2866 §4.1：MD5(Code + Identifier + Length + RequestAuthenticator + Attributes + SharedSecret)，
        // 响应无属性，Length = 20。注意不是请求认证器的原样回显。
        byte identifier = 7;
        byte[] requestAuth = RadiusAuthenticator.CreateRequest();
        byte[] responseAuth = RadiusAuthenticator.ComputeAccountingResponse(identifier, requestAuth, SharedSecret);

        byte[] secretBytes = Encoding.UTF8.GetBytes(SharedSecret);
        byte[] payload = [0x05, identifier, 0x00, 20, .. requestAuth, .. secretBytes];
        byte[] expected = MD5.HashData(payload);

        Assert.Equal(expected, responseAuth);
        Assert.NotEqual(requestAuth, responseAuth);
    }

    [Fact]
    public void Parse_StartRequest_ExtractsAllFields()
    {
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            5,
            RadiusAuthenticator.CreateRequest(),
            [
                new RadiusAttribute(RadiusAttributeType.AcctStatusType, [1]),
                new RadiusAttribute(RadiusAttributeType.AcctSessionId, "sess-001"),
                new RadiusAttribute(RadiusAttributeType.UserName, "alice"),
                new RadiusAttribute(RadiusAttributeType.AcctSessionTime, new byte[] { 0, 0, 0, 120 }),
                new RadiusAttribute(RadiusAttributeType.AcctInputOctets, new byte[] { 0, 0, 1, 0 }),
                new RadiusAttribute(RadiusAttributeType.AcctOutputOctets, new byte[] { 0, 0, 2, 0 }),
                new RadiusAttribute(RadiusAttributeType.AcctInputPackets, new byte[] { 0, 0, 0, 10 }),
                new RadiusAttribute(RadiusAttributeType.AcctOutputPackets, new byte[] { 0, 0, 0, 20 }),
                new RadiusAttribute(RadiusAttributeType.CallingStationId, "AA:BB:CC:DD:EE:FF"),
                new RadiusAttribute(RadiusAttributeType.FramedIpAddress, new byte[] { 192, 168, 1, 100 }),
                new RadiusAttribute(RadiusAttributeType.Class, "auth-abc123def456"),
            ]);

        RadiusAccountingRequest result = RadiusAccountingRequest.Parse(packet);

        Assert.Equal(AccountingStatusType.Start, result.StatusType);
        Assert.Equal("sess-001", result.SessionId);
        Assert.Equal("alice", result.UserName);
        Assert.Equal(120u, result.SessionTime);
        Assert.Equal(256u, result.InputOctets);
        Assert.Equal(512u, result.OutputOctets);
        Assert.Equal(10u, result.InputPackets);
        Assert.Equal(20u, result.OutputPackets);
        Assert.Null(result.TerminateCause);
        Assert.Equal("AA:BB:CC:DD:EE:FF", result.CallingStationId);
        Assert.Equal(System.Net.IPAddress.Parse("192.168.1.100"), result.FramedIpAddress);
        Assert.Equal("auth-abc123def456", result.SessionClass);
    }

    [Fact]
    public void Parse_StopRequest_ExtractsTerminateCause()
    {
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            6,
            RadiusAuthenticator.CreateRequest(),
            [
                new RadiusAttribute(RadiusAttributeType.AcctStatusType, [2]),
                new RadiusAttribute(RadiusAttributeType.AcctSessionId, "sess-001"),
                new RadiusAttribute(RadiusAttributeType.AcctSessionTime, new byte[] { 0, 0, 1, 44 }),
                new RadiusAttribute(RadiusAttributeType.AcctTerminateCause, new byte[] { 0, 0, 0, 4 }),
            ]);

        RadiusAccountingRequest result = RadiusAccountingRequest.Parse(packet);

        Assert.Equal(AccountingStatusType.Stop, result.StatusType);
        Assert.Equal(AccountingTerminateCause.IdleTimeout, result.TerminateCause);
        Assert.Equal(300u, result.SessionTime);
    }

    [Fact]
    public void Parse_StatusTypeAsFourByteInteger_IsAccepted()
    {
        // 真机（如 H3C/Comware）按 RFC 2866 §5.1 发送 4 字节 Acct-Status-Type：0x00000001 = Start。
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            1,
            RadiusAuthenticator.CreateRequest(),
            [
                new RadiusAttribute(RadiusAttributeType.AcctStatusType, new byte[] { 0, 0, 0, 1 }),
                new RadiusAttribute(RadiusAttributeType.AcctSessionId, "00000037"),
                new RadiusAttribute(RadiusAttributeType.UserName, "liubei"),
                new RadiusAttribute(RadiusAttributeType.AcctInputOctets, new byte[] { 0, 0, 0, 123 }),
                new RadiusAttribute(RadiusAttributeType.AcctOutputOctets, new byte[] { 0, 0, 1, 200 }),
            ]);

        RadiusAccountingRequest result = RadiusAccountingRequest.Parse(packet);

        Assert.Equal(AccountingStatusType.Start, result.StatusType);
        Assert.Equal("00000037", result.SessionId);
        Assert.Equal("liubei", result.UserName);
        Assert.Equal(123u, result.InputOctets);
        Assert.Equal(456u, result.OutputOctets);
    }

    [Fact]
    public void Parse_FourByteStatusTypeAndTerminateCause_StopIsAccepted()
    {
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            2,
            RadiusAuthenticator.CreateRequest(),
            [
                new RadiusAttribute(RadiusAttributeType.AcctStatusType, new byte[] { 0, 0, 0, 2 }),
                new RadiusAttribute(RadiusAttributeType.AcctSessionId, "sess-4b"),
                new RadiusAttribute(RadiusAttributeType.AcctTerminateCause, new byte[] { 0, 0, 0, 4 }),
            ]);

        RadiusAccountingRequest result = RadiusAccountingRequest.Parse(packet);

        Assert.Equal(AccountingStatusType.Stop, result.StatusType);
        Assert.Equal(AccountingTerminateCause.IdleTimeout, result.TerminateCause);
    }

    [Fact]
    public void Parse_OneByteStatusTypeAndTerminateCause_AreStillAccepted()
    {
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            3,
            RadiusAuthenticator.CreateRequest(),
            [
                new RadiusAttribute(RadiusAttributeType.AcctStatusType, [2]),
                new RadiusAttribute(RadiusAttributeType.AcctSessionId, "sess-1b"),
                new RadiusAttribute(RadiusAttributeType.AcctTerminateCause, [4]),
            ]);

        RadiusAccountingRequest result = RadiusAccountingRequest.Parse(packet);

        Assert.Equal(AccountingStatusType.Stop, result.StatusType);
        Assert.Equal(AccountingTerminateCause.IdleTimeout, result.TerminateCause);
    }

    [Fact]
    public void Parse_UnknownStatusType_Throws()
    {
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            4,
            RadiusAuthenticator.CreateRequest(),
            [
                new RadiusAttribute(RadiusAttributeType.AcctStatusType, new byte[] { 0, 0, 0, 99 }),
                new RadiusAttribute(RadiusAttributeType.AcctSessionId, "sess-bad"),
            ]);

        Assert.Throws<RadiusFormatException>(() => RadiusAccountingRequest.Parse(packet));
    }

    [Fact]
    public void Parse_MissingStatusType_Throws()
    {
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            1,
            RadiusAuthenticator.CreateRequest(),
            [new RadiusAttribute(RadiusAttributeType.AcctSessionId, "sess-1")]);

        Assert.Throws<RadiusFormatException>(() => RadiusAccountingRequest.Parse(packet));
    }

    [Fact]
    public void Parse_InvalidStatusType_Throws()
    {
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            1,
            RadiusAuthenticator.CreateRequest(),
            [new RadiusAttribute(RadiusAttributeType.AcctStatusType, [99])]);

        Assert.Throws<RadiusFormatException>(() => RadiusAccountingRequest.Parse(packet));
    }
}
