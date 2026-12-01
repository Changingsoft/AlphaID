using AlphaId.Radius;
using Microsoft.EntityFrameworkCore;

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
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseLazyLoadingProxies();
        base.OnConfiguring(optionsBuilder);
    }
}
