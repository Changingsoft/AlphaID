using AlphaId.Radius;
using AlphaId.Radius.Eap;
using System.Text;

namespace AlphaId.RadiusService;

/// <summary>
/// 把 RADIUS 报文渲染为便于阅读的日志字符串，用于调试时观察「收到/发出了什么报文」。
/// </summary>
/// <remarks>
/// 输出形如：
/// <code>Access-Request id=42 attrs=[User-Name="alice", NAS-IP-Address=0xC0000201, Calling-Station-Id="00-11-22-33-44-55"]</code>
/// 对 User-Password（密文为二进制）等不具可读性的敏感属性做脱敏/十六进制摘要处理，避免日志泄漏。
/// </remarks>
internal static class RadiusPacketLogFormatter
{
    /// <summary>对敏感/不可读属性值的占位符。</summary>
    private const string Redacted = "<redacted>";

    /// <summary>把报文渲染为一行可读字符串。</summary>
    public static string Format(RadiusPacket packet)
    {
        var sb = new StringBuilder();
        sb.Append(GetCodeName(packet.Code));
        sb.Append(" id=").Append(packet.Identifier);
        sb.Append(" attrs=[");

        bool first = true;
        foreach (RadiusAttribute attribute in packet.Attributes)
        {
            if (!first)
                sb.Append(", ");
            first = false;

            sb.Append(GetAttributeTypeName(attribute.Type)).Append('=').Append(FormatAttributeValue(attribute));
        }

        sb.Append(']');
        return sb.ToString();
    }

    /// <summary>渲染单个属性的值；不可读或敏感值返回占位符/摘要。</summary>
    private static string FormatAttributeValue(RadiusAttribute attribute)
    {
        switch (attribute.Type)
        {
            case RadiusAttributeType.UserPassword:
                // 密文为二进制，解密需共享密钥，日志不展示明文；仅显示长度。
                return $"{Redacted}(len={attribute.Value.Length})";

            case RadiusAttributeType.MessageAuthenticator:
            case RadiusAttributeType.State:
            case RadiusAttributeType.Class:
                // 二进制/会话令牌，展示十六进制。
                return $"0x{Convert.ToHexString(attribute.Value)}";

            case RadiusAttributeType.VendorSpecific:
                return FormatVendorSpecific(attribute.Value);

            case RadiusAttributeType.EapMessage:
                return FormatEapMessage(attribute.Value);

            default:
                // 默认按 UTF-8 字符串展示；若含不可打印字节则回退十六进制。
                return IsPrintableAscii(attribute.Value)
                    ? $"\"{attribute.GetString()}\""
                    : $"0x{Convert.ToHexString(attribute.Value)}";
        }
    }

    /// <summary>渲染 Vendor-Specific（Type=26）属性：Vendor-Id + 子属性类型列表。</summary>
    private static string FormatVendorSpecific(byte[] value)
    {
        try
        {
            VendorSpecificAttribute vsa = VendorSpecificAttribute.Parse(value);
            var parts = vsa.SubAttributes
                .Select(sub => $"{GetVendorTypeName(vsa.VendorId, sub.Key)}=0x{Convert.ToHexString(sub.Value)}")
                .ToList();

            return $"vendor={vsa.VendorId}[{string.Join(", ", parts)}]";
        }
        catch (RadiusFormatException)
        {
            return $"0x{Convert.ToHexString(value)}";
        }
    }

    /// <summary>渲染 EAP-Message 属性：解析 EAP 头，展示 Code/Identifier/Length 与类型。</summary>
    private static string FormatEapMessage(byte[] value)
    {
        if (value.Length < 4)
            return $"0x{Convert.ToHexString(value)}";

        byte code = value[0];
        byte identifier = value[1];
        int length = (value[2] << 8) | value[3];

        string codeName = code switch
        {
            EapMessage.CodeRequest => "Request",
            EapMessage.CodeResponse => "Response",
            EapMessage.CodeSuccess => "Success",
            EapMessage.CodeFailure => "Failure",
            _ => code.ToString(),
        };

        // 若为 Request/Response 且含类型字段，展示 EAP 类型。
        if (length >= 5 && (code == EapMessage.CodeRequest || code == EapMessage.CodeResponse))
        {
            byte eapType = value[4];
            string typeName = eapType switch
            {
                EapMessage.TypeIdentity => "Identity",
                EapMessage.TypePeap => "PEAP",
                EapMessage.TypeMsChapV2 => "MS-CHAPv2",
                _ => eapType.ToString(),
            };
            return $"EAP[{codeName} id={identifier} len={length} type={typeName}]";
        }

        return $"EAP[{codeName} id={identifier} len={length}]";
    }

    /// <summary>RADIUS Code → 可读名称。</summary>
    private static string GetCodeName(RadiusCode code) => code switch
    {
        RadiusCode.AccessRequest => "Access-Request",
        RadiusCode.AccessAccept => "Access-Accept",
        RadiusCode.AccessReject => "Access-Reject",
        RadiusCode.AccountingRequest => "Accounting-Request",
        RadiusCode.AccountingResponse => "Accounting-Response",
        RadiusCode.AccessChallenge => "Access-Challenge",
        _ => code.ToString(),
    };

    /// <summary>属性类型（1 字节）→ 可读名称（RFC 2865/2866/2868/2869）。</summary>
    private static string GetAttributeTypeName(byte type) => type switch
    {
        RadiusAttributeType.UserName => "User-Name",
        RadiusAttributeType.UserPassword => "User-Password",
        RadiusAttributeType.ChapPassword => "CHAP-Password",
        RadiusAttributeType.NasIpAddress => "NAS-IP-Address",
        RadiusAttributeType.NasPort => "NAS-Port",
        RadiusAttributeType.ServiceType => "Service-Type",
        RadiusAttributeType.FramedProtocol => "Framed-Protocol",
        RadiusAttributeType.FramedIpAddress => "Framed-IP-Address",
        RadiusAttributeType.FramedIpNetmask => "Framed-IP-Netmask",
        RadiusAttributeType.FramedRouting => "Framed-Routing",
        RadiusAttributeType.FilterId => "Filter-Id",
        RadiusAttributeType.FramedMtu => "Framed-MTU",
        RadiusAttributeType.FramedCompression => "Framed-Compression",
        RadiusAttributeType.LoginIpHost => "Login-IP-Host",
        RadiusAttributeType.LoginService => "Login-Service",
        RadiusAttributeType.LoginTcpPort => "Login-TCP-Port",
        RadiusAttributeType.ReplyMessage => "Reply-Message",
        RadiusAttributeType.CallbackNumber => "Callback-Number",
        RadiusAttributeType.CallbackId => "Callback-Id",
        RadiusAttributeType.FramedRoute => "Framed-Route",
        RadiusAttributeType.State => "State",
        RadiusAttributeType.Class => "Class",
        RadiusAttributeType.VendorSpecific => "Vendor-Specific",
        RadiusAttributeType.SessionTimeout => "Session-Timeout",
        RadiusAttributeType.IdleTimeout => "Idle-Timeout",
        RadiusAttributeType.TerminationAction => "Termination-Action",
        RadiusAttributeType.CalledStationId => "Called-Station-Id",
        RadiusAttributeType.CallingStationId => "Calling-Station-Id",
        RadiusAttributeType.NasIdentifier => "NAS-Identifier",
        RadiusAttributeType.ProxyState => "Proxy-State",
        RadiusAttributeType.AcctStatusType => "Acct-Status-Type",
        RadiusAttributeType.AcctDelayTime => "Acct-Delay-Time",
        RadiusAttributeType.AcctInputOctets => "Acct-Input-Octets",
        RadiusAttributeType.AcctOutputOctets => "Acct-Output-Octets",
        RadiusAttributeType.AcctSessionId => "Acct-Session-Id",
        RadiusAttributeType.AcctAuthentic => "Acct-Authentic",
        RadiusAttributeType.AcctSessionTime => "Acct-Session-Time",
        RadiusAttributeType.AcctInputPackets => "Acct-Input-Packets",
        RadiusAttributeType.AcctOutputPackets => "Acct-Output-Packets",
        RadiusAttributeType.AcctTerminateCause => "Acct-Terminate-Cause",
        RadiusAttributeType.AcctMultiSessionId => "Acct-Multi-Session-Id",
        RadiusAttributeType.AcctLinkCount => "Acct-Link-Count",
        RadiusAttributeType.ChapChallenge => "CHAP-Challenge",
        RadiusAttributeType.NasPortType => "NAS-Port-Type",
        RadiusAttributeType.PortLimit => "Port-Limit",
        RadiusAttributeType.TunnelType => "Tunnel-Type",
        RadiusAttributeType.TunnelMediumType => "Tunnel-Medium-Type",
        RadiusAttributeType.TunnelPrivateGroupId => "Tunnel-Private-Group-Id",
        RadiusAttributeType.EapMessage => "EAP-Message",
        RadiusAttributeType.MessageAuthenticator => "Message-Authenticator",
        RadiusAttributeType.AcctInterimInterval => "Acct-Interim-Interval",
        RadiusAttributeType.NasPortId => "NAS-Port-Id",
        _ => $"Type-{type}",
    };

    /// <summary>Vendor-Type → 可读名称（当前仅覆盖 Microsoft/MS-CHAP 常用子类型）。</summary>
    private static string GetVendorTypeName(uint vendorId, byte vendorType)
    {
        if (vendorId != VendorSpecificAttribute.MicrosoftVendorId)
            return $"Vendor-Type-{vendorType}";

        return vendorType switch
        {
            MsChapVendorTypes.MsChapChallenge => "MS-CHAP-Challenge",
            MsChapVendorTypes.MsChap2Response => "MS-CHAP2-Response",
            MsChapVendorTypes.MsChapSuccess => "MS-CHAP2-Success",
            MsChapVendorTypes.MsMppeSendKey => "MS-MPPE-Send-Key",
            MsChapVendorTypes.MsMppeRecvKey => "MS-MPPE-Recv-Key",
            _ => $"Vendor-Type-{vendorType}",
        };
    }

    /// <summary>判断字节序列是否全部为可打印 ASCII（用于决定按字符串还是十六进制展示）。</summary>
    private static bool IsPrintableAscii(byte[] value)
    {
        foreach (byte b in value)
        {
            if (b < 0x20 || b > 0x7E)
                return false;
        }
        return true;
    }
}
