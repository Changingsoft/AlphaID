using System.Globalization;
using System.Text;

namespace AlphaId.Radius.Quota;

/// <summary>
/// 把配额判定结果翻译成 RADIUS 响应属性：Session-Timeout 兜底重认证、限速属性、仅留认证页属性。
/// </summary>
/// <remarks>
/// 所有属性按「客户端能力（<see cref="RadiusClient"/>）+ 策略参数（<see cref="RadiusQuotaPolicy"/>）」生成；
/// 客户端不支持或策略缺少必要参数时返回 null，由调用方降级为拒绝。
/// </remarks>
public static class RadiusQuotaAttributeBuilder
{
    /// <summary>Tunnel-Type 取值：VLAN（RFC 3580 §3.1）。</summary>
    public const int TunnelTypeVlan = 13;

    /// <summary>Tunnel-Medium-Type 取值：IEEE 802（RFC 3580 §3.2）。</summary>
    public const int TunnelMediumTypeIeee802 = 6;

    /// <summary>Tunnel 属性中 VLAN ID 的有效范围上限。</summary>
    public const int MaxVlanId = 4094;

    /// <summary>Cisco 的 IANA 企业编号（Vendor-Id = 9）。</summary>
    public const uint CiscoVendorId = 9;

    /// <summary>Cisco-AVPair 的 Vendor-Type。</summary>
    public const byte CiscoAvPairVendorType = 1;

    /// <summary>
    /// 构造 Session-Timeout 属性（RFC 2865 §5.27，4 字节大端秒数）：NAS 到点后断开会话并重新认证，
    /// 使不支持 CoA 的 NAS 也能在一个重认证周期内收敛到最新策略。
    /// </summary>
    public static RadiusAttribute BuildSessionTimeout(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        return new RadiusAttribute(RadiusAttributeType.SessionTimeout, UInt32Bytes((uint)seconds));
    }

    /// <summary>
    /// 构造限速属性；客户端不支持限速或策略缺少必要参数时返回 null。
    /// </summary>
    public static IReadOnlyList<RadiusAttribute>? BuildThrottleAttributes(RadiusClient client, RadiusQuotaPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(policy);

        return client.ThrottleMode switch
        {
            ThrottleMode.FilterId when !string.IsNullOrWhiteSpace(policy.ThrottleFilterId)
                => [new RadiusAttribute(RadiusAttributeType.FilterId, policy.ThrottleFilterId!)],
            _ => null,
        };
    }

    /// <summary>
    /// 构造「仅留认证页」属性；客户端不支持或策略缺少必要参数时返回 null。
    /// </summary>
    public static IReadOnlyList<RadiusAttribute>? BuildPortalAttributes(RadiusClient client, RadiusQuotaPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(policy);

        switch (client.PortalMode)
        {
            case PortalMode.FilterId when !string.IsNullOrWhiteSpace(policy.PortalFilterId):
                return [new RadiusAttribute(RadiusAttributeType.FilterId, policy.PortalFilterId!)];

            case PortalMode.DynamicVlan when policy.PortalVlanId is >= 1 and <= MaxVlanId:
                return
                [
                    new RadiusAttribute(RadiusAttributeType.TunnelType, UInt32Bytes(TunnelTypeVlan)),
                    new RadiusAttribute(RadiusAttributeType.TunnelMediumType, UInt32Bytes(TunnelMediumTypeIeee802)),
                    new RadiusAttribute(RadiusAttributeType.TunnelPrivateGroupId, policy.PortalVlanId.Value.ToString(CultureInfo.InvariantCulture)),
                ];

            case PortalMode.CiscoUrlRedirect when !string.IsNullOrWhiteSpace(policy.PortalUrl):
            {
                var attributes = new List<RadiusAttribute>
                {
                    BuildCiscoAvPair($"url-redirect={policy.PortalUrl}"),
                };
                if (!string.IsNullOrWhiteSpace(policy.PortalFilterId))
                    attributes.Add(BuildCiscoAvPair($"url-redirect-acl={policy.PortalFilterId}"));
                return attributes;
            }

            default:
                return null;
        }
    }

    private static RadiusAttribute BuildCiscoAvPair(string value)
        => VendorSpecificAttribute.Create(CiscoVendorId, CiscoAvPairVendorType, Encoding.UTF8.GetBytes(value)).ToRadiusAttribute();

    private static byte[] UInt32Bytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}
