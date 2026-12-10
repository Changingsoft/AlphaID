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

        // 复用公共解析，保证与 EAP-MSCHAPv2 内层解析一致（避免偏移漂移）。
        (byte[] peerChallenge, byte[] ntResponse) = MsChapV2.ParseResponse(response);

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

            // 单轮 MS-CHAPv2 认证成功后，同样派生 MS-MPPE 会话密钥（RFC 3079）并随 Access-Accept 下发。
            // WPA/WPA2-Enterprise 依赖这两个密钥（RFC 2548）生成 PMK；缺失会导致客户端在认证通过后
            // 仍无法完成 WPA 握手。PEAP 内层走 MskDerivation（RFC 5216 的 TLS MSK），本路径仅用于
            // 无外层隧道的纯 MS-CHAPv2 认证。
            (byte[] sendKey, byte[] recvKey) = MsChapV2.DeriveMppeKeys(ntPasswordHash, ntResponse);
            return RadiusAuthenticationResult.Success(msChapSuccess: success, mppeSendKey: sendKey, mppeRecvKey: recvKey);
        }

        return RadiusAuthenticationResult.Fail("MS-CHAPv2 认证失败");
    }
}
