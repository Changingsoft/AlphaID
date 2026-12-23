using System.Net;
using System.Security.Cryptography;

namespace AlphaId.Radius.CoA;

/// <summary>
/// RFC 5176 动态授权报文的构造与校验（Disconnect-Request / CoA-Request 及其 ACK / NAK）。
/// </summary>
/// <remarks>
/// <para>
/// 请求认证器（RFC 5176 §2.3）：<c>MD5(Code + Identifier + Length + 16 字节零 + Attributes + SharedSecret)</c>，
/// 与 Accounting-Request 同一公式（见 <see cref="RadiusAuthenticator.ComputeRequestAuthenticator"/>）。
/// </para>
/// <para>
/// 响应认证器（RFC 5176 §2.2）：<c>MD5(Code + Identifier + Length + RequestAuthenticator + Attributes + SharedSecret)</c>，
/// 与 Access-Accept 同一公式（见 <see cref="RadiusAuthenticator.ComputeResponse"/>）。
/// </para>
/// </remarks>
public static class RadiusDynamicAuthorization
{
    /// <summary>动态授权默认 UDP 端口（RFC 5176 §1）。</summary>
    public const int DefaultPort = 3799;

    /// <summary>
    /// 构造 Disconnect-Request（RFC 5176 §3.1）：按会话标识断开一个在线会话。
    /// </summary>
    /// <param name="identifier">报文标识（用于与响应配对）。</param>
    /// <param name="userName">用户名（User-Name）。</param>
    /// <param name="acctSessionId">计费会话标识（Acct-Session-Id）。</param>
    /// <param name="nasIpAddress">NAS IP 地址（NAS-IP-Address）。</param>
    /// <param name="framedIpAddress">用户分配的 IP（Framed-IP-Address，可选）。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    public static RadiusPacket BuildDisconnectRequest(
        byte identifier,
        string? userName,
        string? acctSessionId,
        IPAddress? nasIpAddress,
        IPAddress? framedIpAddress,
        string sharedSecret)
    {
        List<RadiusAttribute> attributes = BuildIdentifyingAttributes(userName, acctSessionId, nasIpAddress, framedIpAddress);
        byte[] authenticator = RadiusAuthenticator.ComputeRequestAuthenticator(RadiusCode.DisconnectRequest, identifier, attributes, sharedSecret);
        return new RadiusPacket(RadiusCode.DisconnectRequest, identifier, authenticator, attributes);
    }

    /// <summary>
    /// 构造 CoA-Request（RFC 5176 §3.4）：按会话标识修改在线会话的授权属性（如限速 Filter-Id）。
    /// </summary>
    /// <param name="identifier">报文标识。</param>
    /// <param name="userName">用户名（User-Name）。</param>
    /// <param name="acctSessionId">计费会话标识（Acct-Session-Id）。</param>
    /// <param name="nasIpAddress">NAS IP 地址（NAS-IP-Address）。</param>
    /// <param name="framedIpAddress">用户分配的 IP（Framed-IP-Address，可选）。</param>
    /// <param name="changeAttributes">要变更的授权属性（如 Filter-Id、Session-Timeout）。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    public static RadiusPacket BuildCoaRequest(
        byte identifier,
        string? userName,
        string? acctSessionId,
        IPAddress? nasIpAddress,
        IPAddress? framedIpAddress,
        IReadOnlyList<RadiusAttribute> changeAttributes,
        string sharedSecret)
    {
        ArgumentNullException.ThrowIfNull(changeAttributes);

        List<RadiusAttribute> attributes = BuildIdentifyingAttributes(userName, acctSessionId, nasIpAddress, framedIpAddress);
        attributes.AddRange(changeAttributes);
        byte[] authenticator = RadiusAuthenticator.ComputeRequestAuthenticator(RadiusCode.CoaRequest, identifier, attributes, sharedSecret);
        return new RadiusPacket(RadiusCode.CoaRequest, identifier, authenticator, attributes);
    }

    /// <summary>判断响应码是否为确认（Disconnect-ACK / CoA-ACK）。</summary>
    public static bool IsAck(RadiusCode code) => code is RadiusCode.DisconnectAck or RadiusCode.CoaAck;

    /// <summary>判断响应码是否为拒绝（Disconnect-NAK / CoA-NAK）。</summary>
    public static bool IsNak(RadiusCode code) => code is RadiusCode.DisconnectNak or RadiusCode.CoaNak;

    /// <summary>
    /// 校验响应报文的认证器（RFC 5176 §2.2）。响应须与请求的 Identifier 一致，
    /// 且认证器等于 <c>MD5(Code + Identifier + Length + RequestAuthenticator + Attributes + SharedSecret)</c>。
    /// </summary>
    public static bool VerifyResponse(RadiusPacket response, RadiusPacket request, string sharedSecret)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(request);

        if (response.Identifier != request.Identifier)
            return false;

        if (response.Authenticator.Length != RadiusAuthenticator.Length)
            return false;

        byte[] expected = RadiusAuthenticator.ComputeResponse(
            response.Code, response.Identifier, request.Authenticator, response.Attributes, sharedSecret);
        return CryptographicOperations.FixedTimeEquals(expected, response.Authenticator);
    }

    /// <summary>
    /// 解析 NAK 响应中的 Error-Cause 属性（RFC 5176 §3.10，4 字节整数）；不存在时返回 null。
    /// </summary>
    public static int? GetErrorCause(RadiusPacket response)
    {
        ArgumentNullException.ThrowIfNull(response);

        byte[]? value = response.GetAttribute(RadiusAttributeType.ErrorCause)?.Value;
        if (value is not { Length: 4 })
            return null;

        return (value[0] << 24) | (value[1] << 16) | (value[2] << 8) | value[3];
    }

    private static List<RadiusAttribute> BuildIdentifyingAttributes(
        string? userName,
        string? acctSessionId,
        IPAddress? nasIpAddress,
        IPAddress? framedIpAddress)
    {
        if (string.IsNullOrWhiteSpace(userName) && string.IsNullOrWhiteSpace(acctSessionId))
            throw new ArgumentException("动态授权请求至少需要 User-Name 或 Acct-Session-Id 作为会话标识。");

        var attributes = new List<RadiusAttribute>();
        if (!string.IsNullOrWhiteSpace(userName))
            attributes.Add(new RadiusAttribute(RadiusAttributeType.UserName, userName));

        if (!string.IsNullOrWhiteSpace(acctSessionId))
            attributes.Add(new RadiusAttribute(RadiusAttributeType.AcctSessionId, acctSessionId));

        if (nasIpAddress != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.NasIpAddress, nasIpAddress.GetAddressBytes()));

        if (framedIpAddress != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.FramedIpAddress, framedIpAddress.GetAddressBytes()));

        return attributes;
    }
}
