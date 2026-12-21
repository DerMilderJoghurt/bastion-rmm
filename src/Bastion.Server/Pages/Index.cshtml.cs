using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

public sealed class IndexModel(BastionDbContext db, AgentConnectionTracker tracker, IOptions<BastionOptions> options, CertificateProvider certificates) : PageModel
{
    public bool SelfSigned => certificates.IsSelfSigned;
    public string Thumbprint => certificates.Thumbprint;

    public sealed record DeviceRow(
        Guid Id, string Hostname, string OsDescription, string Architecture, string CpuModel,
        int CpuCores, long TotalMemoryBytes, string AgentVersion, DateTimeOffset? LastSeenUtc, bool Online);

    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var agents = await db.Agents.AsNoTracking().OrderBy(a => a.Hostname).ToListAsync(ct);
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;

        Devices = agents
            .Select(a => new DeviceRow(
                a.Id, a.Hostname, a.OsDescription, a.Architecture, a.CpuModel, a.CpuCores,
                a.TotalMemoryBytes, a.AgentVersion, a.LastSeenUtc,
                Online: tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff))
            .OrderByDescending(d => d.Online).ThenBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string FormatBytes(long bytes)
        => bytes <= 0 ? "–" : $"{bytes / 1024d / 1024 / 1024:0.#} GB";
}
