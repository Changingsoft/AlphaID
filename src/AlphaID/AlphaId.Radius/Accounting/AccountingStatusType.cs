namespace AlphaId.Radius.Accounting;

/// <summary>
/// 计费状态类型（Acct-Status-Type，RFC 2866 §5.1）。
/// </summary>
public enum AccountingStatusType : int
{
    /// <summary>计费开始（Start）。</summary>
    Start = 1,

    /// <summary>计费结束（Stop）。</summary>
    Stop = 2,

    /// <summary>中间更新（Interim-Update）。</summary>
    InterimUpdate = 3,

    /// <summary>计费启用（Accounting-On，NAS 重启后通知服务器）。</summary>
    AccountingOn = 7,

    /// <summary>计费停用（Accounting-Off，NAS 关闭前通知服务器）。</summary>
    AccountingOff = 8,
}

/// <summary>
/// 计费终止原因（Acct-Terminate-Cause，RFC 2866 §5.10）。
/// </summary>
public enum AccountingTerminateCause : int
{
    /// <summary>用户请求（User Request）。</summary>
    UserRequest = 1,

    /// <summary>丢失载波（Lost Carrier）。</summary>
    LostCarrier = 2,

    /// <summary>丢失服务（Lost Service）。</summary>
    LostService = 3,

    /// <summary>空闲超时（Idle Timeout）。</summary>
    IdleTimeout = 4,

    /// <summary>会话超时（Session Timeout）。</summary>
    SessionTimeout = 5,

    /// <summary>管理员重置（Admin Reset）。</summary>
    AdminReset = 6,

    /// <summary>管理员重启（Admin Reboot）。</summary>
    AdminReboot = 7,

    /// <summary>端口错误（Port Error）。</summary>
    PortError = 8,

    /// <summary>NAS 错误（NAS Error）。</summary>
    NasError = 9,

    /// <summary>NAS 请求（NAS Request）。</summary>
    NasRequest = 10,

    /// <summary>NAS 重启（NAS Reboot）。</summary>
    NasReboot = 11,

    /// <summary>端口未协商（Port Unneeded）。</summary>
    PortUnneeded = 12,

    /// <summary>端口挂起（Port Preempted）。</summary>
    PortPreempted = 13,

    /// <summary>端口挂起（Port Suspended）。</summary>
    PortSuspended = 14,

    /// <summary>服务不可用（Service Unavailable）。</summary>
    ServiceUnavailable = 15,

    /// <summary>回调（Callback）。</summary>
    Callback = 16,

    /// <summary>用户错误（User Error）。</summary>
    UserError = 17,

    /// <summary>主机请求（Host Request）。</summary>
    HostRequest = 18,
}
