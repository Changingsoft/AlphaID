namespace AlphaId.Radius.Quota;

/// <summary>
/// 配额超限执行记录的类型。
/// </summary>
public enum RadiusEnforcementKind : int
{
    /// <summary>主动断开在线会话（Disconnect-Request）：超限动作为拒绝 / 仅留认证页，或限速无法表达时。</summary>
    Disconnect = 1,

    /// <summary>在线变更加限速属性（CoA-Request）：超限动作为限速且 NAS 支持 CoA。</summary>
    CoaUpdate = 2,

    /// <summary>管理界面手动强制下线（Disconnect-Request）。</summary>
    ManualDisconnect = 3,
}
