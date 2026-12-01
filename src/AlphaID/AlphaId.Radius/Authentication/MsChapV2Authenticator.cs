using IdSubjects;

namespace AlphaId.Radius.Authentication;

/// <summary>
/// MS-CHAPv2 认证主体。
/// </summary>
/// <remarks>
/// MS-CHAPv2 通过挑战-响应机制认证，无需传输明文密码。服务器用用户持久化的 NT 哈希
/// 重新计算期望响应并与客户端提交的响应比对。对于没有 NT 哈希的历史用户，认证直接失败。
/// </remarks>
public sealed class MsChapV2Authenticator(IPasswordAuthenticator passwordAuthenticator) : IRadiusAuthenticator
{
    public bool CanHandle(RadiusAuthenticationContext context)
        => !string.IsNullOrEmpty(context.UserName) && context.MsChap2Response != null;

    public async Task<RadiusAuthenticationResult> AuthenticateAsync(RadiusAuthenticationContext context, CancellationToken cancellationToken = default)
    {
        byte[] response = context.MsChap2Response!;
        if (response.Length != MsChapV2.ResponseLength)
            return RadiusAuthenticationResult.Fail("MS-CHAPv2 响应长度非法");

        // Ms-Chap2-Response 结构（50 字节）：
        //   [0]       Ident（与 Challenge 的 Ident 对应）
        //   [1]       Flags（固定 0）
        //   [2..17]   Peer-Challenge（16 字节）
        //   [18..25]  保留（8 字节，应为 0）
        //   [26..49]  NT-Response（24 字节）
        byte[] peerChallenge = response.AsSpan(2, MsChapV2.PeerChallengeLength).ToArray();
        byte[] ntResponse = response.AsSpan(26, 24).ToArray();

        if (context.MsChapChallenge is not { Length: MsChapV2.ChallengeLength })
            return RadiusAuthenticationResult.Fail("缺少 MS-CHAP 挑战");

        byte[] authenticatorChallenge = context.MsChapChallenge;

        // 获取用户持久化的 NT 哈希。
        string? ntHashHex = await passwordAuthenticator.GetNtHashAsync(context.UserName!, cancellationToken);
        if (ntHashHex == null)
            return RadiusAuthenticationResult.Fail("该账户未同步无线认证凭据，请重置密码后再试");

        byte[] ntPasswordHash = NtHash.Parse(ntHashHex);

        if (MsChapV2.VerifyResponse(ntResponse, authenticatorChallenge, peerChallenge, context.UserName!, ntPasswordHash))
        {
            // 生成 Ms-Chap-Success 载荷（42 字节 Authenticator Response）。
            byte[] success = MsChapV2.AuthenticatorResponse(ntPasswordHash, ntResponse, peerChallenge, authenticatorChallenge, context.UserName!);
            return RadiusAuthenticationResult.Success(msChapSuccess: success);
        }

        return RadiusAuthenticationResult.Fail("MS-CHAPv2 认证失败");
    }
}
