using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Quota;
using AlphaId.RadiusService.Accounting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net;
// ReSharper disable StringLiteralTypo

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 验证 <see cref="EfRadiusAuthSessionStore"/> 的并发终端准入：
/// 上限判定、同一 MAC 重认证放行、在线会话占用、绑定预留不重复计数、过期预留与失效会话不占名额。
/// </summary>
public sealed class EfRadiusAuthSessionStoreTests
{
    private const string SubjectId = "person-1";
    private const string SharedSecret = "testing123";
    private const string Mac1 = "AA-BB-CC-DD-EE-01";
    private const string Mac2 = "AA-BB-CC-DD-EE-02";
    private const string Mac3 = "AA-BB-CC-DD-EE-03";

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

    private static EfRadiusAuthSessionStore CreateStore(RadiusDbContext context)
        => new(context, Options.Create(new RadiusServerOptions()));

    private static RadiusClient CreateClient() => new("nas", "127.0.0.1", SharedSecret);

    private static string CurrentPeriodKey()
        => BillingPeriod.GetPeriodKey(DateTimeOffset.UtcNow, BillingPeriod.ResolveTimeZone("Asia/Shanghai"));

    private static byte[] UInt32Bytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static RadiusSession CreateOnlineSession(int clientId, string callingStationId, string? sessionClass = null)
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [(byte)AccountingStatusType.Start]),
            new(RadiusAttributeType.AcctSessionId, "sess-" + Guid.NewGuid().ToString("N")[..8]),
            new(RadiusAttributeType.UserName, "alice"),
            new(RadiusAttributeType.CallingStationId, callingStationId),
            new(RadiusAttributeType.AcctInputOctets, UInt32Bytes(10)),
        };
        if (sessionClass != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.Class, sessionClass));

        RadiusAccountingRequest request = RadiusAccountingRequest.Parse(
            new RadiusPacket(RadiusCode.AccountingRequest, 1, new byte[16], attributes));
        return new RadiusSession(clientId, request, IPAddress.Parse("10.0.0.1"), SubjectId, DateTimeOffset.UtcNow, CurrentPeriodKey());
    }

    [Fact]
    public async Task AdmitAsync_WithoutPolicy_CreatesAuthSessionWithReservationExpiry()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            EfRadiusAuthSessionStore store = CreateStore(context);
            RadiusAuthAdmission admission = await store.AdmitAsync(
                CreateClient(), RadiusAuthenticationMethod.Pap, "alice", Mac1, SubjectId, TestContext.Current.CancellationToken);

            Assert.True(admission.Allowed);
            Assert.NotNull(admission.AuthClass);
            Assert.StartsWith("auth-", admission.AuthClass);
            Assert.Equal(37, admission.AuthClass!.Length);

            RadiusAuthSession saved = await context.RadiusAuthSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(admission.AuthClass, saved.AuthClass);
            Assert.Equal(SubjectId, saved.SubjectId);
            Assert.Equal("aabbccddee01", saved.CallingStationId);
            Assert.NotNull(saved.ReservationExpiresAt);
            Assert.True(saved.ReservationExpiresAt > DateTime.UtcNow);
        }
    }

    [Fact]
    public async Task AdmitAsync_WithMaxTerminals_RejectsNewTerminal_AndAllowsSameMacReauth()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { MaxConcurrentTerminals = 1 });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            EfRadiusAuthSessionStore store = CreateStore(context);
            RadiusClient client = CreateClient();

            RadiusAuthAdmission first = await store.AdmitAsync(client, RadiusAuthenticationMethod.Pap, "alice", Mac1, SubjectId, TestContext.Current.CancellationToken);
            Assert.True(first.Allowed);

            RadiusAuthAdmission second = await store.AdmitAsync(client, RadiusAuthenticationMethod.Pap, "alice", Mac2, SubjectId, TestContext.Current.CancellationToken);
            Assert.False(second.Allowed);
            Assert.Null(second.AuthClass);
            Assert.Contains("1", second.RejectMessage);

            // 同一 MAC 重新认证视为替换自身，不占新名额。
            RadiusAuthAdmission reauth = await store.AdmitAsync(client, RadiusAuthenticationMethod.Pap, "alice", Mac1, SubjectId, TestContext.Current.CancellationToken);
            Assert.True(reauth.Allowed);
            Assert.NotNull(reauth.AuthClass);
        }
    }

    [Fact]
    public async Task AdmitAsync_CountsOnlineSessions_AndDoesNotDoubleCountBoundReservation()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { MaxConcurrentTerminals = 1 });
            context.RadiusSessions.Add(CreateOnlineSession(0, Mac1, sessionClass: "auth-bound"));
            context.RadiusAuthSessions.Add(new RadiusAuthSession(
                "auth-bound", 0, RadiusAuthenticationMethod.Pap, "alice", "aabbccddee01", SubjectId,
                DateTimeOffset.UtcNow, DateTime.UtcNow.AddSeconds(60)));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            EfRadiusAuthSessionStore store = CreateStore(context);
            RadiusClient client = CreateClient();

            // 在线会话已占用唯一名额（其绑定预留不重复计数）：新终端被拒。
            RadiusAuthAdmission newTerminal = await store.AdmitAsync(client, RadiusAuthenticationMethod.Pap, "alice", Mac2, SubjectId, TestContext.Current.CancellationToken);
            Assert.False(newTerminal.Allowed);

            // 已在线的同一 MAC 重新认证放行。
            RadiusAuthAdmission sameTerminal = await store.AdmitAsync(client, RadiusAuthenticationMethod.Pap, "alice", Mac1, SubjectId, TestContext.Current.CancellationToken);
            Assert.True(sameTerminal.Allowed);
        }
    }

    [Fact]
    public async Task AdmitAsync_IgnoresStaleOnlineSessionsAndExpiredReservations()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { MaxConcurrentTerminals = 1 });
            RadiusSession staleSession = CreateOnlineSession(0, Mac1);
            context.RadiusSessions.Add(staleSession);
            context.RadiusAuthSessions.Add(new RadiusAuthSession(
                "auth-expired", 0, RadiusAuthenticationMethod.Pap, "alice", "aabbccddee02", SubjectId,
                DateTimeOffset.UtcNow.AddMinutes(-10), DateTime.UtcNow.AddMinutes(-5)));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            // 把在线会话的最后更新时间改到很久以前（超过 Stale 阈值，巡检尚未清理）。
            DateTimeOffset old = DateTimeOffset.UtcNow.AddHours(-1);
            await context.RadiusSessions.Where(s => s.Id == staleSession.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, old), TestContext.Current.CancellationToken);

            EfRadiusAuthSessionStore store = CreateStore(context);
            RadiusAuthAdmission admission = await store.AdmitAsync(
                CreateClient(), RadiusAuthenticationMethod.Pap, "alice", Mac3, SubjectId, TestContext.Current.CancellationToken);

            Assert.True(admission.Allowed);
        }
    }

    [Fact]
    public async Task AdmitAsync_WithoutTerminalLimit_AllowsMultipleTerminals()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { UplinkQuotaBytes = 1000 });
            context.RadiusSessions.Add(CreateOnlineSession(0, Mac1));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            EfRadiusAuthSessionStore store = CreateStore(context);
            RadiusClient client = CreateClient();

            RadiusAuthAdmission first = await store.AdmitAsync(client, RadiusAuthenticationMethod.Pap, "alice", Mac2, SubjectId, TestContext.Current.CancellationToken);
            RadiusAuthAdmission second = await store.AdmitAsync(client, RadiusAuthenticationMethod.Pap, "alice", Mac3, SubjectId, TestContext.Current.CancellationToken);

            Assert.True(first.Allowed);
            Assert.True(second.Allowed);
        }
    }
}
