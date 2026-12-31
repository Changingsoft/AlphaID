using AlphaIdPlatform.Oidc;
using Duende.IdentityModel;
using Duende.IdentityServer.Extensions;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.ResponseHandling;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Stores;
using Duende.IdentityServer.Validation;
using System.Security.Claims;

namespace AuthCenterWebApp.Services;

/// <summary>
/// 让 UserInfo 响应中的 <c>sub</c> 与 ID Token 保持一致（对启用了结对的客户端返回结对值）。
/// </summary>
public class PairwiseSubjectUserInfoResponseGenerator(
    IProfileService profileService,
    IResourceStore resourceStore,
    IPairwiseSubjectService pairwiseSubjectService,
    ILogger<UserInfoResponseGenerator> logger)
    : UserInfoResponseGenerator(profileService, resourceStore, logger)
{
    /// <inheritdoc />
    public override async Task<Dictionary<string, object>> ProcessAsync(UserInfoRequestValidationResult request)
    {
        Client? client = request.TokenValidationResult?.Client;
        if (client == null || string.IsNullOrWhiteSpace(client.PairWiseSubjectSalt))
            return await base.ProcessAsync(request);

        string? tokenSubjectId = request.Subject?.GetSubjectId();
        if (string.IsNullOrWhiteSpace(tokenSubjectId))
        {
            return await base.ProcessAsync(request);
        }

        // 反查本地主体：若请求主体来自会话（本地 ID），反查不到则按本地 ID 处理；
        // 若来自令牌声明（结对值），反查得到本地 ID，基类的 ProfileService 才能按 ID 找到用户。
        string? resolved = await pairwiseSubjectService.ResolveLocalSubjectIdAsync(client.ClientId, tokenSubjectId);
        string localSubjectId = resolved ?? tokenSubjectId;

        if (resolved != null && request.Subject != null)
        {
            // 用本地主体构造临时主体调用基类，仅用于获取用户声明；响应中的 sub 会在下面改回结对值。
            ClaimsPrincipal localPrincipal = CloneWithLocalSubject(request.Subject, resolved);
            UserInfoRequestValidationResult baseRequest = new()
            {
                TokenValidationResult = request.TokenValidationResult,
                Subject = localPrincipal,
            };
            Dictionary<string, object> localResult = await base.ProcessAsync(baseRequest);
            localResult[JwtClaimTypes.Subject] = await pairwiseSubjectService.GetSubjectIdAsync(
                client.ClientId, client.PairWiseSubjectSalt, localSubjectId);
            return localResult;
        }

        Dictionary<string, object> result = await base.ProcessAsync(request);
        result[JwtClaimTypes.Subject] = await pairwiseSubjectService.GetSubjectIdAsync(
            client.ClientId, client.PairWiseSubjectSalt, localSubjectId);
        return result;
    }

    private static ClaimsPrincipal CloneWithLocalSubject(ClaimsPrincipal source, string localSubjectId)
    {
        List<ClaimsIdentity> identities = [];
        foreach (ClaimsIdentity sourceIdentity in source.Identities)
        {
            ClaimsIdentity identity = new(sourceIdentity.Claims
                .Select(c => c.Type is JwtClaimTypes.Subject or ClaimTypes.NameIdentifier
                    ? new Claim(c.Type, localSubjectId, c.ValueType, c.Issuer, c.OriginalIssuer)
                    : c),
                sourceIdentity.AuthenticationType);
            identities.Add(identity);
        }
        return new ClaimsPrincipal(identities);
    }
}
