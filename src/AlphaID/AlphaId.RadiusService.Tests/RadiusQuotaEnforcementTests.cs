using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.CoA;
using AlphaId.Radius.Quota;
using AlphaId.RadiusService.Enforcement;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
// ReSharper disable StringLiteralTypo

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 验证阶段 3 超限执行链路：协调器占用（多实例幂等）、处理器（Disconnect / CoA 限速 / 手动下线 /
/// 审计日志 / 状态与失败重试）、维护巡检（Stale 会话清理、超时占用回收、失败重试入队）。
/// </summary>
public sealed class RadiusQuotaEnforcementTests
{
    private const string SubjectId = "person-1";
    private const string SharedSecret = "testing123";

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

    private static string CurrentPeriodKey()
        => BillingPeriod.GetPeriodKey(DateTimeOffset.UtcNow, BillingPeriod.ResolveTimeZone("Asia/Shanghai"));

    private static byte[] UInt32Bytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static RadiusSession CreateOnlineSession(int clientId, string subjectId, long inputOctets, long outputOctets)
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [(byte)AccountingStatusType.Start]),
            new(RadiusAttributeType.AcctSessionId, "sess-" + Guid.NewGuid().ToString("N")[..8]),
            new(RadiusAttributeType.UserName, "alice"),
            new(RadiusAttributeType.AcctInputOctets, UInt32Bytes((uint)inputOctets)),
            new(RadiusAttributeType.AcctOutputOctets, UInt32Bytes((uint)outputOctets)),
        };
        RadiusAccountingRequest request = RadiusAccountingRequest.Parse(
            new RadiusPacket(RadiusCode.AccountingRequest, 1, new byte[16], attributes));
        return new RadiusSession(clientId, request, IPAddress.Parse("10.0.0.1"), subjectId, DateTimeOffset.UtcNow, CurrentPeriodKey());
    }

    private static async Task<RadiusClient> AddClientAsync(
        RadiusDbContext context,
        bool supportsCoA = true,
        ThrottleMode throttleMode = ThrottleMode.FilterId,
        string ipAddress = "10.0.0.1")
    {
        var client = new RadiusClient("nas-" + Guid.NewGuid().ToString("N")[..6], ipAddress, SharedSecret)
        {
            SupportsCoA = supportsCoA,
            ThrottleMode = throttleMode,
        };
        context.RadiusClients.Add(client);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return client;
    }

    private static RadiusQuotaState AddClaimedState(RadiusDbContext context)
    {
        DateTime now = DateTime.UtcNow;
        var state = new RadiusQuotaState(SubjectId, CurrentPeriodKey(), now)
        {
            EnforcementClaimed = true,
            ClaimedAt = now,
            EnforcementAttempts = 1,
        };
        context.RadiusQuotaStates.Add(state);
        context.SaveChanges();
        return state;
    }

    private sealed class FakeQueue : IRadiusEnforcementQueue
    {
        public List<RadiusEnforcementJob> Jobs { get; } = [];

        public void Enqueue(RadiusEnforcementJob job) => Jobs.Add(job);

        public IAsyncEnumerable<RadiusEnforcementJob> ReadAllAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class FakeSender : IRadiusDynamicAuthorizationSender
    {
        public List<(RadiusClient Client, IPAddress NasAddress, string? UserName, string? SessionId)> Disconnects { get; } = [];

        public List<(RadiusClient Client, IPAddress NasAddress, string? UserName, string? SessionId, IReadOnlyList<RadiusAttribute> Attributes)> CoaRequests { get; } = [];

        public RadiusCoAResult DisconnectResult { get; set; } = RadiusCoAResult.Success(RadiusCode.DisconnectAck);

        public RadiusCoAResult CoaResult { get; set; } = RadiusCoAResult.Success(RadiusCode.CoaAck);

        public Task<RadiusCoAResult> SendDisconnectAsync(
            RadiusClient client, IPAddress nasAddress, string? userName, string? acctSessionId,
            IPAddress? framedIpAddress, CancellationToken cancellationToken = default)
        {
            Disconnects.Add((client, nasAddress, userName, acctSessionId));
            return Task.FromResult(DisconnectResult);
        }

        public Task<RadiusCoAResult> SendCoaAsync(
            RadiusClient client, IPAddress nasAddress, string? userName, string? acctSessionId,
            IPAddress? framedIpAddress, IReadOnlyList<RadiusAttribute> attributes, CancellationToken cancellationToken = default)
        {
            CoaRequests.Add((client, nasAddress, userName, acctSessionId, attributes));
            return Task.FromResult(CoaResult);
        }
    }

    [Fact]
    public async Task Coordinator_WhenOverLimit_ClaimsOnceAndEnqueuesSingleJob()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context);
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { UplinkQuotaBytes = 100, Action = QuotaAction.Reject });
            context.RadiusSessions.Add(CreateOnlineSession(client.Id, SubjectId, 100, 0));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var queue = new FakeQueue();
            var coordinator = new EfRadiusQuotaEnforcementCoordinator(context, queue);

            await coordinator.TryEnforceAsync(SubjectId, CurrentPeriodKey(), TestContext.Current.CancellationToken);
            await coordinator.TryEnforceAsync(SubjectId, CurrentPeriodKey(), TestContext.Current.CancellationToken);

            RadiusEnforcementJob job = Assert.Single(queue.Jobs);
            Assert.Equal(SubjectId, job.SubjectId);
            Assert.Equal(CurrentPeriodKey(), job.PeriodKey);

            RadiusQuotaState state = await context.RadiusQuotaStates.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.True(state.EnforcementClaimed);
            Assert.Equal(1, state.EnforcementAttempts);
            Assert.Null(state.LastEnforcedAt);
        }
    }

    [Fact]
    public async Task Coordinator_WhenNotOverLimit_DoesNotEnqueue()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context);
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { UplinkQuotaBytes = 100 });
            context.RadiusSessions.Add(CreateOnlineSession(client.Id, SubjectId, 99, 0));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var queue = new FakeQueue();
            var coordinator = new EfRadiusQuotaEnforcementCoordinator(context, queue);

            await coordinator.TryEnforceAsync(SubjectId, CurrentPeriodKey(), TestContext.Current.CancellationToken);

            Assert.Empty(queue.Jobs);
            Assert.Empty(await context.RadiusQuotaStates.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task Coordinator_WithoutPolicy_DoesNothing()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var queue = new FakeQueue();
            var coordinator = new EfRadiusQuotaEnforcementCoordinator(context, queue);

            await coordinator.TryEnforceAsync(SubjectId, CurrentPeriodKey(), TestContext.Current.CancellationToken);
            await coordinator.TryEnforceAsync(null, CurrentPeriodKey(), TestContext.Current.CancellationToken);

            Assert.Empty(queue.Jobs);
        }
    }

    [Fact]
    public async Task Processor_RejectAction_DisconnectsOnlineSessionsAndLogsAndFinalizesState()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context);
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { UplinkQuotaBytes = 100, Action = QuotaAction.Reject });
            RadiusSession session1 = CreateOnlineSession(client.Id, SubjectId, 100, 0);
            RadiusSession session2 = CreateOnlineSession(client.Id, SubjectId, 10, 0);
            context.RadiusSessions.AddRange(session1, session2);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            RadiusQuotaState state = AddClaimedState(context);

            var sender = new FakeSender();
            var processor = new EfRadiusEnforcementProcessor(context, sender, Options.Create(new RadiusServerOptions()), NullLogger<EfRadiusEnforcementProcessor>.Instance);

            await processor.ProcessAsync(new RadiusEnforcementJob(SubjectId, CurrentPeriodKey()), TestContext.Current.CancellationToken);

            Assert.Equal(2, sender.Disconnects.Count);
            List<RadiusSession> sessions = await context.RadiusSessions.AsNoTracking().OrderBy(s => s.Id).ToListAsync(TestContext.Current.CancellationToken);
            Assert.All(sessions, s =>
            {
                Assert.Equal(RadiusSessionStatus.Closed, s.Status);
                Assert.NotNull(s.ClosedAt);
                Assert.Equal(AccountingTerminateCause.AdminReset, s.TerminateCause);
            });

            List<RadiusEnforcementLog> logs = await context.RadiusEnforcementLogs.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(2, logs.Count);
            Assert.All(logs, l =>
            {
                Assert.Equal(RadiusEnforcementKind.Disconnect, l.Kind);
                Assert.True(l.Succeeded);
                Assert.Equal(SubjectId, l.SubjectId);
                Assert.Equal((int)RadiusCode.DisconnectAck, l.ResponseCode);
            });

            RadiusQuotaState updated = await context.RadiusQuotaStates.AsNoTracking().SingleAsync(s => s.Id == state.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(updated.LastEnforcedAt);
            Assert.Null(updated.NextRetryAt);
            Assert.Null(updated.LastError);
        }
    }

    [Fact]
    public async Task Processor_WhenClientDoesNotSupportCoA_SkipsSendingAndFinalizesState()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context, supportsCoA: false);
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { UplinkQuotaBytes = 100, Action = QuotaAction.Reject });
            RadiusSession session = CreateOnlineSession(client.Id, SubjectId, 100, 0);
            context.RadiusSessions.Add(session);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            RadiusQuotaState state = AddClaimedState(context);

            var sender = new FakeSender();
            var processor = new EfRadiusEnforcementProcessor(context, sender, Options.Create(new RadiusServerOptions()), NullLogger<EfRadiusEnforcementProcessor>.Instance);

            await processor.ProcessAsync(new RadiusEnforcementJob(SubjectId, CurrentPeriodKey()), TestContext.Current.CancellationToken);

            Assert.Empty(sender.Disconnects);
            Assert.Empty(await context.RadiusEnforcementLogs.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));

            RadiusSession stillOnline = await context.RadiusSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id, TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Online, stillOnline.Status);

            RadiusQuotaState updated = await context.RadiusQuotaStates.AsNoTracking().SingleAsync(s => s.Id == state.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(updated.LastEnforcedAt);
        }
    }

    [Fact]
    public async Task Processor_ThrottleAction_SendsCoaWithFilterIdAndKeepsSessionOnline()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context, supportsCoA: true, throttleMode: ThrottleMode.FilterId);
            RadiusQuotaPolicy policy = new(SubjectId)
            {
                UplinkQuotaBytes = 100,
                Action = QuotaAction.Throttle,
                ThrottleFilterId = "quota-throttle",
            };
            context.RadiusQuotaPolicies.Add(policy);
            RadiusSession session = CreateOnlineSession(client.Id, SubjectId, 100, 0);
            context.RadiusSessions.Add(session);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            RadiusQuotaState state = AddClaimedState(context);

            var sender = new FakeSender();
            var processor = new EfRadiusEnforcementProcessor(context, sender, Options.Create(new RadiusServerOptions()), NullLogger<EfRadiusEnforcementProcessor>.Instance);

            await processor.ProcessAsync(new RadiusEnforcementJob(SubjectId, CurrentPeriodKey()), TestContext.Current.CancellationToken);

            Assert.Empty(sender.Disconnects);
            var coaCall = Assert.Single(sender.CoaRequests);
            RadiusAttribute filterId = Assert.Single(coaCall.Attributes, a => a.Type == RadiusAttributeType.FilterId);
            Assert.Equal("quota-throttle", filterId.GetString());

            RadiusSession updatedSession = await context.RadiusSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id, TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Online, updatedSession.Status);

            RadiusEnforcementLog log = await context.RadiusEnforcementLogs.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusEnforcementKind.CoaUpdate, log.Kind);
            Assert.True(log.Succeeded);
            Assert.Equal((int)RadiusCode.CoaAck, log.ResponseCode);

            RadiusQuotaState updatedState = await context.RadiusQuotaStates.AsNoTracking().SingleAsync(s => s.Id == state.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(updatedState.LastEnforcedAt);
        }
    }

    [Fact]
    public async Task Processor_ThrottleAction_WhenThrottleNotExpressible_DegradesToDisconnect()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            // 客户端支持 CoA 但未配置限速能力（ThrottleMode.None）→ 限速无法表达，按拒绝处理（断开）。
            RadiusClient client = await AddClientAsync(context, supportsCoA: true, throttleMode: ThrottleMode.None);
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId)
            {
                UplinkQuotaBytes = 100,
                Action = QuotaAction.Throttle,
                ThrottleFilterId = "quota-throttle",
            });
            context.RadiusSessions.Add(CreateOnlineSession(client.Id, SubjectId, 100, 0));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            AddClaimedState(context);

            var sender = new FakeSender();
            var processor = new EfRadiusEnforcementProcessor(context, sender, Options.Create(new RadiusServerOptions()), NullLogger<EfRadiusEnforcementProcessor>.Instance);

            await processor.ProcessAsync(new RadiusEnforcementJob(SubjectId, CurrentPeriodKey()), TestContext.Current.CancellationToken);

            Assert.Empty(sender.CoaRequests);
            Assert.Single(sender.Disconnects);
        }
    }

    [Fact]
    public async Task Processor_WhenSenderFails_RecordsFailureAndSchedulesRetry()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context);
            context.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(SubjectId) { UplinkQuotaBytes = 100, Action = QuotaAction.Reject });
            RadiusSession session = CreateOnlineSession(client.Id, SubjectId, 100, 0);
            context.RadiusSessions.Add(session);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            RadiusQuotaState state = AddClaimedState(context);

            var sender = new FakeSender { DisconnectResult = RadiusCoAResult.Nak(RadiusCode.DisconnectNak, 503) };
            var processor = new EfRadiusEnforcementProcessor(context, sender, Options.Create(new RadiusServerOptions()), NullLogger<EfRadiusEnforcementProcessor>.Instance);

            await processor.ProcessAsync(new RadiusEnforcementJob(SubjectId, CurrentPeriodKey()), TestContext.Current.CancellationToken);

            RadiusEnforcementLog log = await context.RadiusEnforcementLogs.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.False(log.Succeeded);
            Assert.Equal((int)RadiusCode.DisconnectNak, log.ResponseCode);
            Assert.Equal(503, log.ErrorCause);
            Assert.Contains("503", log.FailureReason);

            RadiusSession updatedSession = await context.RadiusSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id, TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Online, updatedSession.Status);

            RadiusQuotaState updatedState = await context.RadiusQuotaStates.AsNoTracking().SingleAsync(s => s.Id == state.Id, TestContext.Current.CancellationToken);
            Assert.False(updatedState.EnforcementClaimed);
            Assert.Null(updatedState.LastEnforcedAt);
            Assert.NotNull(updatedState.NextRetryAt);
            Assert.NotNull(updatedState.LastError);
        }
    }

    [Fact]
    public async Task DisconnectSessionAsync_ManualDisconnect_ClosesSessionAndWritesAuditLog()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context);
            RadiusSession session = CreateOnlineSession(client.Id, SubjectId, 10, 0);
            context.RadiusSessions.Add(session);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var sender = new FakeSender();
            var processor = new EfRadiusEnforcementProcessor(context, sender, Options.Create(new RadiusServerOptions()), NullLogger<EfRadiusEnforcementProcessor>.Instance);

            RadiusCoAResult result = await processor.DisconnectSessionAsync(session.Id, TestContext.Current.CancellationToken);

            Assert.True(result.Succeeded);
            Assert.Single(sender.Disconnects);

            RadiusSession updated = await context.RadiusSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id, TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Closed, updated.Status);
            Assert.Equal(AccountingTerminateCause.AdminReset, updated.TerminateCause);

            RadiusEnforcementLog log = await context.RadiusEnforcementLogs.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusEnforcementKind.ManualDisconnect, log.Kind);
            Assert.True(log.Succeeded);
        }
    }

    [Fact]
    public async Task DisconnectSessionAsync_WhenClientDoesNotSupportCoA_ReturnsFailure()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context, supportsCoA: false);
            RadiusSession session = CreateOnlineSession(client.Id, SubjectId, 10, 0);
            context.RadiusSessions.Add(session);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var sender = new FakeSender();
            var processor = new EfRadiusEnforcementProcessor(context, sender, Options.Create(new RadiusServerOptions()), NullLogger<EfRadiusEnforcementProcessor>.Instance);

            RadiusCoAResult result = await processor.DisconnectSessionAsync(session.Id, TestContext.Current.CancellationToken);

            Assert.False(result.Succeeded);
            Assert.Empty(sender.Disconnects);
        }
    }

    [Fact]
    public async Task Maintenance_MarksStaleOnlineSessions()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            RadiusClient client = await AddClientAsync(context);
            RadiusSession session = CreateOnlineSession(client.Id, SubjectId, 10, 0);
            context.RadiusSessions.Add(session);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            // 把会话最后更新时间改到很久以前（模拟 NAS 失联后再无报文）。
            DateTimeOffset old = DateTimeOffset.UtcNow.AddHours(-1);
            await context.RadiusSessions.Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, old), TestContext.Current.CancellationToken);

            var queue = new FakeQueue();
            var maintenance = new RadiusMaintenanceService(context, Options.Create(new RadiusServerOptions()), queue, NullLogger<RadiusMaintenanceService>.Instance);

            await maintenance.RunOnceAsync(TestContext.Current.CancellationToken);

            RadiusSession updated = await context.RadiusSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id, TestContext.Current.CancellationToken);
            Assert.Equal(RadiusSessionStatus.Stale, updated.Status);
            Assert.Equal(AccountingTerminateCause.LostService, updated.TerminateCause);
            Assert.NotNull(updated.ClosedAt);
            Assert.Empty(queue.Jobs);
        }
    }

    [Fact]
    public async Task Maintenance_ReclaimsStuckClaimAndEnqueuesRetry()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            DateTime old = DateTime.UtcNow.AddMinutes(-10);
            var state = new RadiusQuotaState(SubjectId, CurrentPeriodKey(), old)
            {
                EnforcementClaimed = true,
                ClaimedAt = old,
                EnforcementAttempts = 1,
            };
            context.RadiusQuotaStates.Add(state);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var queue = new FakeQueue();
            var maintenance = new RadiusMaintenanceService(context, Options.Create(new RadiusServerOptions()), queue, NullLogger<RadiusMaintenanceService>.Instance);

            await maintenance.RunOnceAsync(TestContext.Current.CancellationToken);

            RadiusEnforcementJob job = Assert.Single(queue.Jobs);
            Assert.Equal(SubjectId, job.SubjectId);

            RadiusQuotaState updated = await context.RadiusQuotaStates.AsNoTracking().SingleAsync(s => s.Id == state.Id, TestContext.Current.CancellationToken);
            Assert.True(updated.EnforcementClaimed);
            Assert.Equal(2, updated.EnforcementAttempts);
            Assert.True(updated.ClaimedAt > old);
        }
    }

    [Fact]
    public async Task Maintenance_RetriesDueFailedEnforcement_AndSkipsFutureRetry()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            DateTime now = DateTime.UtcNow;
            var dueState = new RadiusQuotaState(SubjectId, CurrentPeriodKey(), now)
            {
                EnforcementClaimed = false,
                NextRetryAt = now.AddMinutes(-1),
            };
            var futureState = new RadiusQuotaState("person-2", CurrentPeriodKey(), now)
            {
                EnforcementClaimed = false,
                NextRetryAt = now.AddMinutes(10),
            };
            context.RadiusQuotaStates.AddRange(dueState, futureState);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            var queue = new FakeQueue();
            var maintenance = new RadiusMaintenanceService(context, Options.Create(new RadiusServerOptions()), queue, NullLogger<RadiusMaintenanceService>.Instance);

            await maintenance.RunOnceAsync(TestContext.Current.CancellationToken);

            RadiusEnforcementJob job = Assert.Single(queue.Jobs);
            Assert.Equal(SubjectId, job.SubjectId);

            RadiusQuotaState updatedDue = await context.RadiusQuotaStates.AsNoTracking().SingleAsync(s => s.Id == dueState.Id, TestContext.Current.CancellationToken);
            Assert.True(updatedDue.EnforcementClaimed);
            Assert.Equal(1, updatedDue.EnforcementAttempts);

            RadiusQuotaState untouchedFuture = await context.RadiusQuotaStates.AsNoTracking().SingleAsync(s => s.Id == futureState.Id, TestContext.Current.CancellationToken);
            Assert.False(untouchedFuture.EnforcementClaimed);
        }
    }
}
