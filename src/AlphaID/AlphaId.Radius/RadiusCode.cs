namespace AlphaId.Radius;

/// <summary>
/// RADIUS 报文类型（RFC 2865 / RFC 2866）。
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
}
