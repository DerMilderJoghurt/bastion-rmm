using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bastion.Server.Data;
using Novell.Directory.Ldap;

namespace Bastion.Server.SignIn;

/// <summary>Active Directory und andere LDAP-Server (ab 0.113.0), nur verschlüsselt. Das Kennwort geht zum Server und wird nirgends gespeichert.</summary>
public sealed class LdapClient(ProviderStore store, ILogger<LdapClient> logger)
{
    private const string AdNested = "1.2.840.113556.1.4.1941";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    public const string Wrong = "Benutzername oder Passwort falsch.";

    public static string DefaultFilter(string template) => template == "ad" ? "(&(objectCategory=person)(objectClass=user)(|(sAMAccountName={0})(userPrincipalName={0})))" : "(|(uid={0})(mail={0}))";

    /// <summary>Sonderzeichen nach RFC 4515, damit niemand über den Namen den Filter ändert.</summary>
    internal static string Escape(string text)
    {
        var safe = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(text))
            if (b is (byte)'*' or (byte)'(' or (byte)')' or (byte)'\\' or < 0x20 or >= 0x7F) safe.Append('\\').Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)); else safe.Append((char)b);
        return safe.ToString();
    }

    internal static System.Net.Security.RemoteCertificateValidationCallback Trust(string pem) => (_, certificate, _, errors) =>
    {
        if (errors == SslPolicyErrors.None) return true;
        // Eine eigene Zertifizierungsstelle ersetzt nur die Frage, wer ausgestellt hat. Name und Laufzeit müssen trotzdem stimmen.
        if (pem.Length == 0 || certificate is null || errors != SslPolicyErrors.RemoteCertificateChainErrors) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.CustomTrustStore.ImportFromPem(pem);
        using var leaf = new X509Certificate2(certificate);
        return chain.Build(leaf);
    };

    private static async Task<LdapConnection> ConnectAsync(ProviderConfig c, CancellationToken ct)
    {
        var options = new LdapConnectionOptions().ConfigureRemoteCertificateValidationCallback(Trust(c.Certificate));
        if (!c.StartTls) options = options.UseSsl();
        var ldap = new LdapConnection(options) { ConnectionTimeout = 10_000 };
        try
        {
            await ldap.ConnectAsync(c.Address, c.Port, ct);
            if (c.StartTls) await ldap.StartTlsAsync(ct);
            return ldap;
        }
        catch { ldap.Dispose(); throw; }
    }

    private static async Task<List<LdapEntry>> SearchAsync(LdapConnection ldap, string root, string filter, string[] fields, int most, CancellationToken ct)
    {
        List<LdapEntry> found = [];
        var results = await ldap.SearchAsync(root, LdapConnection.ScopeSub, filter, fields, false, new LdapSearchConstraints { MaxResults = most, ReferralFollowing = false, TimeLimit = 10_000 }, ct);
        try { await foreach (var entry in results.WithCancellation(ct)) found.Add(entry); }
        // Ein Domänencontroller verweist bei der Suche ab der Wurzel auf andere Teile, die braucht es hier nicht.
        catch (LdapReferralException) { }
        return found;
    }

    /// <summary>Meldet nur das Suchkonto an.</summary>
    public async Task CheckAsync(ProviderConfig c, CancellationToken ct) => await RunAsync(c, async (ldap, inner) => { await BindSearchAsync(ldap, c, inner); return true; }, ct);

    private async Task BindSearchAsync(LdapConnection ldap, ProviderConfig c, CancellationToken ct)
    {
        try { await ldap.BindAsync(c.BindDn, store.Open(c), ct); }
        catch (LdapException ex) when (ex.ResultCode == LdapException.InvalidCredentials) { throw new SignInException("Der LDAP-Server nimmt das Suchkonto nicht an.", ex); }
    }

    private static async Task<T> RunAsync<T>(ProviderConfig c, Func<LdapConnection, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        try { using var ldap = await ConnectAsync(c, limit.Token); return await work(ldap, limit.Token); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not SignInException)
        {
            for (var inner = ex; inner is not null; inner = inner.InnerException) if (inner is System.Security.Authentication.AuthenticationException) throw new SignInException("Das Zertifikat des LDAP-Servers ist nicht gültig, oder sein Name passt nicht.", ex);
            throw new SignInException("Der LDAP-Server ist nicht erreichbar oder antwortet nicht wie erwartet.", ex);
        }
    }

    /// <returns>null, wenn Name oder Kennwort nicht stimmen.</returns>
    public async Task<ExternalIdentity?> SignInAsync(LoginProviderEntity p, string userName, string password, CancellationToken ct)
    {
        // Ohne Kennwort meldet LDAP „anonym“ an und sagt trotzdem Ja.
        if (string.IsNullOrWhiteSpace(userName) || password.Length == 0 || userName.Length > 256 || password.Length > 1024) return null;
        var c = ProviderStore.Read(p);
        return await RunAsync(c, async (ldap, inner) =>
        {
            await BindSearchAsync(ldap, c, inner);
            string[] fields = ["objectGUID", "entryUUID", "ipaUniqueID", "uid", "sAMAccountName", "userPrincipalName", "mail", "displayName", "cn", "memberOf"];
            var found = await SearchAsync(ldap, c.BaseDn, c.UserFilter.Replace("{0}", Escape(userName.Trim()), StringComparison.Ordinal), fields, 2, inner);
            if (found.Count != 1)
            {
                if (found.Count > 1) logger.LogWarning("Der LDAP-Filter findet mehr als einen Benutzer, deshalb lehnt Bastion die Anmeldung ab");
                return null;
            }
            var user = found[0];
            try { using var own = await ConnectAsync(c, inner); await own.BindAsync(user.Dn, password, inner); }
            catch (LdapException ex) when (ex.ResultCode is LdapException.InvalidCredentials or LdapException.UnwillingToPerform or LdapException.InsufficientAccessRights or LdapException.InappropriateAuthentication) { return null; }
            string Text(string name) => user.GetStringValueOrDefault(name, "")?.Trim() ?? "";
            var guid = user.GetBytesValueOrDefault("objectGUID", null);
            var ad = guid is { Length: 16 };
            var id = ad ? new Guid(guid!).ToString() : Text("entryUUID") is { Length: > 0 } uuid ? uuid : Text("ipaUniqueID") is { Length: > 0 } ipa ? ipa : user.Dn.ToLowerInvariant();
            var mail = System.Net.Mail.MailAddress.TryCreate(Text("mail"), out _) ? Text("mail") : "";
            var name = Text(ad ? "sAMAccountName" : "uid") is { Length: > 0 } n ? n : userName.Trim();
            return new ExternalIdentity(id, name, mail, Text("displayName") is { Length: > 0 } full ? full : Text("cn"), await GroupsAsync(ldap, c, user, ad, name, inner)) { Domain = OidcClient.DomainOf(mail) };
        }, ct);
    }

    /// <summary>Je Gruppe ihr Name und ihr voller DN. Beim Active Directory auch Gruppen, die in einer anderen stecken.</summary>
    private async Task<List<string>> GroupsAsync(LdapConnection ldap, ProviderConfig c, LdapEntry user, bool ad, string name, CancellationToken ct)
    {
        List<string> groups = [];
        try
        {
            var dn = Escape(user.Dn);
            var filter = ad ? $"(&(objectClass=group)(member:{AdNested}:={dn}))" : $"(|(member={dn})(uniqueMember={dn})(memberUid={Escape(name)}))";
            foreach (var g in await SearchAsync(ldap, c.BaseDn, filter, ["sAMAccountName", "cn"], 1000, ct))
            {
                // Im Active Directory ist nur der Anmeldename einer Gruppe in der ganzen Domäne eindeutig.
                if (g.GetStringValueOrDefault(ad ? "sAMAccountName" : "cn", "") is { Length: > 0 } title) groups.Add(title);
                groups.Add(g.Dn);
            }
        }
        catch (LdapException ex) { logger.LogWarning(ex, "Gruppen im LDAP nicht lesbar"); }
        if (user.TryGet("memberOf", out var direct) && direct is not null) groups.AddRange(direct.StringValueArray.Where(d => !groups.Contains(d, StringComparer.OrdinalIgnoreCase)));
        return groups;
    }
}
