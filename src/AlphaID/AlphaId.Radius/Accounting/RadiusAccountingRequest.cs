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

    /// <summary>输入字节数（Acct-Input-Octets，RFC 2866 §5.3，4 字节无符号整数）。</summary>
    public uint? InputOctets { get; init; }

    /// <summary>输出字节数（Acct-Output-Octets，RFC 2866 §5.4，4 字节无符号整数）。</summary>
    public uint? OutputOctets { get; init; }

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
    /// 认证时下发的 Class 属性（RFC 2865 §5.25），由 NAS 在计费报文中原样回传，
    /// 用于把计费记录关联到对应的认证会话。
    /// </summary>
    public string? SessionClass { get; init; }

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

        // RFC 2866 §5.1 规定 Acct-Status-Type 为 4 字节整数；部分 NAS 只发 1 字节，两种写法都接受。
        uint? statusValue = ReadUInt32(statusAttr.Value);
        if (statusValue is null || statusValue.Value > int.MaxValue || !Enum.IsDefined(typeof(AccountingStatusType), (int)statusValue.Value))
            throw new RadiusFormatException($"Acct-Status-Type 值非法：{statusValue?.ToString() ?? "空"}。");

        return new RadiusAccountingRequest
        {
            StatusType = (AccountingStatusType)statusValue.Value,
            SessionId = packet.GetString(RadiusAttributeType.AcctSessionId),
            UserName = packet.GetString(RadiusAttributeType.UserName),
            SessionTime = GetUInt32(packet, RadiusAttributeType.AcctSessionTime),
            InputOctets = GetUInt32(packet, RadiusAttributeType.AcctInputOctets),
            OutputOctets = GetUInt32(packet, RadiusAttributeType.AcctOutputOctets),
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
            SessionClass = packet.GetString(RadiusAttributeType.Class),
        };
    }

    private static uint? GetUInt32(RadiusPacket packet, byte type)
        => ReadUInt32(packet.GetAttribute(type)?.Value);

    /// <summary>
    /// 读取无符号整型属性值。RFC 2866 规定为 4 字节大端整数，但部分 NAS 只发 1~2 字节
    /// （例如 Acct-Status-Type 只发 1 字节），这里对 1~4 字节统一按大端整数解析。
    /// </summary>
    private static uint? ReadUInt32(byte[]? value)
    {
        if (value is not { Length: > 0 and <= 4 })
            return null;

        uint result = 0;
        foreach (byte b in value)
            result = (result << 8) | b;
        return result;
    }

    private static AccountingTerminateCause? GetTerminateCause(RadiusPacket packet)
    {
        uint? cause = ReadUInt32(packet.GetAttribute(RadiusAttributeType.AcctTerminateCause)?.Value);
        if (cause is null || cause.Value > int.MaxValue)
            return null;

        int value = (int)cause.Value;
        return Enum.IsDefined(typeof(AccountingTerminateCause), value) ? (AccountingTerminateCause)value : null;
    }

    private static IPAddress? GetIpAddress(RadiusPacket packet, byte type)
    {
        byte[]? value = packet.GetAttribute(type)?.Value;
        return value is { Length: 4 } ? new IPAddress(value) : null;
    }
}
