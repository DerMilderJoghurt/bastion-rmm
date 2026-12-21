using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Bastion.Server.Data;

/// <summary>Nur für "dotnet ef migrations add": braucht keine laufende Datenbank.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<BastionDbContext>
{
    public BastionDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<BastionDbContext>()
            .UseNpgsql("Host=localhost;Database=bastion;Username=bastion;Password=design")
            .UseSnakeCaseNamingConvention()
            .Options);
}
