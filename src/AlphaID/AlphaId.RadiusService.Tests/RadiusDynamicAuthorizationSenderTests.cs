using AlphaId.Radius;
using AlphaId.Radius.CoA;
using System.Net;
using System.Net.Sockets;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 真实 UDP 回环测试 <see cref="RadiusDynamicAuthorizationSender"/>：模拟 NAS 接收 Disconnect-Request
/// 并回 ACK / NAK 或无响应，验证认证器校验与超时重试路径。
/// </summary>
public sealed class RadiusDynamicAuthorizationSenderTests
{
    private const string SharedSecret = "testing123";

    private static byte[] UInt32Bytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static RadiusPacket BuildResponse(RadiusCode code, RadiusPacket request, params RadiusAttribute[] attributes)
    {
        var list = attributes.ToList();
        byte[] authenticator = RadiusAuthenticator.ComputeResponse(code, request.Identifier, request.Authenticator, list, SharedSecret);
        return new RadiusPacket(code, request.Identifier, authenticator, list);
    }

    [Fact]
    public async Task SendDisconnectAsync_WhenNasRepliesAck_ReturnsSuccess()
    {
        var client = new RadiusClient("nas", "127.0.0.1", SharedSecret) { SupportsCoA = true };
        using var nas = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        client.CoAPort = ((IPEndPoint)nas.Client.LocalEndPoint!).Port;

        RadiusPacket? receivedRequest = null;
        Task responder = Task.Run(async () =>
        {
            UdpReceiveResult received = await nas.ReceiveAsync(TestContext.Current.CancellationToken);
            RadiusPacket request = RadiusPacketParser.Parse(received.Buffer);
            receivedRequest = request;

            byte[] expected = RadiusAuthenticator.ComputeRequestAuthenticator(
                RadiusCode.DisconnectRequest, request.Identifier, request.Attributes, SharedSecret);
            Assert.Equal(expected, request.Authenticator);

            RadiusPacket ack = BuildResponse(RadiusCode.DisconnectAck, request);
            await nas.SendAsync(ack.Encode(), received.RemoteEndPoint, TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        var sender = new RadiusDynamicAuthorizationSender(timeoutMilliseconds: 2000, attempts: 1);
        RadiusCoAResult result = await sender.SendDisconnectAsync(
            client, IPAddress.Loopback, "alice", "sess-1", null, TestContext.Current.CancellationToken);
        await responder;

        Assert.True(result.Succeeded);
        Assert.Equal(RadiusCode.DisconnectAck, result.ResponseCode);
        Assert.Null(result.FailureReason);
        Assert.NotNull(receivedRequest);
        Assert.Equal(RadiusCode.DisconnectRequest, receivedRequest!.Code);
        Assert.Equal("alice", receivedRequest.GetString(RadiusAttributeType.UserName));
        Assert.Equal("sess-1", receivedRequest.GetString(RadiusAttributeType.AcctSessionId));
    }

    [Fact]
    public async Task SendDisconnectAsync_WhenNasRepliesNak_ReturnsFailureWithErrorCause()
    {
        var client = new RadiusClient("nas", "127.0.0.1", SharedSecret) { SupportsCoA = true };
        using var nas = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        client.CoAPort = ((IPEndPoint)nas.Client.LocalEndPoint!).Port;

        Task responder = Task.Run(async () =>
        {
            UdpReceiveResult received = await nas.ReceiveAsync(TestContext.Current.CancellationToken);
            RadiusPacket request = RadiusPacketParser.Parse(received.Buffer);
            RadiusPacket nak = BuildResponse(
                RadiusCode.DisconnectNak, request,
                new RadiusAttribute(RadiusAttributeType.ErrorCause, UInt32Bytes(503)));
            await nas.SendAsync(nak.Encode(), received.RemoteEndPoint, TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        var sender = new RadiusDynamicAuthorizationSender(timeoutMilliseconds: 2000, attempts: 1);
        RadiusCoAResult result = await sender.SendDisconnectAsync(
            client, IPAddress.Loopback, "alice", "sess-2", null, TestContext.Current.CancellationToken);
        await responder;

        Assert.False(result.Succeeded);
        Assert.Equal(RadiusCode.DisconnectNak, result.ResponseCode);
        Assert.Equal(503, result.ErrorCause);
        Assert.Contains("503", result.FailureReason);
    }

    [Fact]
    public async Task SendCoaAsync_WhenNasDoesNotReply_ReturnsTimeoutFailure()
    {
        var client = new RadiusClient("nas", "127.0.0.1", SharedSecret) { SupportsCoA = true };
        // 绑定但不回包的套接字：模拟 NAS 无响应。
        using var silentNas = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        client.CoAPort = ((IPEndPoint)silentNas.Client.LocalEndPoint!).Port;

        var sender = new RadiusDynamicAuthorizationSender(timeoutMilliseconds: 150, attempts: 2);
        RadiusCoAResult result = await sender.SendCoaAsync(
            client, IPAddress.Loopback, "alice", "sess-3", null,
            [new RadiusAttribute(RadiusAttributeType.FilterId, "quota-throttle")],
            TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Null(result.ResponseCode);
        Assert.Equal("等待 NAS 响应超时。", result.FailureReason);
    }

    [Fact]
    public async Task SendDisconnectAsync_WhenClientDoesNotSupportCoA_ReturnsFailureWithoutSending()
    {
        var client = new RadiusClient("nas", "127.0.0.1", SharedSecret) { SupportsCoA = false };

        var sender = new RadiusDynamicAuthorizationSender(100, 1);
        RadiusCoAResult result = await sender.SendDisconnectAsync(
            client, IPAddress.Loopback, "alice", "sess-4", null, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("CoA", result.FailureReason);
    }
}
