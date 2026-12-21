using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Data;

public sealed class BastionDbContext(DbContextOptions<BastionDbContext> options)
    : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<AgentEntity> Agents => Set<AgentEntity>();

    /// <summary>Schlüssel für Login-Cookies, damit Sitzungen einen Container-Neustart überleben.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AgentEntity>(e =>
        {
            e.ToTable("agents");
            e.HasKey(x => x.Id);
            e.Property(x => x.SecretHash).IsRequired();
            e.Property(x => x.Hostname).HasMaxLength(255);
            e.Property(x => x.OsPlatform).HasMaxLength(32);
            e.Property(x => x.OsDescription).HasMaxLength(255);
            e.Property(x => x.OsVersion).HasMaxLength(64);
            e.Property(x => x.Architecture).HasMaxLength(32);
            e.Property(x => x.CpuModel).HasMaxLength(255);
            e.Property(x => x.AgentVersion).HasMaxLength(64);
            e.Property(x => x.LastRemoteIp).HasMaxLength(64);
            e.HasIndex(x => x.Hostname);
        });
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");
    }
}
