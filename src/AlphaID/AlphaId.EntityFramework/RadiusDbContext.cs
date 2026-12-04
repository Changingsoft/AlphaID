using AlphaId.Radius;
using AlphaId.Radius.Accounting;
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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RadiusClient>(e =>
        {
            e.ToTable("RadiusClient");
            e.HasKey(p => p.Id);
            e.Property(p => p.Name).HasMaxLength(100);
            e.Property(p => p.IpAddress).HasMaxLength(64).IsUnicode(false);
            e.Property(p => p.SharedSecret).HasMaxLength(256).IsUnicode(false);
            e.Property(p => p.AllowedProtocols).HasMaxLength(200).IsUnicode(false);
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
            e.Property(p => p.Remark).HasMaxLength(200);
            e.HasIndex(p => p.MacAddress).IsUnique();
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
