namespace Bastion.Server.Demo;

/// <summary>Lässt keinen Aufruf nach außen: weder zu GitHub noch zu CVE- oder Kartendaten. Gilt für jeden HttpClient des Servers.</summary>
public sealed class DemoNetwork : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new HttpRequestException("In der Demo ruft der Server nichts aus dem Internet ab.");
}
