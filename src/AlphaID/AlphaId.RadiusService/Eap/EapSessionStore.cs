using AlphaId.Radius;
using System.Collections.Concurrent;

namespace AlphaId.RadiusService.Eap;

/// <summary>
/// EAP/PEAP 认证会话存储。维护跨多轮 UDP 请求的认证会话状态。
/// </summary>
/// <remarks>
/// EAP 认证是多轮交互：服务器在每轮 Access-Challenge 中下发一个 opaque 的 State 令牌，
/// 客户端在下一轮 Access-Request 中原样带回。本存储以 State 令牌为键管理会话，
/// 并支持过期清理，防止内存泄漏。
/// </remarks>
public sealed class EapSessionStore
{
    private readonly ConcurrentDictionary<string, EapSession> _sessions = new();
    private readonly TimeSpan _sessionTimeout;

    public EapSessionStore(TimeSpan? sessionTimeout = null)
    {
        _sessionTimeout = sessionTimeout ?? TimeSpan.FromMinutes(5);
    }

    /// <summary>
    /// 创建一个新会话，返回其 State 令牌。
    /// </summary>
    public string Create(EapSession session)
    {
        CleanupExpired();
        string state = Guid.NewGuid().ToString("N");
        session.State = state;
        session.LastActivity = DateTimeOffset.UtcNow;
        _sessions[state] = session;
        return state;
    }

    /// <summary>
    /// 按 State 令牌查找会话；不存在或已过期返回 null。
    /// </summary>
    public EapSession? Get(string? state)
    {
        if (state == null)
            return null;

        if (_sessions.TryGetValue(state, out EapSession? session))
        {
            session.LastActivity = DateTimeOffset.UtcNow;
            return session;
        }

        return null;
    }

    /// <summary>
    /// 移除并返回指定会话。
    /// </summary>
    public EapSession? Remove(string? state)
    {
        if (state == null)
            return null;

        _sessions.TryRemove(state, out EapSession? session);
        return session;
    }

    private void CleanupExpired()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var kv in _sessions)
        {
            if (now - kv.Value.LastActivity > _sessionTimeout)
                _sessions.TryRemove(kv.Key, out _);
        }
    }
}

/// <summary>
/// 表示一个进行中的 EAP/PEAP 认证会话。
/// </summary>
public sealed class EapSession
{
    /// <summary>State 令牌。</summary>
    public string State { get; set; } = string.Empty;

    /// <summary>用户名（EAP-Identity 或内层认证中获知）。</summary>
    public string? UserName { get; set; }

    /// <summary>主叫站标识（客户端 MAC）。</summary>
    public string? CallingStationId { get; set; }

    /// <summary>NAS 客户端共享密钥（响应报文认证器计算需要）。</summary>
    public string SharedSecret { get; set; } = string.Empty;

    /// <summary>PEAP 会话状态机。</summary>
    public AlphaId.Radius.Eap.PeapStateMachine StateMachine { get; set; } = null!;

    /// <summary>最近活动时间。</summary>
    public DateTimeOffset LastActivity { get; set; }
}
