namespace AlphaId.Radius.Accounting;

/// <summary>
/// 计费会话聚合状态。
/// </summary>
public enum RadiusSessionStatus : int
{
    /// <summary>在线：已收到 Start / Interim-Update，尚未收到 Stop。</summary>
    Online = 1,

    /// <summary>已结束：已收到 Stop。</summary>
    Closed = 2,

    /// <summary>失效：NAS 上报 Accounting-On/Off 或长时间无更新，被服务端判定离线。</summary>
    Stale = 3,
}
