using System.Net;

namespace AlphaId.Radius.Accounting;

/// <summary>
/// RADIUS 计费请求（Accounting-Request，RFC 2866）解析后的上下文，包含从报文中提取的、
/// 供计费存储使用的信息。
/// </summary>
public sealed class RadiusAccountingRequest
{
    /// <summary>计费状态类型（Acct-Status-Type，RFC 2866 §5.1）。</summary>
    public AccountingStatusType StatusType { get; init; }

    /// <summary>计费会话标识（Acct-Session-Id，RFC 2866 §5.5）。</summary>
    public string? SessionId { get; init; }

    /// <summary>用户名（User-Name，RFC 2865 §5.1）。</summary>
    public string? UserName { get; init; }

    /// <summary>会话时长（Acct-Session-Time，RFC 2866 §5.7，秒）。</summary>
    public uint? SessionTime { get; init; }

    /// <summary>输入字节数（Acct-Input-Octets，RFC 2866 §5.3）。</summary>
    public ulong? InputOctets { get; init; }

    /// <summary>输出字节数（Acct-Output-Octets，RFC 2866 §5.4）。</summary>
    public ulong? OutputOctets { get; init; }

    /// <summary>输入包数（Acct-Input-Packets，RFC 2866 §5.8）。</summary>
    public uint? InputPackets { get; init; }

    /// <summary>输出包数（Acct-Output-Packets，RFC 2866 §5.9）。</summary>
    public uint? OutputPackets { get; init; }

    /// <summary>计费终止原因（Acct-Terminate-Cause，RFC 2866 §5.10）。</summary>
    public AccountingTerminateCause? TerminateCause { get; init; }

    /// <summary>计费延迟时间（Acct-Delay-Time，RFC 2866 §5.2，秒）。</summary>
    public uint? DelayTime { get; init; }

    /// <summary>主叫站标识（Calling-Station-Id，通常是客户端 MAC）。</summary>
    public string? CallingStationId { get; init; }

    /// <summary>被叫站标识（Called-Station-Id，通常是 NAS/接入点标识）。</summary>
    public string? CalledStationId { get; init; }

    /// <summary>NAS 标识（Nas-Identifier，RFC 2865 §5.32）或 NAS 端口标识（NAS-Port-Id）。</summary>
    public string? NasIdentifier { get; init; }

    /// <summary>帧 IP 地址（Framed-IP-Address，RFC 2865 §5.8，用户分配的 IP）。</summary>
    public IPAddress? FramedIpAddress { get; init; }

    /// <summary>NAS IP 地址（NAS-IP-Address，RFC 2865 §5.4，发起计费的 NAS）。</summary>
    public IPAddress? NasIpAddress { get; init; }

    /// <summary>
    /// 从 Accounting-Request 报文解析计费上下文。
    /// </summary>
    /// <param name="packet">Accounting-Request 报文。</param>
    /// <exception cref="RadiusFormatException">Acct-Status-Type 缺失或值非法。</exception>
    public static RadiusAccountingRequest Parse(RadiusPacket packet)
    {
        RadiusAttribute? statusAttr = packet.GetAttribute(RadiusAttributeType.AcctStatusType);
        if (statusAttr == null)
            throw new RadiusFormatException("Accounting-Request 缺少 Acct-Status-Type 属性。");

        int statusValue = statusAttr.Value.Length > 0 ? statusAttr.Value[0] : -1;
        if (!Enum.IsDefined(typeof(AccountingStatusType), statusValue))
            throw new RadiusFormatException($"Acct-Status-Type 值非法：{statusValue}。");

        return new RadiusAccountingRequest
        {
            StatusType = (AccountingStatusType)statusValue,
            SessionId = packet.GetString(RadiusAttributeType.AcctSessionId),
            UserName = packet.GetString(RadiusAttributeType.UserName),
            SessionTime = GetUInt32(packet, RadiusAttributeType.AcctSessionTime),
            InputOctets = GetUInt64(packet, RadiusAttributeType.AcctInputOctets),
            OutputOctets = GetUInt64(packet, RadiusAttributeType.AcctOutputOctets),
            InputPackets = GetUInt32(packet, RadiusAttributeType.AcctInputPackets),
            OutputPackets = GetUInt32(packet, RadiusAttributeType.AcctOutputPackets),
            TerminateCause = GetTerminateCause(packet),
            DelayTime = GetUInt32(packet, RadiusAttributeType.AcctDelayTime),
            CallingStationId = packet.GetString(RadiusAttributeType.CallingStationId),
            CalledStationId = packet.GetString(RadiusAttributeType.CalledStationId),
            NasIdentifier = packet.GetString(RadiusAttributeType.NasIdentifier)
                            ?? packet.GetString(RadiusAttributeType.NasPortId),
            FramedIpAddress = GetIpAddress(packet, RadiusAttributeType.FramedIpAddress),
            NasIpAddress = GetIpAddress(packet, RadiusAttributeType.NasIpAddress),
        };
    }

    private static uint? GetUInt32(RadiusPacket packet, byte type)
    {
        byte[]? value = packet.GetAttribute(type)?.Value;
        return value is { Length: 4 } ? (uint)((value[0] << 24) | (value[1] << 16) | (value[2] << 8) | value[3]) : null;
    }

    private static ulong? GetUInt64(RadiusPacket packet, byte type)
    {
        byte[]? value = packet.GetAttribute(type)?.Value;
        return value is { Length: 8 }
            ? ((ulong)value[0] << 56) | ((ulong)value[1] << 48) | ((ulong)value[2] << 40) | ((ulong)value[3] << 32)
              | ((ulong)value[4] << 24) | ((ulong)value[5] << 16) | ((ulong)value[6] << 8) | value[7]
            : null;
    }

    private static AccountingTerminateCause? GetTerminateCause(RadiusPacket packet)
    {
        byte[]? value = packet.GetAttribute(RadiusAttributeType.AcctTerminateCause)?.Value;
        if (value is not { Length: 4 })
            return null;

        int cause = (value[0] << 24) | (value[1] << 16) | (value[2] << 8) | value[3];
        return Enum.IsDefined(typeof(AccountingTerminateCause), cause) ? (AccountingTerminateCause)cause : null;
    }

    private static IPAddress? GetIpAddress(RadiusPacket packet, byte type)
    {
        byte[]? value = packet.GetAttribute(type)?.Value;
        return value is { Length: 4 } ? new IPAddress(value) : null;
    }
}
