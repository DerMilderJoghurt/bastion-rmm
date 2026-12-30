using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Tests;

/// <summary>Einzelheiten im Activity Feed (0.70.3) und Rückfragen vor dem Löschen.</summary>
public partial class AuditChangesTests
{
    /// <summary>Zum Vergleichen reicht der Kontext, eine Datenbank braucht es nicht.</summary>
    private static List<AuditChange> Changes<T>(T entity, Action<T> change) where T : class
    {
        using var db = new BastionDbContext(new DbContextOptionsBuilder<BastionDbContext>().UseNpgsql("Host=127.0.0.1").Options);
        db.Attach(entity);
        change(entity);
        db.ChangeTracker.DetectChanges();
        return AuditChanges.Collect(db.ChangeTracker).Select(c => c.Change).ToList();
    }

    [Fact]
    public void Shows_old_and_new_value()
    {
        var changes = Changes(new CustomerEntity { Id = Guid.NewGuid(), Name = "Alt GmbH", City = "Berlin", Tags = ["a"] }, c => { c.Name = "Neu GmbH"; c.City = ""; c.Tags = ["a", "b"]; });
        Assert.Contains(new AuditChange("Name", "Alt GmbH", "Neu GmbH"), changes);
        Assert.Contains(changes, c => c is { Name: "Ort", Before: "Berlin" } && string.IsNullOrEmpty(c.After));
        Assert.Contains(changes, c => c is { Name: "Tags", Before: "a", After: "a, b" });
    }

    [Fact]
    public void Never_shows_passwords_notes_or_scripts()
    {
        List<AuditChange> all =
        [
            .. Changes(new CustomerEntity { Id = Guid.NewGuid(), Name = "A", Notes = "geheim-alt" }, c => c.Notes = "geheim-neu"),
            .. Changes(new UserEntity { Id = Guid.NewGuid(), Username = "anna", PasswordHash = "geheim-alt" }, u => u.PasswordHash = "geheim-neu"),
            .. Changes(new NetworkDeviceEntity { Id = Guid.NewGuid(), Name = "Router", Secrets = "geheim-alt" }, d => d.Secrets = "geheim-neu"),
            .. Changes(new CustomFieldEntity { Id = Guid.NewGuid(), Name = "Feld", ScriptWindows = "geheim-alt" }, f => f.ScriptWindows = "geheim-neu"),
            .. Changes(new CustomFieldEntity { Id = Guid.NewGuid(), Name = "Kennwort", Type = "password", DefaultValue = "geheim-alt" }, f => f.DefaultValue = "geheim-neu"),
        ];
        Assert.DoesNotContain(all, c => $"{c.Before}{c.After}".Contains("geheim"));
        Assert.Contains(new AuditChange("Notiz", "vorhanden", "geändert"), all);
        Assert.Contains(all, c => c.Name == "Zugangsdaten");
    }

    [Fact]
    public void Survives_storage()
    {
        var json = AuditChanges.ToJson([new("Name", "a", "b"), new("Gleich", "x", "x"), new("Lang", "", new string('x', 999))]);
        var read = AuditChanges.Parse(json);
        Assert.Equal(["Name", "Lang"], read.Select(c => c.Name));
        Assert.True(read[1].After!.Length < 320);
        Assert.Null(AuditChanges.ToJson([new("Leer", null, "")]));
        Assert.Empty(AuditChanges.Parse("{kaputt"));
    }

    [GeneratedRegex("<form[^>]*asp-page-handler=\"[A-Za-z]*(?:Delete|Remove|Purge|Revoke)[A-Za-z]*\"[^>]*>")]
    private static partial Regex DeleteForm();

    /// <summary>Jedes Löschen fragt vorher nach, auch künftig. In einem eigenen Fenster ist die Rückfrage das Fenster selbst.</summary>
    [Fact]
    public void Every_delete_asks_first()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Server"))) root = Path.GetDirectoryName(root)!;
        List<string> silent = [];
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "Bastion.Server", "Pages"), "*.cshtml", SearchOption.AllDirectories))
            silent.AddRange(DeleteForm().Matches(File.ReadAllText(file)).Select(m => m.Value).Where(f => !f.Contains("data-ask") && !f.Contains("data-confirm") && !f.Contains("modal-body") && !f.Contains("data-rd-remove") && !f.Contains("data-place-delete"))
                .Select(f => $"{Path.GetFileName(file)}: {f}"));
        Assert.Empty(silent);
    }

    [GeneratedRegex("<form [^>]*method=\"post\"[^>]*>.*?</form>", RegexOptions.Singleline)]
    private static partial Regex PostForm();

    [GeneratedRegex("<textarea|<select|<partial|<input (?![^>]*type=\"(hidden|password|file|submit)\")")]
    private static partial Regex Editable();

    /// <summary>
    /// Jedes Formular auf einer Seite merkt sich ungespeicherte Eingaben. Fenster (modal-body) macht dialogs.js von selbst.
    /// Ausgenommen: Anmeldung und Einrichtung, was sofort speichert, Zusätze mit einem Feld (Tags), Einmalcodes und der Aufruf eines Werkzeugs.
    /// </summary>
    [Fact]
    public void Every_form_on_a_page_keeps_a_draft()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Server"))) root = Path.GetDirectoryName(root)!;
        string[] pages = ["Login.cshtml", "LoginTwoFactor.cshtml", "LoginSso.cshtml", "LoginForgot.cshtml", "LoginReset.cshtml", "Setup.cshtml", "Tunnel.cshtml", "Log.cshtml", "Shell.cshtml", "_PermissionEditor.cshtml"];
        string[] fine = ["data-draft=", "modal-body", "requestSubmit()", "this.form.submit()", "data-av-auto", "data-av-internet", "tag-add", "\"Totp", "\"Recovery\"", "\"Password\"", "data-popup", "target=\"bastion-", "data-bg-restart", "data-rd-bulk", "role=\"switch\" onchange", "data-no-draft data-no-dirty", "data-place-show", "data-consent"];
        List<string> missing = [];
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "Bastion.Server", "Pages"), "*.cshtml", SearchOption.AllDirectories).Where(f => !pages.Contains(Path.GetFileName(f))))
            missing.AddRange(PostForm().Matches(File.ReadAllText(file)).Select(m => m.Value).Where(f => Editable().IsMatch(f) && !fine.Any(f.Contains)).Select(f => $"{Path.GetFileName(file)}: {f[..Math.Min(200, f.Length)]}"));
        Assert.Empty(missing);
    }
}
