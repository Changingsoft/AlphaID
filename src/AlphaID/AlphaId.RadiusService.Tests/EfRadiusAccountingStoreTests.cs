using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.RadiusService.Accounting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net;
// ReSharper disable StringLiteralTypo

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 验证 <see cref="EfRadiusAccountingStore"/>：计费事件写入 <see cref="AccountingSession"/> 事件表，
/// 并归并到 <see cref="RadiusSession"/> 会话聚合（在线状态、累计用量、归属主体、乱序/重复的幂等）。
/// </summary>
/// <remarks>
/// 用 SQLite 内存库 + <c>EnsureCreated</c> 建表，直接验证 <see cref="RadiusDbContext"/> 的映射与
/// <see cref="EfRadiusAccountingStore"/> 的聚合逻辑，不依赖 SQL Server / LocalDB。
/// </remarks>
public sealed class EfRadiusAccountingStoreTests
{
    private const string SharedSecret = "testing123";

    /// <summary>
    /// 建一个 SQLite 内存库的 <see cref="RadiusDbContext"/>，连接随上下文持有，测试期间保持打开。
    /// </summary>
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

    private static EfRadiusAccountingStore CreateStore(RadiusDbContext context)
        => new(context, Options.Create(new RadiusServerOptions()));

    private static RadiusClient CreateClient(string name = "simulated-nas") => new(name, "127.0.0.1", SharedSecret);

    private static RadiusAccountingRequest BuildRequest(
        AccountingStatusType statusType,
        string sessionId,
        string? userName = "alice",
        IPAddress? framedIp = null,
        string? sessionClass = null,
        string? callingStationId = null,
        uint? inputOctets = null,
        uint? outputOctets = null,
        uint? sessionTime = null,
        AccountingTerminateCause? terminateCause = null)
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [(byte)statusType]),
            new(RadiusAttributeType.AcctSessionId, sessionId),
        };

        if (userName != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.UserName, userName));

        if (callingStationId != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.CallingStationId, callingStationId));

        if (framedIp != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.FramedIpAddress, framedIp.GetAddressBytes()));

        if (sessionClass != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.Class, sessionClass));

        if (inputOctets.HasValue)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.AcctInputOctets, UInt32Bytes(inputOctets.Value)));

        if (outputOctets.HasValue)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.AcctOutputOctets, UInt32Bytes(outputOctets.Value)));

        if (sessionTime.HasValue)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.AcctSessionTime, UInt32Bytes(sessionTime.Value)));

        if (terminateCause.HasValue)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.AcctTerminateCause, UInt32Bytes((uint)terminateCause.Value)));

        var packet = new RadiusPacket(RadiusCode.AccountingRequest, 1, new byte[16], attributes);
        return RadiusAccountingRequest.Parse(packet);
    }

    private static byte[] UInt32Bytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    [Fact]
    public async Task RecordAsync_Start_PersistsAccountingSessionAndOnlineAggregate()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = CreateStore(context);
            RadiusClient client = CreateClient();
            RadiusAccountingRequest request = BuildRequest(
                AccountingStatusType.Start, "sess-001", framedIp: IPAddress.Parse("192.168.1.50"),
                sessionClass: "auth-0123456789abcdef0123456789abcdef");

            await store.RecordAsync(request, client, IPAddress.Parse("10.0.0.1"), TestContext.Current.CancellationToken);

            AccountingSession saved = await context.AccountingSessions.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(AccountingStatusType.Start, saved.StatusType);
            Assert.Equal("sess-001", saved.AcctSessionId);
            Assert.Equal("alice", saved.UserName);
            Assert.Equal(IPAddress.Parse("192.168.1.50"), saved.FramedIpAddress);
            Assert.Equal(IPAddress.Parse("10.0.0.1"), saved.NasSourceIpAddress);
            Assert.Equal("auth-0123456789abcdef0123456789abcdef", saved.SessionClass);
            Assert.Equal(0, saved.ClientId);
            Assert.NotNull(saved.RadiusSessionId);

            RadiusSession session = await context.RadiusSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Online, session.Status);
            Assert.Equal("sess-001", session.AcctSessionId);
            Assert.Equal("alice", session.UserName);
            Assert.Equal(IPAddress.Parse("192.168.1.50"), session.FramedIpAddress);
            Assert.Equal(saved.RadiusSessionId, session.Id);
            Assert.Null(session.ClosedAt);
        }
    }

    [Fact]
    public async Task RecordAsync_Stop_WithCountersAndCause_PersistsAllFields()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = CreateStore(context);
            RadiusClient client = CreateClient();

            // 构造带流量计数与终止原因的 Stop 请求。
            RadiusAccountingRequest request = BuildRequest(
                AccountingStatusType.Stop, "sess-002", userName: "bob",
                inputOctets: 256, outputOctets: 512, sessionTime: 300,
                terminateCause: AccountingTerminateCause.UserRequest);

            await store.RecordAsync(request, client, IPAddress.Parse("10.0.0.2"), TestContext.Current.CancellationToken);

            AccountingSession saved = await context.AccountingSessions.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(AccountingStatusType.Stop, saved.StatusType);
            Assert.Equal(300L, saved.SessionTime);
            Assert.Equal(256L, saved.InputOctets);
            Assert.Equal(512L, saved.OutputOctets);
            Assert.Equal(AccountingTerminateCause.UserRequest, saved.TerminateCause);
        }
    }

    [Fact]
    public async Task RecordAsync_StartInterimStop_AggregatesSessionUsage()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = CreateStore(context);
            RadiusClient client = CreateClient();

            await store.RecordAsync(BuildRequest(AccountingStatusType.Start, "sess-agg"), client, IPAddress.Parse("10.0.0.3"), TestContext.Current.CancellationToken);
            await store.RecordAsync(
                BuildRequest(AccountingStatusType.InterimUpdate, "sess-agg", inputOctets: 100, outputOctets: 200, sessionTime: 30),
                client, IPAddress.Parse("10.0.0.3"), TestContext.Current.CancellationToken);

            RadiusSession online = await context.RadiusSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Online, online.Status);
            Assert.Equal(100, online.InputOctets);
            Assert.Equal(200, online.OutputOctets);
            Assert.Equal(30, online.SessionTime);
            Assert.Null(online.ClosedAt);

            await store.RecordAsync(
                BuildRequest(AccountingStatusType.Stop, "sess-agg", inputOctets: 150, outputOctets: 300, sessionTime: 60,
                    terminateCause: AccountingTerminateCause.UserRequest),
                client, IPAddress.Parse("10.0.0.3"), TestContext.Current.CancellationToken);

            RadiusSession closed = await context.RadiusSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Closed, closed.Status);
            Assert.Equal(150, closed.InputOctets);
            Assert.Equal(300, closed.OutputOctets);
            Assert.Equal(60, closed.SessionTime);
            Assert.Equal(AccountingTerminateCause.UserRequest, closed.TerminateCause);
            Assert.NotNull(closed.ClosedAt);
            Assert.Equal(3, await context.AccountingSessions.CountAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task RecordAsync_LateInterimAfterStop_KeepsSessionClosedAndCountersDoNotRegress()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = CreateStore(context);
            RadiusClient client = CreateClient();

            await store.RecordAsync(BuildRequest(AccountingStatusType.Start, "sess-late"), client, IPAddress.Parse("10.0.0.4"), TestContext.Current.CancellationToken);
            await store.RecordAsync(
                BuildRequest(AccountingStatusType.Stop, "sess-late", inputOctets: 500, outputOctets: 800, sessionTime: 100),
                client, IPAddress.Parse("10.0.0.4"), TestContext.Current.CancellationToken);
            await store.RecordAsync(
                BuildRequest(AccountingStatusType.InterimUpdate, "sess-late", inputOctets: 300, outputOctets: 400, sessionTime: 60),
                client, IPAddress.Parse("10.0.0.4"), TestContext.Current.CancellationToken);

            RadiusSession session = await context.RadiusSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Closed, session.Status);
            Assert.Equal(500, session.InputOctets);
            Assert.Equal(800, session.OutputOctets);
            Assert.Equal(100, session.SessionTime);
        }
    }

    [Fact]
    public async Task RecordAsync_DuplicateOrLowerInterim_IsIdempotent()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = CreateStore(context);
            RadiusClient client = CreateClient();

            await store.RecordAsync(BuildRequest(AccountingStatusType.Start, "sess-dup"), client, IPAddress.Parse("10.0.0.5"), TestContext.Current.CancellationToken);
            RadiusAccountingRequest interim = BuildRequest(
                AccountingStatusType.InterimUpdate, "sess-dup", inputOctets: 100, outputOctets: 200, sessionTime: 30);
            await store.RecordAsync(interim, client, IPAddress.Parse("10.0.0.5"), TestContext.Current.CancellationToken);
            await store.RecordAsync(interim, client, IPAddress.Parse("10.0.0.5"), TestContext.Current.CancellationToken);
            await store.RecordAsync(
                BuildRequest(AccountingStatusType.InterimUpdate, "sess-dup", inputOctets: 50, outputOctets: 60, sessionTime: 10),
                client, IPAddress.Parse("10.0.0.5"), TestContext.Current.CancellationToken);

            RadiusSession session = await context.RadiusSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Online, session.Status);
            Assert.Equal(100, session.InputOctets);
            Assert.Equal(200, session.OutputOctets);
            Assert.Equal(30, session.SessionTime);
        }
    }

    [Fact]
    public async Task RecordAsync_AccountingOn_MarksOnlyThatClientSessionsStale()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var clientA = new RadiusClient("nas-a", "127.0.0.1", SharedSecret);
            var clientB = new RadiusClient("nas-b", "127.0.0.2", SharedSecret);
            context.RadiusClients.AddRange(clientA, clientB);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var store = CreateStore(context);

            await store.RecordAsync(BuildRequest(AccountingStatusType.Start, "sess-a1"), clientA, IPAddress.Parse("10.0.0.6"), TestContext.Current.CancellationToken);
            await store.RecordAsync(BuildRequest(AccountingStatusType.Start, "sess-b1"), clientB, IPAddress.Parse("10.0.0.7"), TestContext.Current.CancellationToken);

            await store.RecordAsync(
                BuildRequest(AccountingStatusType.AccountingOn, "on-a"),
                clientA, IPAddress.Parse("10.0.0.6"), TestContext.Current.CancellationToken);

            List<RadiusSession> sessions = await context.RadiusSessions.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
            RadiusSession sessionA = Assert.Single(sessions, s => s.AcctSessionId == "sess-a1");
            RadiusSession sessionB = Assert.Single(sessions, s => s.AcctSessionId == "sess-b1");

            Assert.Equal(RadiusSessionStatus.Stale, sessionA.Status);
            Assert.Equal(AccountingTerminateCause.NasReboot, sessionA.TerminateCause);
            Assert.NotNull(sessionA.ClosedAt);
            Assert.Equal(RadiusSessionStatus.Online, sessionB.Status);
        }
    }

    [Fact]
    public async Task RecordAsync_StopWithoutStart_CreatesClosedSession()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = CreateStore(context);
            RadiusClient client = CreateClient();

            await store.RecordAsync(
                BuildRequest(AccountingStatusType.Stop, "sess-orphan", inputOctets: 10, outputOctets: 20, sessionTime: 40),
                client, IPAddress.Parse("10.0.0.8"), TestContext.Current.CancellationToken);

            RadiusSession session = await context.RadiusSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Closed, session.Status);
            Assert.Equal(10, session.InputOctets);
            Assert.Equal(20, session.OutputOctets);
            Assert.Equal(40, session.SessionTime);
            Assert.NotNull(session.ClosedAt);
            Assert.True(session.StartedAt <= session.ClosedAt);
        }
    }

    [Fact]
    public async Task RecordAsync_StartAfterStop_CreatesNewOnlineRow()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = CreateStore(context);
            RadiusClient client = CreateClient();

            await store.RecordAsync(BuildRequest(AccountingStatusType.Start, "sess-reuse"), client, IPAddress.Parse("10.0.0.9"), TestContext.Current.CancellationToken);
            await store.RecordAsync(
                BuildRequest(AccountingStatusType.Stop, "sess-reuse", inputOctets: 10, outputOctets: 20),
                client, IPAddress.Parse("10.0.0.9"), TestContext.Current.CancellationToken);
            await store.RecordAsync(BuildRequest(AccountingStatusType.Start, "sess-reuse"), client, IPAddress.Parse("10.0.0.9"), TestContext.Current.CancellationToken);

            List<RadiusSession> sessions = await context.RadiusSessions
                .AsNoTracking()
                .Where(s => s.AcctSessionId == "sess-reuse")
                .OrderBy(s => s.Id)
                .ToListAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, sessions.Count);
            Assert.Equal(RadiusSessionStatus.Closed, sessions[0].Status);
            Assert.Equal(RadiusSessionStatus.Online, sessions[1].Status);
        }
    }

    [Fact]
    public async Task RecordAsync_WithClass_ResolvesSubjectIdFromAuthSession()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            context.RadiusAuthSessions.Add(new RadiusAuthSession(
                "auth-linked", 0, RadiusAuthenticationMethod.Pap, "alice", "aabbccddeeff", "person-1", DateTimeOffset.UtcNow));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var store = CreateStore(context);
            RadiusClient client = CreateClient();

            await store.RecordAsync(
                BuildRequest(AccountingStatusType.Start, "sess-sub", sessionClass: "auth-linked"),
                client, IPAddress.Parse("10.0.0.10"), TestContext.Current.CancellationToken);

            RadiusSession session = await context.RadiusSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal("person-1", session.SubjectId);
            Assert.Equal("auth-linked", session.SessionClass);
        }
    }

    [Fact]
    public async Task RecordAsync_MabDeviceWithoutClass_ResolvesSubjectIdFromDeviceOwner()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var device = new RadiusDevice("AA:BB:CC:DD:EE:FF", "printer") { SubjectId = "person-2" };
            context.RadiusDevices.Add(device);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var store = CreateStore(context);
            RadiusClient client = CreateClient();

            await store.RecordAsync(
                BuildRequest(AccountingStatusType.Start, "sess-mab", userName: "AA-BB-CC-DD-EE-FF", callingStationId: "AA-BB-CC-DD-EE-FF"),
                client, IPAddress.Parse("10.0.0.11"), TestContext.Current.CancellationToken);

            RadiusSession session = await context.RadiusSessions.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal("person-2", session.SubjectId);
        }
    }

    [Fact]
    public void BillingPeriod_GetPeriodKey_ConvertsToConfiguredTimeZone()
    {
        TimeZoneInfo timeZone = BillingPeriod.ResolveTimeZone("Asia/Shanghai");
        // UTC 2026-12-31 16:30 = 北京时间 2027-01-01 00:30 → 属于 2027 年 1 月。
        string periodKey = BillingPeriod.GetPeriodKey(new DateTimeOffset(2026, 12, 31, 16, 30, 0, TimeSpan.Zero), timeZone);
        Assert.Equal("202701", periodKey);
    }
}
