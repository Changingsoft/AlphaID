using AlphaIdPlatform.Identity;
using AlphaIdPlatform.Oidc;
using Duende.IdentityModel;
using Duende.IdentityServer.AspNetIdentity;
using Duende.IdentityServer.Extensions;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;

namespace AuthCenterWebApp.Services;

/// <summary>
/// 包装 ASP.NET Identity 的 <see cref="ProfileService{TUser}"/>：当调用方（例如 UserInfo 校验/取声明）
/// 传入的主体 <c>sub</c> 是结对值时，先反查为本地主体标识再继续，避免按结对值找不到用户。
/// </summary>
public class PairwiseSubjectProfileService : IProfileService
{
    private readonly ProfileService<NaturalPerson> _inner;
    private readonly IPairwiseSubjectService _pairwiseSubjectService;

    /// <summary>
    /// 构造函数。
    /// </summary>
    /// <param name="userManager">用户管理器。</param>
    /// <param name="claimsPrincipalFactory">声明主体工厂。</param>
    /// <param name="pairwiseSubjectService">结对主体标识服务。</param>
    /// <param name="logger">日志。</param>
    public PairwiseSubjectProfileService(
        UserManager<NaturalPerson> userManager,
        IUserClaimsPrincipalFactory<NaturalPerson> claimsPrincipalFactory,
        IPairwiseSubjectService pairwiseSubjectService,
        ILogger<ProfileService<NaturalPerson>> logger)
    {
        _pairwiseSubjectService = pairwiseSubjectService;
        _inner = new ProfileService<NaturalPerson>(userManager, claimsPrincipalFactory, logger);
    }

    /// <inheritdoc />
    public async Task GetProfileDataAsync(ProfileDataRequestContext context)
    {
        if (context.Subject != null && context.Client != null)
            context.Subject = await ResolveLocalPrincipalAsync(context.Client, context.Subject);
        await _inner.GetProfileDataAsync(context);
    }

    /// <inheritdoc />
    public async Task IsActiveAsync(IsActiveContext context)
    {
        if (context.Subject != null && context.Client != null)
            context.Subject = await ResolveLocalPrincipalAsync(context.Client, context.Subject);
        await _inner.IsActiveAsync(context);
    }

    private async Task<ClaimsPrincipal> ResolveLocalPrincipalAsync(Client client, ClaimsPrincipal subject)
    {
        string? subjectId = subject.GetSubjectId();
        if (string.IsNullOrWhiteSpace(subjectId))
            return subject;

        string? localSubjectId = await _pairwiseSubjectService.ResolveLocalSubjectIdAsync(client.ClientId, subjectId);
        if (localSubjectId == null || localSubjectId == subjectId)
            return subject;

        return CloneWithSubject(subject, localSubjectId);
    }

    private static ClaimsPrincipal CloneWithSubject(ClaimsPrincipal source, string subjectId)
    {
        List<ClaimsIdentity> identities = source.Identities
            .Select(identity => new ClaimsIdentity(
                identity.Claims.Select(claim => claim.Type is JwtClaimTypes.Subject or ClaimTypes.NameIdentifier
                    ? new Claim(claim.Type, subjectId, claim.ValueType, claim.Issuer, claim.OriginalIssuer)
                    : claim),
                identity.AuthenticationType))
            .ToList();
        return new ClaimsPrincipal(identities);
    }
}
