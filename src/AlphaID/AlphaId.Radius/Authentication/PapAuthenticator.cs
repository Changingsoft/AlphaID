namespace AlphaId.Radius.Authentication;

/// <summary>
/// PAP（Password Authentication Protocol）认证主体。
/// </summary>
/// <remarks>
/// PAP 下密码经共享密钥加密后以明文形式传输，认证时调用账号密码验证服务实时校验。
/// </remarks>
public sealed class PapAuthenticator(IPasswordAuthenticator passwordAuthenticator) : IRadiusAuthenticator
{
    public bool CanHandle(RadiusAuthenticationContext context)
        => !string.IsNullOrEmpty(context.UserName) && context.Password != null;

    public async Task<RadiusAuthenticationResult> AuthenticateAsync(RadiusAuthenticationContext context, CancellationToken cancellationToken = default)
    {
        PasswordVerificationResult result = await passwordAuthenticator.VerifyAsync(context.UserName!, context.Password!, cancellationToken);
        return result.Success
            ? RadiusAuthenticationResult.Success()
            : RadiusAuthenticationResult.Fail(result.Reason ?? "认证失败");
    }
}
