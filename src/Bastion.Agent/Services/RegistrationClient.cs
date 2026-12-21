using System.Net;
using System.Net.Http.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Services;

public sealed class RegistrationException(string message) : Exception(message);

/// <summary>Registriert den Agent einmalig mit dem Enrollment-Token beim Server.</summary>
public sealed class RegistrationClient(HttpClient http)
{
    public async Task<RegisterResponse> RegisterAsync(Uri serverUrl, RegisterRequest request, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(new Uri(serverUrl, AgentProtocol.RegisterPath), request, ct);

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new RegistrationException("Enrollment-Token wurde vom Server abgelehnt.");

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RegisterResponse>(ct)
               ?? throw new RegistrationException("Leere Antwort vom Server.");
    }
}
