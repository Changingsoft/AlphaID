namespace AlphaId.Radius.Authentication;

/// <summary>
/// 网络设备（MAB，MAC Authentication Bypass）凭据服务。
/// 由承载服务（阶段 C）实现，负责查询设备（如网络打印机）是否允许按 MAC 地址接入。
/// </summary>
public interface IMacAuthenticator
{
    /// <summary>
    /// 判断指定 MAC 地址的设备是否允许接入。
    /// </summary>
    /// <param name="macAddress">MAC 地址（已归一化，如 <c>aabbccddeeff</c> 或 <c>AA:BB:CC:DD:EE:FF</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>允许接入返回 true。</returns>
    Task<bool> IsAllowedAsync(string macAddress, CancellationToken cancellationToken = default);
}
