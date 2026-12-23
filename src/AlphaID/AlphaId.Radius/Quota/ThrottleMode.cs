namespace AlphaId.Radius.Quota;

/// <summary>
/// NAS 侧「限速」能力的表达方式（配置在 <see cref="RadiusClient"/> 上）。
/// </summary>
public enum ThrottleMode : int
{
    /// <summary>不支持限速：超限后降级为拒绝。</summary>
    None = 0,

    /// <summary>通过标准 Filter-Id 属性引用 NAS 上预置的限速策略（策略中配置 Filter-Id 名称）。</summary>
    FilterId = 1,
}
