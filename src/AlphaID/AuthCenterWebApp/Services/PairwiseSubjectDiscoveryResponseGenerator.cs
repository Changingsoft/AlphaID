using Duende.IdentityServer.Configuration;
using Duende.IdentityServer.ResponseHandling;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Stores;
using Duende.IdentityServer.Validation;

namespace AuthCenterWebApp.Services;

/// <summary>
/// 在发现文档中声明支持 <c>public</c> 与 <c>pairwise</c> 两种 subject 类型。
/// </summary>
/// <remarks>
/// Duende 7.4 的 <c>Discovery.CustomEntries</c> 不会覆盖内置的 <c>subject_types_supported</c>（仍只输出 public），
/// 因此改为覆盖 <see cref="IDiscoveryResponseGenerator"/> 并在基类结果上改写。
/// </remarks>
public class PairwiseSubjectDiscoveryResponseGenerator : DiscoveryResponseGenerator
{
    /// <summary>
    /// 构造函数。
    /// </summary>
    public PairwiseSubjectDiscoveryResponseGenerator(
        IOptions<IdentityServerOptions> options,
        IResourceStore resourceStore,
        IKeyMaterialService keys,
        ExtensionGrantValidator extensionGrants,
        ISecretsListParser secretParsers,
        IResourceOwnerPasswordValidator resourceOwnerValidator,
        ILogger<DiscoveryResponseGenerator> logger)
        : base(options.Value, resourceStore, keys, extensionGrants, secretParsers, resourceOwnerValidator, logger)
    {
    }

    /// <inheritdoc />
    public override async Task<Dictionary<string, object>> CreateDiscoveryDocumentAsync(string baseUrl, string issuerUri)
    {
        Dictionary<string, object> entries = await base.CreateDiscoveryDocumentAsync(baseUrl, issuerUri);
        entries["subject_types_supported"] = new[] { "public", "pairwise" };
        return entries;
    }
}
