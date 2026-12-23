using System.Net;

namespace AlphaId.Radius.CoA;

/// <summary>
/// 动态授权（RFC 5176）发送器：向 NAS 发送 Disconnect-Request / CoA-Request 并返回处理结果。
/// </summary>
public interface IRadiusDynamicAuthorizationSender
{
    /// <summary>
    /// 向 NAS 发送 Disconnect-Request，请求断开指定会话。
    /// </summary>
    /// <param name="client">NAS 客户端（需启用 <see cref="RadiusClient.SupportsCoA"/>）。</param>
    /// <param name="nasAddress">NAS 的 IP 地址。</param>
    /// <param name="userName">用户名。</param>
    /// <param name="acctSessionId">计费会话标识。</param>
    /// <param name="framedIpAddress">用户分配的 IP（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<RadiusCoAResult> SendDisconnectAsync(
        RadiusClient client,
        IPAddress nasAddress,
        string? userName,
        string? acctSessionId,
        IPAddress? framedIpAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 向 NAS 发送 CoA-Request，变更指定会话的授权属性（如限速 Filter-Id）。
    /// </summary>
    /// <param name="client">NAS 客户端（需启用 <see cref="RadiusClient.SupportsCoA"/>）。</param>
    /// <param name="nasAddress">NAS 的 IP 地址。</param>
    /// <param name="userName">用户名。</param>
    /// <param name="acctSessionId">计费会话标识。</param>
    /// <param name="framedIpAddress">用户分配的 IP（可选）。</param>
    /// <param name="attributes">要变更的授权属性。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<RadiusCoAResult> SendCoaAsync(
        RadiusClient client,
        IPAddress nasAddress,
        string? userName,
        string? acctSessionId,
        IPAddress? framedIpAddress,
        IReadOnlyList<RadiusAttribute> attributes,
        CancellationToken cancellationToken = default);
}
