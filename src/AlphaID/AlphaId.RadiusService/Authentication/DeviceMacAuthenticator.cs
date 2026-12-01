using AlphaId.EntityFramework;
using AlphaId.Radius.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AlphaId.RadiusService.Authentication;

/// <summary>
/// 基于 RADIUS 设备表的 MAB（MAC Authentication Bypass）认证服务。
/// 查询 <see cref="RadiusDbContext.RadiusDevices"/> 判断设备是否允许按 MAC 接入。
/// </summary>
public class DeviceMacAuthenticator(
    RadiusDbContext dbContext,
    ILogger<DeviceMacAuthenticator> logger) : IMacAuthenticator
{
    public async Task<bool> IsAllowedAsync(string macAddress, CancellationToken cancellationToken = default)
    {
        string normalized = MacAuthenticator.NormalizeMac(macAddress);
        var device = await dbContext.RadiusDevices
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.MacAddress == normalized && d.Enabled, cancellationToken);

        if (device == null)
            logger.LogWarning("MAB 认证拒绝：MAC {MacAddress} 未授权或已禁用", normalized);

        return device != null;
    }
}
