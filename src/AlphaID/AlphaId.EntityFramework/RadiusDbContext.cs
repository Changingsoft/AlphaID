using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Quota;
using Microsoft.EntityFrameworkCore;
using System.Net;

namespace AlphaId.EntityFramework;

/// <summary>
/// RADIUS 配置数据库上下文，承载 RADIUS 客户端（NAS）与 MAB 设备（无用户设备）的持久化。
/// </summary>
public class RadiusDbContext(DbContextOptions<RadiusDbContext> options) : DbContext(options)
{
    /// <summary>
    /// RADIUS 客户端（NAS）。
    /// </summary>
    public DbSet<RadiusClient> RadiusClients { get; protected set; } = null!;

    /// <summary>
    /// MAB 设备（无用户登录设备，按 MAC 认证）。
    /// </summary>
    public DbSet<RadiusDevice> RadiusDevices { get; protected set; } = null!;

    /// <summary>
    /// RADIUS 计费会话记录（Accounting-Request 事件流）。
    /// </summary>
    public DbSet<AccountingSession> AccountingSessions { get; protected set; } = null!;

    /// <summary>
    /// RADIUS 认证日志（每次真实执行认证落一条）。
    /// </summary>
    public DbSet<RadiusAuthLog> RadiusAuthLogs { get; protected set; } = null!;

    /// <summary>
    /// RADIUS 会话聚合（在线 / 历史会话，由计费事件流归并）。
    /// </summary>
    public DbSet<RadiusSession> RadiusSessions { get; protected set; } = null!;

    /// <summary>
    /// RADIUS 认证会话（Class 属性值与归属主体的关联）。
    /// </summary>
    public DbSet<RadiusAuthSession> RadiusAuthSessions { get; protected set; } = null!;

    /// <summary>
    /// RADIUS 用量配额策略（按主体，自然月上下行配额与超限动作）。
    /// </summary>
    public DbSet<RadiusQuotaPolicy> RadiusQuotaPolicies { get; protected set; } = null!;

    /// <summary>
    /// RADIUS 配额超限执行状态（按主体 + 周期，占用与重试）。
    /// </summary>
    public DbSet<RadiusQuotaState> RadiusQuotaStates { get; protected set; } = null!;

    /// <summary>
    /// RADIUS 动态授权（Disconnect / CoA）执行审计日志。
    /// </summary>
    public DbSet<RadiusEnforcementLog> RadiusEnforcementLogs { get; protected set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RadiusClient>(e =>
        {
            e.ToTable("RadiusClient");
            e.HasKey(p => p.Id);
            e.Property(p => p.Name).HasMaxLength(100);
            e.Property(p => p.IpAddress).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.SharedSecret).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.AllowedAuthenticationMethods).HasConversion<int>();
            e.Property(p => p.ThrottleMode).HasConversion<int>();
            e.Property(p => p.PortalMode).HasConversion<int>();
            e.Property(p => p.CoAPort).HasDefaultValue(3799);
            e.Property(p => p.CoASharedSecret).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.Remark).HasMaxLength(200);
            e.HasIndex(p => p.Name);
            e.HasIndex(p => p.IpAddress);
        });

        modelBuilder.Entity<RadiusDevice>(e =>
        {
            e.ToTable("RadiusDevice");
            e.HasKey(p => p.Id);
            e.Property(p => p.MacAddress).HasMaxLength(12).IsUnicode(false);
            e.Property(p => p.Name).HasMaxLength(100);
            e.Property(p => p.Owner).HasMaxLength(100);
            e.Property(p => p.SubjectId).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.Remark).HasMaxLength(200);
            e.HasIndex(p => p.MacAddress).IsUnique();
            e.HasIndex(p => p.SubjectId);
        });

        modelBuilder.Entity<AccountingSession>(e =>
        {
            e.ToTable("AccountingSession");
            e.HasKey(p => p.Id);

            // 状态类型与终止原因以 int 存储（EF 对枚举的默认行为）。
            e.Property(p => p.StatusType).HasConversion<int>();
            e.Property(p => p.TerminateCause).HasConversion<int>();

            e.Property(p => p.AcctSessionId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.UserName).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.SessionClass).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.CallingStationId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.CalledStationId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.NasIdentifier).HasMaxLength(256).IsUnicode(false);

            // IP 地址以字符串存储（IPv4 点分 / IPv6 冒号十六进制），可读且可索引。
            e.Property(p => p.FramedIpAddress)
                .HasConversion(v => v == null ? null : v.ToString(),
                                v => v == null ? null : IPAddress.Parse(v))
                .HasMaxLength(45).IsUnicode(false);
            e.Property(p => p.NasIpAddress)
                .HasConversion(v => v == null ? null : v.ToString(),
                                v => v == null ? null : IPAddress.Parse(v))
                .HasMaxLength(45).IsUnicode(false);
            e.Property(p => p.NasSourceIpAddress)
                .HasConversion(v => v == null ? null : v.ToString(),
                                v => v == null ? null : IPAddress.Parse(v))
                .HasMaxLength(45).IsUnicode(false);

            // 常用查询路径：按会话、按用户名、按时间、按状态、按主叫站。
            e.HasIndex(p => p.AcctSessionId);
            e.HasIndex(p => p.SessionClass);
            e.HasIndex(p => p.UserName);
            e.HasIndex(p => p.WhenRecorded);
            e.HasIndex(p => p.StatusType);
            e.HasIndex(p => p.CallingStationId);
            e.HasIndex(p => p.ClientId);
            e.HasIndex(p => p.RadiusSessionId);
        });

        modelBuilder.Entity<RadiusSession>(e =>
        {
            e.ToTable("RadiusSession");
            e.HasKey(p => p.Id);

            e.Property(p => p.Status).HasConversion<int>();
            e.Property(p => p.TerminateCause).HasConversion<int>();

            e.Property(p => p.AcctSessionId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.SessionClass).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.SubjectId).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.UserName).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.CallingStationId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.CalledStationId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.NasIdentifier).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.PeriodKey).HasMaxLength(6).IsUnicode(false);

            e.Property(p => p.FramedIpAddress)
                .HasConversion(v => v == null ? null : v.ToString(),
                                v => v == null ? null : IPAddress.Parse(v))
                .HasMaxLength(45).IsUnicode(false);
            e.Property(p => p.NasIpAddress)
                .HasConversion(v => v == null ? null : v.ToString(),
                                v => v == null ? null : IPAddress.Parse(v))
                .HasMaxLength(45).IsUnicode(false);

            // 同一 NAS 同一会话至多一条活动（Online）行：并发 Start / Interim 建行时的唯一性兜底；
            // 已结束的会话允许多行历史（同一 Acct-Session-Id 在 NAS 重启后可能被复用）。
            // 过滤条件在 SQL Server 与 SQLite 下语法一致。
            e.HasIndex(p => new { p.ClientId, p.AcctSessionId })
                .IsUnique()
                .HasFilter("[Status] = 1")
                .HasDatabaseName("IX_RadiusSession_ActiveSession");

            // 按用户 + 周期汇总用量；按状态查在线终端；按最后更新时间做超时巡检。
            e.HasIndex(p => new { p.SubjectId, p.PeriodKey });
            e.HasIndex(p => new { p.Status, p.LastSeenAt });
            e.HasIndex(p => p.UserName);
            e.HasIndex(p => p.CallingStationId);
        });

        modelBuilder.Entity<RadiusAuthSession>(e =>
        {
            e.ToTable("RadiusAuthSession");
            e.HasKey(p => p.Id);

            e.Property(p => p.AuthMethod).HasConversion<int>();
            e.Property(p => p.AuthClass).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.UserName).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.CallingStationId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.SubjectId).HasMaxLength(64).IsUnicode(false);

            // 计费报文按 Class 反查归属主体，必须唯一。
            e.HasIndex(p => p.AuthClass).IsUnique();
            e.HasIndex(p => p.SubjectId);
            e.HasIndex(p => p.WhenAuthenticated);
            // 并发准入：按主体查未绑定的有效预留。
            e.HasIndex(p => new { p.SubjectId, p.ReservationExpiresAt });
        });

        modelBuilder.Entity<RadiusQuotaPolicy>(e =>
        {
            e.ToTable("RadiusQuotaPolicy");
            e.HasKey(p => p.Id);

            e.Property(p => p.Action).HasConversion<int>();
            e.Property(p => p.SubjectId).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.ThrottleFilterId).HasMaxLength(128);
            e.Property(p => p.PortalFilterId).HasMaxLength(128);
            e.Property(p => p.PortalUrl).HasMaxLength(512);
            e.Property(p => p.Remark).HasMaxLength(200);

            // 一个主体至多一条策略。
            e.HasIndex(p => p.SubjectId).IsUnique();
        });

        modelBuilder.Entity<RadiusQuotaState>(e =>
        {
            e.ToTable("RadiusQuotaState");
            e.HasKey(p => p.Id);

            e.Property(p => p.SubjectId).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.PeriodKey).HasMaxLength(6).IsUnicode(false);
            e.Property(p => p.LastError).HasMaxLength(256);

            // 一个主体一个周期至多一行执行状态。
            e.HasIndex(p => new { p.SubjectId, p.PeriodKey }).IsUnique();
        });

        modelBuilder.Entity<RadiusEnforcementLog>(e =>
        {
            e.ToTable("RadiusEnforcementLog");
            e.HasKey(p => p.Id);

            e.Property(p => p.Kind).HasConversion<int>();
            e.Property(p => p.SubjectId).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.PeriodKey).HasMaxLength(6).IsUnicode(false);
            e.Property(p => p.AcctSessionId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.UserName).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.FailureReason).HasMaxLength(256);
            e.Property(p => p.NasIpAddress)
                .HasConversion(v => v == null ? null : v.ToString(),
                                v => v == null ? null : IPAddress.Parse(v))
                .HasMaxLength(45).IsUnicode(false);

            e.HasIndex(p => new { p.SubjectId, p.PeriodKey });
            e.HasIndex(p => p.RadiusSessionId);
            e.HasIndex(p => p.WhenRecorded);
            e.HasIndex(p => p.ClientId);
        });

        modelBuilder.Entity<RadiusAuthLog>(e =>
        {
            e.ToTable("RadiusAuthLog");
            e.HasKey(p => p.Id);

            e.Property(p => p.AuthMethod).HasConversion<int>();
            e.Property(p => p.ClientName).HasMaxLength(100);
            e.Property(p => p.UserName).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.CallingStationId).HasMaxLength(128).IsUnicode(false);
            e.Property(p => p.FailureReason).HasMaxLength(256);
            e.Property(p => p.SourceIp)
                .HasConversion(v => v == null ? null : v.ToString(),
                                v => v == null ? IPAddress.None : IPAddress.Parse(v))
                .HasMaxLength(45).IsUnicode(false);

            // 常用查询路径：按客户端、按用户名、按主叫站、按结果、按时间。
            e.HasIndex(p => p.ClientId);
            e.HasIndex(p => p.UserName);
            e.HasIndex(p => p.CallingStationId);
            e.HasIndex(p => p.Succeeded);
            e.HasIndex(p => p.WhenRecorded);
        });
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseLazyLoadingProxies();
        base.OnConfiguring(optionsBuilder);
    }
}
