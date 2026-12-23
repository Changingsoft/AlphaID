using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.RegularExpressions;

namespace AdminWebApp.Tests;

/// <summary>
/// 守卫测试：管理中心首页显示 RADIUS 在线用户数与在线设备数。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class HomeRadiusOnlineStatsTest(AdminWebAppFactory factory)
{
    private static readonly Regex OnlineUsersPattern = new(
        "在线用户数</div>\\s*<div class=\"h1 mb-0\">(\\d+)</div>", RegexOptions.Compiled);

    private static readonly Regex OnlineDevicesPattern = new(
        "在线设备数</div>\\s*<div class=\"h1 mb-0\">(\\d+)</div>", RegexOptions.Compiled);

    [Fact]
    public async Task HomePage_ShowsOnlineUsersAndDevicesDistinctCounts()
    {
        string userA = $"stats-a-{Guid.NewGuid():N}";
        string userB = $"stats-b-{Guid.NewGuid():N}";
        string userC = $"stats-c-{Guid.NewGuid():N}";
        string sharedMac = UniqueMac();
        List<long> insertedIds = [];

        try
        {
            (int beforeUsers, int beforeDevices) = await CountOnlineAsync();

            using (IServiceScope scope = factory.Services.CreateScope())
            {
                RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                string periodKey = BillingPeriod.GetPeriodKey(now, BillingPeriod.ResolveTimeZone(null));

                // 在线会话：userA 两台设备（其中一台与 userB 共用 MAC）；userB 同一设备两条会话 + 另一台设备；
                // 已结束会话：userC 一台设备（不计入在线）。
                (string User, string Mac, bool Online)[] rows =
                [
                    (userA, UniqueMac(), true),
                    (userA, sharedMac, true),
                    (userB, sharedMac, true),
                    (userB, sharedMac, true),
                    (userB, UniqueMac(), true),
                    (userC, UniqueMac(), false),
                ];

                foreach ((string user, string mac, bool online) in rows)
                {
                    var attributes = new List<RadiusAttribute>
                    {
                        new(RadiusAttributeType.AcctStatusType, [(byte)(online ? AccountingStatusType.Start : AccountingStatusType.Stop)]),
                        new(RadiusAttributeType.AcctSessionId, "home-" + Guid.NewGuid().ToString("N")[..12]),
                        new(RadiusAttributeType.UserName, user),
                        new(RadiusAttributeType.CallingStationId, mac),
                    };
                    RadiusAccountingRequest request = RadiusAccountingRequest.Parse(
                        new RadiusPacket(RadiusCode.AccountingRequest, 1, new byte[16], attributes));
                    db.RadiusSessions.Add(new RadiusSession(0, request, IPAddress.Parse("10.200.8.189"), user, now, periodKey));
                }

                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
                insertedIds = await db.RadiusSessions
                    .Where(s => s.UserName != null && s.UserName.StartsWith("stats-"))
                    .Select(s => s.Id)
                    .ToListAsync(TestContext.Current.CancellationToken);
            }

            (int expectedUsers, int expectedDevices) = await CountOnlineAsync();
            Assert.Equal(beforeUsers + 2, expectedUsers);
            Assert.Equal(beforeDevices + 3, expectedDevices);

            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
            });
            string html = await client.GetStringAsync("/", TestContext.Current.CancellationToken);
            string decoded = WebUtility.HtmlDecode(html);

            Match users = OnlineUsersPattern.Match(decoded);
            Match devices = OnlineDevicesPattern.Match(decoded);
            Assert.True(users.Success, "首页未渲染在线用户数卡片。");
            Assert.True(devices.Success, "首页未渲染在线设备数卡片。");
            Assert.Equal(expectedUsers, int.Parse(users.Groups[1].Value));
            Assert.Equal(expectedDevices, int.Parse(devices.Groups[1].Value));
        }
        finally
        {
            using IServiceScope scope = factory.Services.CreateScope();
            RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
            List<RadiusSession> created = await db.RadiusSessions
                .Where(s => insertedIds.Contains(s.Id))
                .ToListAsync(TestContext.Current.CancellationToken);
            if (created.Count > 0)
            {
                db.RadiusSessions.RemoveRange(created);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }
        }
    }

    private static string UniqueMac()
    {
        byte[] bytes = Guid.NewGuid().ToByteArray();
        return string.Join("-", bytes.Take(6).Select(b => b.ToString("X2")));
    }

    private async Task<(int Users, int Devices)> CountOnlineAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
        var online = await db.RadiusSessions
            .AsNoTracking()
            .Where(s => s.Status == RadiusSessionStatus.Online)
            .Select(s => new { s.Id, s.SubjectId, s.UserName, s.CallingStationId })
            .ToListAsync(TestContext.Current.CancellationToken);
        int users = online
            .Select(s => string.IsNullOrWhiteSpace(s.SubjectId) ? s.UserName : s.SubjectId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .Count();
        int devices = online
            .Select(s => MacAuthenticator.TryNormalizeMac(s.CallingStationId, out string mac) ? mac : $"session:{s.Id}")
            .Distinct(StringComparer.Ordinal)
            .Count();
        return (users, devices);
    }
}
