using AlphaId.Radius.Accounting;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// RADIUS 主体解析：把一次认证映射到 AlphaID 主体（<c>NaturalPerson.Id</c>），
/// 供配额判定与认证会话记录使用。
/// </summary>
/// <remarks>
/// 密码类认证（PAP / MS-CHAPv2 / PEAP）按用户名查询身份库；
/// MAB 按终端 MAC 查询设备表并由 <c>RadiusDevice.SubjectId</c> 得到归属人（未分配归属人时为 null）。
/// 该接口是 scoped 生命周期。
/// </remarks>
public interface IRadiusSubjectResolver
{
    /// <summary>
    /// 解析认证对应的归属主体。
    /// </summary>
    /// <param name="authMethod">认证方式。</param>
    /// <param name="userName">用户名（User-Name）。</param>
    /// <param name="callingStationId">主叫站标识（通常是终端 MAC）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>主体标识；无法识别时返回 null。</returns>
    Task<string?> ResolveAsync(
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        CancellationToken cancellationToken = default);
}
