using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Quota;
using AlphaId.RadiusService.Quota;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net;
using System.Text;
// ReSharper disable StringLiteralTypo

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 验证 <see cref="EfRadiusQuotaEvaluator"/>：按主体策略与自然月上下行用量判定放行 / 拒绝，
/// 以及超限动作（Reject / Throttle / PortalOnly）的属性生成与降级。
/// </summary>
/// <remarks>
/// 使用 SQLite 内存库 + <c>EnsureCreated</c>，不依赖 SQL Server / LocalDB。
/// </remarks>
public sealed class EfRadiusQuotaEvaluatorTests
{
    private const string SubjectId = "person-1";

    private static (RadiusDbContext Context, SqliteConnection Connection) CreateContext()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<RadiusDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new RadiusDbContext(options);
        context.Database.EnsureCreated();
        return (context, connection);
    }

    private static EfRadiusQuotaEvaluator CreateEvaluator(RadiusDbContext context, int reauthIntervalSeconds = 120)
        => new(context, Options.Create(new RadiusServerOptions { ReauthIntervalSeconds = reauthIntervalSeconds }));

    private static string CurrentPeriodKey()
        => BillingPeriod.GetPeriodKey(DateTimeOffset.UtcNow, BillingPeriod.ResolveTimeZone("Asia/Shanghai"));

    private static byte[] UInt32Bytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static RadiusSession CreateSession(long inputOctets, long outputOctets, string? periodKey = null)
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [(byte)AccountingStatusType.Start]),
            new(RadiusAttributeType.AcctSessionId, "sess-" + Guid.NewGuid().ToString("N")),
            new(RadiusAttributeType.UserName, "alice"),
            new(RadiusAttributeType.AcctInputOctets, UInt32Bytes((uint)inputOctets)),
            new(RadiusAttributeType.AcctOutputOctets, UInt32Bytes((uint)outputOctets)),
        };
        var packet = new RadiusPacket(RadiusCode.AccountingRequest, 1, new byte[16], attributes);
        RadiusAccountingRequest request = RadiusAccountingRequest.Parse(packet);
        return new RadiusSession(0, request, IPAddress.Loopback, SubjectId, DateTimeOffset.UtcNow, periodKey ?? CurrentPeriodKey());
    }

    private static RadiusQuotaPolicy CreatePolicy(
        long? uplinkQuota = null,
        long? downlinkQuota = null,
        QuotaAction action = QuotaAction.Reject,
        bool enabled = true)
        => new(SubjectId)
        {
            Enabled = enabled,
            UplinkQuotaBytes = uplinkQuota,
            DownlinkQuotaBytes = downlinkQuota,
            Action = action,
        };

    private static uint ReadUInt32(RadiusAttribute attribute)
        => (uint)((attribute.Value[0] << 24) | (attribute.Value[1] << 16) | (attribute.Value[2] << 8) | attribute.Value[3]);

    [Fact]
    public async Task EvaluateAsync_NoPolicy_AllowsWithoutAttributes()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), SubjectId, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);
            Assert.Empty(outcome.Attributes);
            Assert.Null(outcome.ReplyMessage);
        }
    }

    [Fact]
    public async Task EvaluateAsync_NullSubject_AllowsWithoutAttributes()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), null, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);
            Assert.Empty(outcome.Attributes);
        }
    }

    [Fact]
    public async Task EvaluateAsync_DisabledPolicy_IsIgnored()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(CreatePolicy(uplinkQuota: 1, enabled: false));
            context.RadiusSessions.Add(CreateSession(1000, 1000));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), SubjectId, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);
            Assert.Empty(outcome.Attributes);
        }
    }

    [Fact]
    public async Task EvaluateAsync_UnderLimit_AllowsWithSessionTimeout()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(CreatePolicy(uplinkQuota: 1000, downlinkQuota: 2000));
            context.RadiusSessions.Add(CreateSession(999, 1999));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            RadiusQuotaOutcome outcome = await CreateEvaluator(context, reauthIntervalSeconds: 90)
                .EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), SubjectId, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);
            RadiusAttribute timeout = Assert.Single(outcome.Attributes, a => a.Type == RadiusAttributeType.SessionTimeout);
            Assert.Equal(90u, ReadUInt32(timeout));
        }
    }

    [Fact]
    public async Task EvaluateAsync_UplinkReachesQuota_Rejects()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(CreatePolicy(uplinkQuota: 1000, downlinkQuota: 100000));
            context.RadiusSessions.Add(CreateSession(600, 10));
            context.RadiusSessions.Add(CreateSession(400, 10));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), SubjectId, TestContext.Current.CancellationToken);

            Assert.False(outcome.Allowed);
            Assert.Equal(EfRadiusQuotaEvaluator.QuotaExceededMessage, outcome.ReplyMessage);
            Assert.Empty(outcome.Attributes);
        }
    }

    [Fact]
    public async Task EvaluateAsync_DownlinkReachesQuota_Rejects()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(CreatePolicy(uplinkQuota: 100000, downlinkQuota: 500));
            context.RadiusSessions.Add(CreateSession(10, 500));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), SubjectId, TestContext.Current.CancellationToken);

            Assert.False(outcome.Allowed);
        }
    }

    [Fact]
    public async Task EvaluateAsync_UsageFromPreviousPeriod_IsNotCounted()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(CreatePolicy(uplinkQuota: 100, downlinkQuota: 100));
            context.RadiusSessions.Add(CreateSession(100000, 100000, periodKey: "202001"));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), SubjectId, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);
            Assert.Contains(outcome.Attributes, a => a.Type == RadiusAttributeType.SessionTimeout);
        }
    }

    [Fact]
    public async Task EvaluateAsync_Throttle_WithFilterIdCapableClient_AllowsWithFilterIdAndTimeout()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusQuotaPolicy policy = CreatePolicy(uplinkQuota: 100, action: QuotaAction.Throttle);
            policy.ThrottleFilterId = "quota-throttle";
            context.RadiusQuotaPolicies.Add(policy);
            context.RadiusSessions.Add(CreateSession(100, 0));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var client = new RadiusClient("nas", "127.0.0.1", "s") { ThrottleMode = ThrottleMode.FilterId };
            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(client, SubjectId, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);
            RadiusAttribute filterId = Assert.Single(outcome.Attributes, a => a.Type == RadiusAttributeType.FilterId);
            Assert.Equal("quota-throttle", filterId.GetString());
            Assert.Contains(outcome.Attributes, a => a.Type == RadiusAttributeType.SessionTimeout);
        }
    }

    [Fact]
    public async Task EvaluateAsync_Throttle_WithUnsupportedClient_DegradesToReject()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusQuotaPolicy policy = CreatePolicy(uplinkQuota: 100, action: QuotaAction.Throttle);
            policy.ThrottleFilterId = "quota-throttle";
            context.RadiusQuotaPolicies.Add(policy);
            context.RadiusSessions.Add(CreateSession(100, 0));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), SubjectId, TestContext.Current.CancellationToken);

            Assert.False(outcome.Allowed);
            Assert.Equal(EfRadiusQuotaEvaluator.QuotaExceededMessage, outcome.ReplyMessage);
        }
    }

    [Fact]
    public async Task EvaluateAsync_Throttle_WithoutFilterId_DegradesToReject()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(CreatePolicy(uplinkQuota: 100, action: QuotaAction.Throttle));
            context.RadiusSessions.Add(CreateSession(100, 0));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var client = new RadiusClient("nas", "127.0.0.1", "s") { ThrottleMode = ThrottleMode.FilterId };
            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(client, SubjectId, TestContext.Current.CancellationToken);

            Assert.False(outcome.Allowed);
        }
    }

    [Fact]
    public async Task EvaluateAsync_PortalOnly_DynamicVlanClient_AllowsWithTunnelAttributes()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusQuotaPolicy policy = CreatePolicy(downlinkQuota: 200, action: QuotaAction.PortalOnly);
            policy.PortalVlanId = 100;
            context.RadiusQuotaPolicies.Add(policy);
            context.RadiusSessions.Add(CreateSession(0, 200));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var client = new RadiusClient("nas", "127.0.0.1", "s") { PortalMode = PortalMode.DynamicVlan };
            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(client, SubjectId, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);
            Assert.Equal(13u, ReadUInt32(Assert.Single(outcome.Attributes, a => a.Type == RadiusAttributeType.TunnelType)));
            Assert.Equal(6u, ReadUInt32(Assert.Single(outcome.Attributes, a => a.Type == RadiusAttributeType.TunnelMediumType)));
            Assert.Equal("100", Assert.Single(outcome.Attributes, a => a.Type == RadiusAttributeType.TunnelPrivateGroupId).GetString());
            Assert.Contains(outcome.Attributes, a => a.Type == RadiusAttributeType.SessionTimeout);
        }
    }

    [Fact]
    public async Task EvaluateAsync_PortalOnly_CiscoUrlRedirectClient_AllowsWithCiscoAvPairs()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusQuotaPolicy policy = CreatePolicy(downlinkQuota: 200, action: QuotaAction.PortalOnly);
            policy.PortalUrl = "https://portal.example.com";
            policy.PortalFilterId = "portal-acl";
            context.RadiusQuotaPolicies.Add(policy);
            context.RadiusSessions.Add(CreateSession(0, 200));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var client = new RadiusClient("nas", "127.0.0.1", "s") { PortalMode = PortalMode.CiscoUrlRedirect };
            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(client, SubjectId, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);

            List<string> avPairs = outcome.Attributes
                .Where(a => a.Type == RadiusAttributeType.VendorSpecific)
                .Select(a => VendorSpecificAttribute.Parse(a.Value))
                .Where(v => v.VendorId == RadiusQuotaAttributeBuilder.CiscoVendorId)
                .Select(v => Encoding.UTF8.GetString(v.Get(RadiusQuotaAttributeBuilder.CiscoAvPairVendorType) ?? []))
                .ToList();

            Assert.Contains("url-redirect=https://portal.example.com", avPairs);
            Assert.Contains("url-redirect-acl=portal-acl", avPairs);
        }
    }

    [Fact]
    public async Task EvaluateAsync_PortalOnly_MissingParameters_DegradesToReject()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(CreatePolicy(downlinkQuota: 200, action: QuotaAction.PortalOnly));
            context.RadiusSessions.Add(CreateSession(0, 200));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            // DynamicVlan 模式但策略没配 VLAN ID → 无法表达，降级为拒绝。
            var client = new RadiusClient("nas", "127.0.0.1", "s") { PortalMode = PortalMode.DynamicVlan };
            RadiusQuotaOutcome outcome = await CreateEvaluator(context).EvaluateAsync(client, SubjectId, TestContext.Current.CancellationToken);

            Assert.False(outcome.Allowed);
            Assert.Equal(EfRadiusQuotaEvaluator.QuotaExceededMessage, outcome.ReplyMessage);
        }
    }

    [Fact]
    public async Task EvaluateAsync_ReauthIntervalZero_DoesNotEmitSessionTimeout()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(CreatePolicy(uplinkQuota: 1000));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            RadiusQuotaOutcome outcome = await CreateEvaluator(context, reauthIntervalSeconds: 0)
                .EvaluateAsync(new RadiusClient("nas", "127.0.0.1", "s"), SubjectId, TestContext.Current.CancellationToken);

            Assert.True(outcome.Allowed);
            Assert.DoesNotContain(outcome.Attributes, a => a.Type == RadiusAttributeType.SessionTimeout);
        }
    }
}
