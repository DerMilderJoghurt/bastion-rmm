using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Data;

public sealed class BastionDbContext(DbContextOptions<BastionDbContext> options)
    : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<AgentEntity> Agents => Set<AgentEntity>();
    public DbSet<CustomerEntity> Customers => Set<CustomerEntity>();
    public DbSet<SiteEntity> Sites => Set<SiteEntity>();
    public DbSet<ServerKeyEntity> ServerKeys => Set<ServerKeyEntity>();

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
            e.HasIndex(x => x.SiteId);
            // Standort mit Geräten lässt sich nicht löschen, die Geräte müssen erst umziehen.
            e.HasOne(x => x.Site).WithMany(s => s.Agents).HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<CustomerEntity>(e =>
        {
            e.ToTable("customers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.HasIndex(x => x.Name);
        });
        modelBuilder.Entity<SiteEntity>(e =>
        {
            e.ToTable("sites");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Address).HasMaxLength(500);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.Property(x => x.EnrollmentTokenHash).IsRequired();
            e.Property(x => x.EnrollmentTokenProtected).IsRequired();
            e.HasIndex(x => x.EnrollmentTokenHash).IsUnique();
            e.HasIndex(x => new { x.CustomerId, x.Name });
            // Kunde mit Standorten lässt sich nicht löschen, die Standorte müssen erst weg.
            e.HasOne(x => x.Customer).WithMany(c => c.Sites).HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ServerKeyEntity>(e =>
        {
            e.ToTable("server_keys");
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.ProtectedValue).IsRequired();
        });
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");
    }
}
