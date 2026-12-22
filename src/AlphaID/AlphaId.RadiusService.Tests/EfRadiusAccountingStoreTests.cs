using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.RadiusService.Accounting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Net;
// ReSharper disable StringLiteralTypo

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 验证 <see cref="EfRadiusAccountingStore"/> 能通过 EF Core 把计费事件正确写入
/// <see cref="AccountingSession"/> 表，并核对字段映射（枚举、IP 地址转换器、可空字段）。
/// </summary>
/// <remarks>
/// 用 SQLite 内存库 + <c>EnsureCreated</c> 建表，直接验证 <see cref="RadiusDbContext"/>
/// 对 <see cref="AccountingSession"/> 的映射与 <see cref="EfRadiusAccountingStore"/> 的写入逻辑，
/// 不依赖 SQL Server / LocalDB。
/// </remarks>
public sealed class EfRadiusAccountingStoreTests
{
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

    private static RadiusAccountingRequest BuildRequest(
        AccountingStatusType statusType,
        string sessionId,
        string? userName = "alice",
        IPAddress? framedIp = null,
        string? sessionClass = null)
    {
        var packet = new RadiusPacket(
            RadiusCode.AccountingRequest,
            identifier: 1,
            authenticator: new byte[16],
            attributes: new List<RadiusAttribute>
            {
                new(RadiusAttributeType.AcctStatusType, [(byte)statusType]),
                new(RadiusAttributeType.AcctSessionId, sessionId),
            });

        if (userName != null)
            packet.Attributes.Add(new RadiusAttribute(RadiusAttributeType.UserName, userName));

        if (framedIp != null)
            packet.Attributes.Add(new RadiusAttribute(RadiusAttributeType.FramedIpAddress, framedIp.GetAddressBytes()));

        if (sessionClass != null)
            packet.Attributes.Add(new RadiusAttribute(RadiusAttributeType.Class, sessionClass));

        return RadiusAccountingRequest.Parse(packet);
    }

    [Fact]
    public async Task RecordAsync_Start_PersistsAccountingSession()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = new EfRadiusAccountingStore(context);
            RadiusAccountingRequest request = BuildRequest(
                AccountingStatusType.Start, "sess-001", framedIp: IPAddress.Parse("192.168.1.50"),
                sessionClass: "auth-0123456789abcdef0123456789abcdef");

            await store.RecordAsync(request, IPAddress.Parse("10.0.0.1"), TestContext.Current.CancellationToken);

            AccountingSession? saved = await context.AccountingSessions.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(AccountingStatusType.Start, saved.StatusType);
            Assert.Equal("sess-001", saved.AcctSessionId);
            Assert.Equal("alice", saved.UserName);
            Assert.Equal(IPAddress.Parse("192.168.1.50"), saved.FramedIpAddress);
            Assert.Equal(IPAddress.Parse("10.0.0.1"), saved.NasSourceIpAddress);
            Assert.Equal("auth-0123456789abcdef0123456789abcdef", saved.SessionClass);
        }
    }

    [Fact]
    public async Task RecordAsync_Stop_WithCountersAndCause_PersistsAllFields()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = new EfRadiusAccountingStore(context);

            // 构造带流量计数与终止原因的 Stop 请求。
            var attributes = new List<RadiusAttribute>
            {
                new(RadiusAttributeType.AcctStatusType, [(byte)AccountingStatusType.Stop]),
                new(RadiusAttributeType.AcctSessionId, "sess-002"),
                new(RadiusAttributeType.UserName, "bob"),
                new(RadiusAttributeType.AcctSessionTime, new byte[] { 0x00, 0x00, 0x01, 0x2C }),
                new(RadiusAttributeType.AcctInputOctets, new byte[] { 0, 0, 1, 0 }),
                new(RadiusAttributeType.AcctOutputOctets, new byte[] { 0, 0, 2, 0 }),
                new(RadiusAttributeType.AcctTerminateCause, new byte[] { 0, 0, 0, (byte)AccountingTerminateCause.UserRequest }),
            };
            var packet = new RadiusPacket(RadiusCode.AccountingRequest, 1, new byte[16], attributes);
            RadiusAccountingRequest request = RadiusAccountingRequest.Parse(packet);

            await store.RecordAsync(request, IPAddress.Parse("10.0.0.2"), TestContext.Current.CancellationToken);

            AccountingSession? saved = await context.AccountingSessions.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(AccountingStatusType.Stop, saved.StatusType);
            Assert.Equal(300L, saved.SessionTime);
            Assert.Equal(256L, saved.InputOctets);
            Assert.Equal(512L, saved.OutputOctets);
            Assert.Equal(AccountingTerminateCause.UserRequest, saved.TerminateCause);
        }
    }

    [Fact]
    public async Task RecordAsync_InterimUpdate_AccumulatesEventsBySession()
    {
        (RadiusDbContext context, SqliteConnection connection) = CreateContext();
        await using (context.ConfigureAwait(false))
        await using (connection.ConfigureAwait(false))
        {
            var store = new EfRadiusAccountingStore(context);

            // 同一会话依次上报 Start → InterimUpdate → Stop，应各落一条记录。
            await store.RecordAsync(BuildRequest(AccountingStatusType.Start, "sess-003"), IPAddress.Parse("10.0.0.3"), TestContext.Current.CancellationToken);
            await store.RecordAsync(BuildRequest(AccountingStatusType.InterimUpdate, "sess-003"), IPAddress.Parse("10.0.0.3"), TestContext.Current.CancellationToken);
            await store.RecordAsync(BuildRequest(AccountingStatusType.Stop, "sess-003"), IPAddress.Parse("10.0.0.3"), TestContext.Current.CancellationToken);

            List<AccountingSession> saved = await context.AccountingSessions
                .OrderBy(s => s.StatusType)
                .ToListAsync(TestContext.Current.CancellationToken);

            Assert.Equal(3, saved.Count);
            Assert.Equal(
                [AccountingStatusType.Start, AccountingStatusType.Stop, AccountingStatusType.InterimUpdate],
                saved.Select(s => s.StatusType).OrderBy(s => (int)s).ToArray());
            Assert.All(saved, s => Assert.Equal("sess-003", s.AcctSessionId));
        }
    }
}
