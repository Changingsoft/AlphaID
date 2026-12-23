using AlphaId.Radius;
using AlphaId.Radius.CoA;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;
// ReSharper disable StringLiteralTypo

namespace AlphaId.Radius.Tests;

/// <summary>
/// 验证 RFC 5176 动态授权报文：Disconnect-Request / CoA-Request 的认证器计算与组装，
/// 以及 ACK / NAK 响应认证器校验与 Error-Cause 解析。
/// </summary>
public sealed class RadiusDynamicAuthorizationTests
{
    private const string Secret = "testing123";

    private static byte[] UInt32Bytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static RadiusPacket BuildResponse(RadiusCode code, RadiusPacket request, params RadiusAttribute[] attributes)
    {
        var list = attributes.ToList();
        byte[] authenticator = RadiusAuthenticator.ComputeResponse(code, request.Identifier, request.Authenticator, list, Secret);
        return new RadiusPacket(code, request.Identifier, authenticator, list);
    }

    [Fact]
    public void BuildDisconnectRequest_AuthenticatorMatchesRfc5176Formula()
    {
        const byte identifier = 0x2A;
        RadiusPacket request = RadiusDynamicAuthorization.BuildDisconnectRequest(
            identifier,
            "alice",
            "sess-1",
            IPAddress.Parse("10.0.0.1"),
            IPAddress.Parse("192.168.1.50"),
            Secret);

        Assert.Equal(RadiusCode.DisconnectRequest, request.Code);
        Assert.Equal((byte)40, (byte)request.Code);
        Assert.Equal(identifier, request.Identifier);
        Assert.Equal("alice", request.GetString(RadiusAttributeType.UserName));
        Assert.Equal("sess-1", request.GetString(RadiusAttributeType.AcctSessionId));
        Assert.Equal(IPAddress.Parse("10.0.0.1").GetAddressBytes(), request.GetAttribute(RadiusAttributeType.NasIpAddress)!.Value);
        Assert.Equal(IPAddress.Parse("192.168.1.50").GetAddressBytes(), request.GetAttribute(RadiusAttributeType.FramedIpAddress)!.Value);

        // 独立按 RFC 5176 §2.3 公式计算：MD5(Code + Identifier + Length + 16 字节零 + Attributes + SharedSecret)。
        byte[] encodedAttributes = request.Attributes.SelectMany(a => a.Encode()).ToArray();
        int length = 20 + encodedAttributes.Length;
        var buffer = new List<byte> { 40, identifier, (byte)(length >> 8), (byte)(length & 0xFF) };
        buffer.AddRange(new byte[16]);
        buffer.AddRange(encodedAttributes);
        buffer.AddRange(Encoding.UTF8.GetBytes(Secret));
        byte[] expected = MD5.HashData(buffer.ToArray());

        Assert.Equal(expected, request.Authenticator);
    }

    [Fact]
    public void BuildDisconnectRequest_WithoutSessionIdentity_Throws()
    {
        Assert.Throws<ArgumentException>(() => RadiusDynamicAuthorization.BuildDisconnectRequest(
            1, null, null, IPAddress.Loopback, null, Secret));
    }

    [Fact]
    public void BuildCoaRequest_ContainsChangeAttributes()
    {
        var change = new RadiusAttribute(RadiusAttributeType.FilterId, "quota-throttle");
        RadiusPacket request = RadiusDynamicAuthorization.BuildCoaRequest(
            7, "alice", "sess-2", IPAddress.Parse("10.0.0.2"), null, [change], Secret);

        Assert.Equal(RadiusCode.CoaRequest, request.Code);
        Assert.Equal((byte)43, (byte)request.Code);
        Assert.Equal("quota-throttle", request.GetString(RadiusAttributeType.FilterId));

        byte[] expected = RadiusAuthenticator.ComputeRequestAuthenticator(
            RadiusCode.CoaRequest, request.Identifier, request.Attributes, Secret);
        Assert.Equal(expected, request.Authenticator);
    }

    [Fact]
    public void VerifyResponse_AcceptsValidAck_AndRejectsTampered()
    {
        RadiusPacket request = RadiusDynamicAuthorization.BuildDisconnectRequest(
            9, "alice", "sess-3", IPAddress.Loopback, null, Secret);

        RadiusPacket ack = BuildResponse(RadiusCode.DisconnectAck, request);
        Assert.True(RadiusDynamicAuthorization.VerifyResponse(ack, request, Secret));
        Assert.True(RadiusDynamicAuthorization.IsAck(ack.Code));
        Assert.False(RadiusDynamicAuthorization.IsNak(ack.Code));

        // 篡改响应属性后认证器不再匹配。
        RadiusPacket tampered = BuildResponse(RadiusCode.DisconnectAck, request);
        tampered.Attributes.Add(new RadiusAttribute(RadiusAttributeType.ReplyMessage, "injected"));
        Assert.False(RadiusDynamicAuthorization.VerifyResponse(tampered, request, Secret));

        // 使用错误密钥校验失败。
        Assert.False(RadiusDynamicAuthorization.VerifyResponse(ack, request, "other-secret"));

        // Identifier 不一致校验失败。
        var wrongId = new RadiusPacket(RadiusCode.DisconnectAck, (byte)(request.Identifier + 1), ack.Authenticator, ack.Attributes);
        Assert.False(RadiusDynamicAuthorization.VerifyResponse(wrongId, request, Secret));
    }

    [Fact]
    public void GetErrorCause_ParsesNakErrorCauseAttribute()
    {
        RadiusPacket request = RadiusDynamicAuthorization.BuildDisconnectRequest(
            11, "alice", "sess-4", IPAddress.Loopback, null, Secret);

        // Error-Cause = 503（Session Context Not Found，RFC 5176 §3.10）。
        RadiusPacket nak = BuildResponse(
            RadiusCode.DisconnectNak, request,
            new RadiusAttribute(RadiusAttributeType.ErrorCause, UInt32Bytes(503)));

        Assert.True(RadiusDynamicAuthorization.IsNak(nak.Code));
        Assert.False(RadiusDynamicAuthorization.IsAck(nak.Code));
        Assert.Equal(503, RadiusDynamicAuthorization.GetErrorCause(nak));

        RadiusPacket ackWithoutCause = BuildResponse(RadiusCode.DisconnectAck, request);
        Assert.Null(RadiusDynamicAuthorization.GetErrorCause(ackWithoutCause));
    }
}
