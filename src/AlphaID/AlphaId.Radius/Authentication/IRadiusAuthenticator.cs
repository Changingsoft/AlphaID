namespace AlphaId.Radius.Authentication;

/// <summary>
/// RADIUS 认证主体的抽象。每个实现负责一种认证方式（PAP、MS-CHAPv2、MAB 等）。
/// </summary>
/// <remarks>
/// 该抽象为「账号密码认证」与「MAC 地址设备认证（MAB）」等不同认证主体提供了统一的扩展点。
/// 认证服务根据 Access-Request 的内容选择合适的认证主体进行认证。
/// </remarks>
public interface IRadiusAuthenticator
{
    /// <summary>
    /// 判断该认证主体是否能够处理指定的认证上下文。
    /// </summary>
    /// <param name="context">认证上下文。</param>
    /// <returns>能够处理则返回 true。</returns>
    bool CanHandle(RadiusAuthenticationContext context);

    /// <summary>
    /// 执行认证。
    /// </summary>
    /// <param name="context">认证上下文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>认证结果。</returns>
    Task<RadiusAuthenticationResult> AuthenticateAsync(RadiusAuthenticationContext context, CancellationToken cancellationToken = default);
}
