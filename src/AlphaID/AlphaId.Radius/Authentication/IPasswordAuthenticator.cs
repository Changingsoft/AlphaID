namespace AlphaId.Radius.Authentication;

/// <summary>
/// 账号密码验证服务。由承载服务（阶段 C）实现，负责调用 Alpha ID 的身份库验证用户名与密码。
/// </summary>
public interface IPasswordAuthenticator
{
    /// <summary>
    /// 验证用户名与密码。
    /// </summary>
    /// <param name="userName">用户名。</param>
    /// <param name="password">明文密码。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>验证结果。</returns>
    Task<PasswordVerificationResult> VerifyAsync(string userName, string password, CancellationToken cancellationToken = default);

    /// <summary>
    /// 获取指定用户名的 NT 哈希（十六进制字符串）。
    /// 用于 MS-CHAPv2 认证，无需明文密码即可完成挑战响应校验。
    /// </summary>
    /// <param name="userName">用户名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>NT 哈希十六进制字符串；若用户不存在或无 NT 哈希（历史用户），返回 null。</returns>
    Task<string?> GetNtHashAsync(string userName, CancellationToken cancellationToken = default);
}
