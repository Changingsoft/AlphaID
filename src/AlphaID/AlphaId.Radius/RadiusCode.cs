namespace AlphaId.Radius;

/// <summary>
/// RADIUS 报文类型（RFC 2865 / RFC 2866 / RFC 5176）。
/// </summary>
public enum RadiusCode : byte
{
    /// <summary>访问请求（客户端 → 服务器）。</summary>
    AccessRequest = 1,

    /// <summary>访问接受（服务器 → 客户端）。</summary>
    AccessAccept = 2,

    /// <summary>访问拒绝（服务器 → 客户端）。</summary>
    AccessReject = 3,

    /// <summary>计费请求（客户端 → 服务器）。</summary>
    AccountingRequest = 4,

    /// <summary>计费响应（服务器 → 客户端）。</summary>
    AccountingResponse = 5,

    /// <summary>访问质询（服务器 → 客户端，用于 CHAP 等）。</summary>
    AccessChallenge = 11,

    /// <summary>断开请求（动态授权服务器 → NAS，RFC 5176 §3.1）。</summary>
    DisconnectRequest = 40,

    /// <summary>断开确认（NAS → 动态授权服务器，RFC 5176 §3.2）。</summary>
    DisconnectAck = 41,

    /// <summary>断开拒绝（NAS → 动态授权服务器，RFC 5176 §3.3）。</summary>
    DisconnectNak = 42,

    /// <summary>授权变更请求（动态授权服务器 → NAS，RFC 5176 §3.4）。</summary>
    CoaRequest = 43,

    /// <summary>授权变更确认（NAS → 动态授权服务器，RFC 5176 §3.5）。</summary>
    CoaAck = 44,

    /// <summary>授权变更拒绝（NAS → 动态授权服务器，RFC 5176 §3.6）。</summary>
    CoaNak = 45,
}
