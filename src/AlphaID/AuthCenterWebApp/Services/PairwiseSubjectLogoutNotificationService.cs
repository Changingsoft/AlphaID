using AlphaIdPlatform.Oidc;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Stores;

namespace AuthCenterWebApp.Services;

/// <summary>
/// 让 Back-channel Logout Token 中的 <c>sub</c> 与对应客户端令牌中的结对值一致。
/// </summary>
/// <remarks>
/// Duende 的 <see cref="LogoutNotificationService"/> 方法不可重写，这里以接口装饰器包一层：
/// 前通道通知原样委托，后通道请求逐个按客户端盐改写 <see cref="BackChannelLogoutRequest.SubjectId"/>。
/// </remarks>
public class PairwiseSubjectLogoutNotificationService : ILogoutNotificationService
{
    private readonly LogoutNotificationService _inner;
    private readonly IClientStore _clientStore;
    private readonly IPairwiseSubjectService _pairwiseSubjectService;

    /// <summary>
    /// 构造函数。
    /// </summary>
    /// <param name="clientStore">客户端存储。</param>
    /// <param name="issuerNameService">签发方名称服务。</param>
    /// <param name="pairwiseSubjectService">结对主体标识服务。</param>
    /// <param name="logger">日志。</param>
    public PairwiseSubjectLogoutNotificationService(
        IClientStore clientStore,
        IIssuerNameService issuerNameService,
        IPairwiseSubjectService pairwiseSubjectService,
        ILogger<LogoutNotificationService> logger)
    {
        _clientStore = clientStore;
        _pairwiseSubjectService = pairwiseSubjectService;
        _inner = new LogoutNotificationService(clientStore, issuerNameService, logger);
    }

    /// <inheritdoc />
    public Task<IEnumerable<string>> GetFrontChannelLogoutNotificationsUrlsAsync(LogoutNotificationContext context)
    {
        return _inner.GetFrontChannelLogoutNotificationsUrlsAsync(context);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<BackChannelLogoutRequest>> GetBackChannelLogoutNotificationsAsync(LogoutNotificationContext context)
    {
        List<BackChannelLogoutRequest> requests = (await _inner.GetBackChannelLogoutNotificationsAsync(context)).ToList();
        foreach (BackChannelLogoutRequest request in requests)
        {
            if (string.IsNullOrWhiteSpace(request.ClientId) || string.IsNullOrWhiteSpace(request.SubjectId))
                continue;

            Client? client = await _clientStore.FindClientByIdAsync(request.ClientId);
            if (client == null || string.IsNullOrWhiteSpace(client.PairWiseSubjectSalt))
                continue;

            request.SubjectId = await _pairwiseSubjectService.GetSubjectIdAsync(
                client.ClientId, client.PairWiseSubjectSalt, request.SubjectId);
        }
        return requests;
    }
}
