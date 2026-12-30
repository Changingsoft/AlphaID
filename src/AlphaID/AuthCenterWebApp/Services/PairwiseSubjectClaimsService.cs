using AlphaIdPlatform.Oidc;
using Duende.IdentityModel;
using Duende.IdentityServer.Extensions;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Validation;
using System.Security.Claims;

namespace AuthCenterWebApp.Services;

/// <summary>
/// 在签发 ID Token 与 Access Token 时，把启用了结对（盐非空）的客户端的 <c>sub</c> 替换为结对值。
/// </summary>
public class PairwiseSubjectClaimsService(
    IProfileService profileService,
    IPairwiseSubjectService pairwiseSubjectService,
    ILogger<DefaultClaimsService> logger)
    : DefaultClaimsService(profileService, logger)
{
    /// <inheritdoc />
    public override async Task<IEnumerable<Claim>> GetIdentityTokenClaimsAsync(ClaimsPrincipal subject,
        ResourceValidationResult resources,
        bool includeAllIdentityClaims,
        ValidatedRequest request)
    {
        IEnumerable<Claim> claims = await base.GetIdentityTokenClaimsAsync(subject, resources, includeAllIdentityClaims, request);
        return await ReplaceSubjectAsync(claims, subject, request?.Client);
    }

    /// <inheritdoc />
    public override async Task<IEnumerable<Claim>> GetAccessTokenClaimsAsync(ClaimsPrincipal subject,
        ResourceValidationResult resources,
        ValidatedRequest request)
    {
        IEnumerable<Claim> claims = await base.GetAccessTokenClaimsAsync(subject, resources, request);
        return await ReplaceSubjectAsync(claims, subject, request?.Client);
    }

    private async Task<IEnumerable<Claim>> ReplaceSubjectAsync(IEnumerable<Claim> claims,
        ClaimsPrincipal subject,
        Client? client)
    {
        if (client == null || string.IsNullOrWhiteSpace(client.PairWiseSubjectSalt))
            return claims;

        List<Claim> list = claims.ToList();
        Claim? subjectClaim = list.FirstOrDefault(c => c.Type == JwtClaimTypes.Subject);
        string? localSubjectId = subjectClaim?.Value;
        if (string.IsNullOrWhiteSpace(localSubjectId))
            localSubjectId = subject.GetSubjectId();
        if (string.IsNullOrWhiteSpace(localSubjectId))
            return claims;

        string pairwiseSubjectId = await pairwiseSubjectService.GetSubjectIdAsync(
            client.ClientId, client.PairWiseSubjectSalt, localSubjectId);

        list.RemoveAll(c => c.Type == JwtClaimTypes.Subject
                            || c.Type == ClaimTypes.NameIdentifier && c.Value == localSubjectId);
        list.Add(new Claim(JwtClaimTypes.Subject, pairwiseSubjectId, ClaimValueTypes.String, subjectClaim?.Issuer));
        return list;
    }
}
