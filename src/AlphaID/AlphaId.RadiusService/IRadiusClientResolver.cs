using AlphaId.Radius;
using System.Net;

namespace AlphaId.RadiusService;

/// <summary>
/// 根据 RADIUS 报文来源 IP 解析对应的 NAS 客户端（<see cref="RadiusClient"/>）。
/// </summary>
/// <remarks>
/// 抽象客户端解析逻辑，使 RADIUS 服务器核心逻辑与持久化（数据库）解耦，
/// 便于单元测试用内存实现替代，也便于未来切换到其他存储后端。
/// </remarks>
public interface IRadiusClientResolver
{
    /// <summary>
    /// 查找与指定来源 IP 匹配的、已启用的 NAS 客户端。
    /// </summary>
    /// <param name="remoteIp">RADIUS 报文来源 IP。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>匹配的客户端；若不存在则返回 null。</returns>
    Task<RadiusClient?> ResolveAsync(IPAddress remoteIp, CancellationToken cancellationToken = default);
}
