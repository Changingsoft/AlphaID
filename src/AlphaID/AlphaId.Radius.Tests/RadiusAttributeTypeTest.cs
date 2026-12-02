using AlphaId.Radius;
using Xunit;

namespace AlphaId.Radius.Tests;

/// <summary>
/// 校验 RADIUS 属性类型常量的编号与 RFC 权威字典一致，防止误改。
/// 编号来源：RFC 2865 / RFC 2866 / RFC 2868 / RFC 2869 / RFC 3579（已多方核对）。
/// </summary>
public sealed class RadiusAttributeTypeTest
{
    // ── RFC 2865 基础属性 ──
    [Theory]
    [InlineData(1, RadiusAttributeType.UserName)]
    [InlineData(2, RadiusAttributeType.UserPassword)]
    [InlineData(3, RadiusAttributeType.ChapPassword)]
    [InlineData(4, RadiusAttributeType.NasIpAddress)]
    [InlineData(5, RadiusAttributeType.NasPort)]
    [InlineData(6, RadiusAttributeType.ServiceType)]
    [InlineData(7, RadiusAttributeType.FramedProtocol)]
    [InlineData(8, RadiusAttributeType.FramedIpAddress)]
    [InlineData(9, RadiusAttributeType.FramedIpNetmask)]
    [InlineData(10, RadiusAttributeType.FramedRouting)]
    [InlineData(11, RadiusAttributeType.FilterId)]
    [InlineData(12, RadiusAttributeType.FramedMtu)]
    [InlineData(13, RadiusAttributeType.FramedCompression)]
    [InlineData(14, RadiusAttributeType.LoginIpHost)]
    [InlineData(15, RadiusAttributeType.LoginService)]
    [InlineData(18, RadiusAttributeType.ReplyMessage)]
    [InlineData(24, RadiusAttributeType.State)]
    [InlineData(25, RadiusAttributeType.Class)]
    [InlineData(26, RadiusAttributeType.VendorSpecific)]
    [InlineData(27, RadiusAttributeType.SessionTimeout)]
    [InlineData(28, RadiusAttributeType.IdleTimeout)]
    [InlineData(29, RadiusAttributeType.TerminationAction)]
    [InlineData(30, RadiusAttributeType.CalledStationId)]
    [InlineData(31, RadiusAttributeType.CallingStationId)]
    [InlineData(32, RadiusAttributeType.NasIdentifier)]
    [InlineData(60, RadiusAttributeType.ChapChallenge)]
    [InlineData(61, RadiusAttributeType.NasPortType)]
    [InlineData(62, RadiusAttributeType.PortLimit)]
    public void Rfc2865_AttributeNumbers_AreCorrect(byte expected, byte actual)
        => Assert.Equal(expected, actual);

    // ── RFC 2866 计费属性 ──
    [Theory]
    [InlineData(40, RadiusAttributeType.AcctStatusType)]
    [InlineData(41, RadiusAttributeType.AcctDelayTime)]
    [InlineData(42, RadiusAttributeType.AcctInputOctets)]
    [InlineData(43, RadiusAttributeType.AcctOutputOctets)]
    [InlineData(44, RadiusAttributeType.AcctSessionId)]
    [InlineData(45, RadiusAttributeType.AcctAuthentic)]
    [InlineData(46, RadiusAttributeType.AcctSessionTime)]
    [InlineData(47, RadiusAttributeType.AcctInputPackets)]
    [InlineData(48, RadiusAttributeType.AcctOutputPackets)]
    [InlineData(49, RadiusAttributeType.AcctTerminateCause)]
    [InlineData(50, RadiusAttributeType.AcctMultiSessionId)]
    [InlineData(51, RadiusAttributeType.AcctLinkCount)]
    public void Rfc2866_AccountingNumbers_AreCorrect(byte expected, byte actual)
        => Assert.Equal(expected, actual);

    // ── RFC 2868 隧道属性 ──
    [Theory]
    [InlineData(64, RadiusAttributeType.TunnelType)]
    [InlineData(65, RadiusAttributeType.TunnelMediumType)]
    [InlineData(81, RadiusAttributeType.TunnelPrivateGroupId)]
    public void Rfc2868_TunnelNumbers_AreCorrect(byte expected, byte actual)
        => Assert.Equal(expected, actual);

    // ── RFC 2869 / RFC 3579 扩展属性 ──
    [Theory]
    [InlineData(79, RadiusAttributeType.EapMessage)]
    [InlineData(80, RadiusAttributeType.MessageAuthenticator)]
    [InlineData(85, RadiusAttributeType.AcctInterimInterval)]
    [InlineData(87, RadiusAttributeType.NasPortId)]
    public void Rfc2869_ExtensionNumbers_AreCorrect(byte expected, byte actual)
        => Assert.Equal(expected, actual);

    // ── RFC 2548 Microsoft VSA vendor-type ──
    [Theory]
    [InlineData(11, MsChapVendorTypes.MsChapChallenge)]
    [InlineData(25, MsChapVendorTypes.MsChap2Response)]
    [InlineData(26, MsChapVendorTypes.MsChapSuccess)]
    [InlineData(16, MsChapVendorTypes.MsMppeSendKey)]
    [InlineData(17, MsChapVendorTypes.MsMppeRecvKey)]
    public void Rfc2548_MsChapVendorTypes_AreCorrect(byte expected, byte actual)
        => Assert.Equal(expected, actual);
}
