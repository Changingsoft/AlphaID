using AlphaId.Radius.Accounting;
using System.Net;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// RADIUS 认证日志存储抽象。每次真实执行认证（成功或失败）时写入一条记录。
/// </summary>
/// <remarks>
/// scoped 生命周期（最终依赖 DbContext）。实现见
/// <see cref="EfRadiusAuthLogStore"/>。重传命中响应缓存时不会重复执行认证，
/// 因而也不会重复写日志。
/// </remarks>
public interface IRadiusAuthLogStore
{
    /// <summary>
    /// 写入一条认证日志。
    /// </summary>
    /// <param name="authMethod">认证方式。</param>
    /// <param name="client">NAS 客户端。</param>
    /// <param name="sourceIp">请求来源 IP。</param>
    /// <param name="userName">用户名。</param>
    /// <param name="callingStationId">主叫站标识（MAC）。</param>
    /// <param name="succeeded">是否成功。</param>
    /// <param name="failureReason">失败原因（成功时为空）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task RecordAsync(
        RadiusAuthenticationMethod authMethod,
        AlphaId.Radius.RadiusClient client,
        IPAddress sourceIp,
        string? userName,
        string? callingStationId,
        bool succeeded,
        string? failureReason,
        CancellationToken cancellationToken = default);
}
