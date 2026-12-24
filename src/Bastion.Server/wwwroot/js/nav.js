// Bastion RMM – Seitenleiste (Gruppen, Einklappen, zuletzt verwendete Geräte) und Dialog „Agent installieren“.
(() => {
    'use strict';
    const store = {
        get(k, d) { try { const v = localStorage.getItem(k); return v === null ? d : JSON.parse(v); } catch { return d; } },
        set(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); } catch { } },
    };
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

    // ---- Auf schmalen Bildschirmen ersetzt eine Auswahl das Menü des Inventars ----
    document.querySelector('[data-inf-pick]')?.addEventListener('change', e => { location.href = e.target.value; });

    // ---- Ganze Leiste ein- und ausklappen ----
    const html = document.documentElement;
    const collapseBtn = document.querySelector('[data-side-collapse]');
    const setSide = collapsed => {
        html.classList.toggle('side-collapsed', collapsed);
        try { localStorage.setItem('bastion.side', collapsed ? 'collapsed' : 'open'); } catch { }
        // Eingeklappt: Namen als Hinweis beim Darüberfahren.
        document.querySelectorAll('[data-tip-side]').forEach(e => { if (collapsed) e.dataset.tip = e.dataset.tipSide; else delete e.dataset.tip; });
        if (collapseBtn) {
            const label = collapsed ? 'Seitenleiste ausklappen' : 'Seitenleiste einklappen';
            collapseBtn.setAttribute('aria-label', label); collapseBtn.dataset.tip = label;
        }
    };
    if (collapseBtn) {
        setSide(html.classList.contains('side-collapsed'));
        collapseBtn.addEventListener('click', () => setSide(!html.classList.contains('side-collapsed')));
    }

    // ---- Gruppen ----
    const closed = new Set(store.get('bastion.nav.closed', []));
    document.querySelectorAll('[data-nav-group]').forEach(group => {
        const key = group.dataset.navGroup, btn = group.querySelector('[data-nav-group-toggle]');
        // Gruppe mit der aktiven Seite bleibt offen.
        const apply = () => {
            const isClosed = closed.has(key) && !group.querySelector('a.active');
            group.classList.toggle('closed', isClosed);
            btn.setAttribute('aria-expanded', String(!isClosed));
        };
        apply();
        btn.addEventListener('click', () => {
            if (html.classList.contains('side-collapsed')) { setSide(false); return; }
            if (group.classList.contains('closed')) closed.delete(key); else closed.add(key);
            store.set('bastion.nav.closed', [...closed]);
            if (closed.has(key) && group.querySelector('a.active')) { group.classList.add('closed'); btn.setAttribute('aria-expanded', 'false'); }
            else apply();
        });
    });

    // ---- Zuletzt verwendete Geräte (ab 0.39.0 im Benutzerprofil, auf jedem Rechner gleich) ----
    const recentBox = document.querySelector('[data-recent]');
    let recent = [];
    try { recent = JSON.parse(recentBox?.dataset.items || '[]'); } catch { recent = []; }
    const recentToken = recentBox?.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    async function recentChange(body) {
        try {
            const res = await fetch('/api/me/recent', { method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'application/json', RequestVerificationToken: recentToken }, body: JSON.stringify(body) });
            if (res.ok) { recent = await res.json(); renderRecent(); return true; }
        } catch { /* offline: Anzeige bleibt */ }
        return false;
    }
    // Einmalig die alte Liste aus dem Browser ins Profil übernehmen.
    const legacy = store.get('bastion.recent', null);
    if (recentBox && Array.isArray(legacy)) {
        const ids = legacy.filter(r => r && typeof r.id === 'string' && /^[0-9a-f-]{36}$/i.test(r.id)).map(r => r.id);
        // Erst nach erfolgreicher Übernahme löschen (sonst geht die Liste verloren, wenn man schnell weiterklickt).
        const done = () => { try { localStorage.removeItem('bastion.recent'); } catch { } };
        if (!recent.length && ids.length) recentChange({ op: 'import', import: ids }).then(ok => { if (ok) done(); }); else done();
    }
    const togglePin = r => { r.pinned = !r.pinned; renderRecent(); recentChange({ op: r.pinned ? 'pin' : 'unpin', id: r.id }); };
    const dropRecent = r => { recent = recent.filter(x => x.id !== r.id); renderRecent(); recentChange({ op: 'remove', id: r.id }); };
    function renderRecent() {
        if (!recentBox) return;
        const list = recentBox.querySelector('[data-recent-list]');
        const sorted = [...recent.filter(r => r.pinned), ...recent.filter(r => !r.pinned)];
        recentBox.hidden = sorted.length === 0;
        list.replaceChildren(...sorted.map(r => {
            const row = el('div', 'recent-item' + (r.pinned ? ' pinned' : '') + (location.pathname.toLowerCase() === (r.href ?? `/devices/${r.id}`) ? ' active' : ''));
            const a = el('a', 'recent-link');
            a.href = r.href ?? `/devices/${r.id}`;
            a.dataset.tipSide = r.name;
            a.append(bastionKind(r.look));
            const text = el('span', 'nav-label recent-text');
            text.append(el('span', 'recent-name', r.name));
            if (r.sub) text.append(el('span', 'recent-sub', r.sub));
            a.append(text);
            const pin = el('button', 'recent-btn' + (r.pinned ? ' on' : ''));
            pin.type = 'button'; pin.setAttribute('aria-label', r.pinned ? 'Lösen' : 'Anheften'); pin.dataset.tip = r.pinned ? 'Lösen' : 'Anheften';
            pin.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 4h6l-1 6 4 3H6l4-3zM12 13v7"/></svg>';
            pin.addEventListener('click', () => togglePin(r));
            const del = el('button', 'recent-btn');
            del.type = 'button'; del.setAttribute('aria-label', 'Entfernen'); del.dataset.tip = 'Aus der Liste entfernen';
            del.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg>';
            del.addEventListener('click', () => dropRecent(r));
            if (html.classList.contains('side-collapsed')) a.dataset.tip = r.name;
            // Dasselbe Menü wie in der Geräteliste (ab 0.70.2), dazu das Anheften.
            row.addEventListener('contextmenu', e => {
                if (e.shiftKey || !window.bastionDeviceMenu) return;
                e.preventDefault();
                const item = window.bastionMenu.item;
                window.bastionDeviceMenu({ id: r.id, name: r.name, site: r.site, platform: r.platform, online: r.online, acts: r.acts, net: r.net }, e.clientX, e.clientY,
                    [item('pin', 'M9 4h6l-1 6 4 3H6l4-3zM12 13v7', r.pinned ? 'Lösen' : 'Anheften') + item('drop', 'M6 6l12 12M18 6L6 18', 'Aus der Liste entfernen')], act => act === 'pin' ? togglePin(r) : dropRecent(r));
            });
            row.append(a, pin, del);
            return row;
        }));
    }
    renderRecent();

    // ---- Dialog „Agent installieren“ ----
    const dialog = document.querySelector('[data-install-dialog]');
    const openBtns = document.querySelectorAll('[data-install-open]');
    if (!dialog || !openBtns.length) return;
    const q = s => dialog.querySelector(s);
    const token = q('input[name="__RequestVerificationToken"]')?.value ?? '';
    const customerSel = q('[data-install-customer]'), siteSel = q('[data-install-site]'), daysInput = q('[data-install-days]');
    const downloadBtn = q('[data-install-download]'), showBtn = q('[data-install-show]'), errorBox = q('[data-install-error]');
    let options = null, result = null, resultKey = '';
    const combos = [customerSel, siteSel].map(s => window.bastionCombo(s, { placeholder: true }));
    const os = () => q('input[name="os"]:checked').value;
    const key = () => `${os()}|${siteSel.value}|${daysInput.value}`;

    dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));

    // Reiter „Deinstallieren“: dieselbe Wahl des Betriebssystems, aber ohne Token und Standort.
    const views = q('[data-install-views]'), quiet = q('[data-remove-quiet]');
    function showView(name) {
        views.querySelectorAll('button').forEach(b => { const on = b.dataset.view === name; b.classList.toggle('active', on); b.setAttribute('aria-selected', on); });
        dialog.querySelectorAll('[data-install-only]').forEach(x => x.hidden = name !== 'install');
        dialog.querySelectorAll('[data-remove-only]').forEach(x => x.hidden = name === 'install');
        q('#install-title').textContent = name === 'install' ? 'Agent installieren' : 'Agent deinstallieren';
        showError('');
    }
    function updateRemove() {
        const u = options?.uninstall?.[os()];
        if (!u) return;
        q('[data-remove-command]').textContent = quiet.checked ? u.quiet : u.command;
        q('[data-remove-hint]').textContent = os() === 'windows' ? 'In einer PowerShell auf dem Gerät ausführen, die als Administrator läuft.' : 'Im Terminal auf dem Gerät ausführen, sudo fragt nach dem Kennwort.';
        const file = q('[data-remove-file]');
        file.href = u.url.replace(/^https?:\/\/[^/]+/, '') + '?download=true'; file.setAttribute('download', u.fileName);
    }
    views.addEventListener('click', e => { const b = e.target.closest('button'); if (b) showView(b.dataset.view); });
    quiet.addEventListener('change', updateRemove);
    q('[data-remove-copy]').addEventListener('click', async e => {
        const b = e.currentTarget;
        try { await navigator.clipboard.writeText(q('[data-remove-command]').textContent); b.classList.add('copied'); setTimeout(() => b.classList.remove('copied'), 1200); }
        catch { showError('Kopieren ging nicht. Bitte den Text markieren und mit Strg+C kopieren.'); }
    });

    function updateArch() {
        updateRemove();
        const pk = (options?.packages || []).filter(p => p.os === os());
        const box = q('[data-install-arch]');
        box.className = 'install-note' + (pk.length ? '' : ' warn');
        box.textContent = pk.length
            ? `Das Skript wählt die passende Variante selbst: ${pk.map(p => p.arch).join(', ')}.`
            : 'Für dieses Betriebssystem liegt noch kein Agent-Paket auf dem Server.';
    }
    function updateButtons() {
        combos.forEach(c => c.sync());
        const d = Number(daysInput.value);
        const ok = !!siteSel.value && daysInput.value !== '' && d >= 0 && d <= (options?.maxDays || 365) && Number.isInteger(d);
        downloadBtn.disabled = !ok; showBtn.disabled = !ok;
        q('[data-install-days-label]').textContent = d === 0 && daysInput.value !== '' ? 'Tage (unbegrenzt gültig)' : d === 1 ? 'Tag' : 'Tage';
        if (result && resultKey !== key()) { q('[data-install-result]').hidden = true; result = null; }
    }
    function fillSites() {
        const c = options.customers.find(x => x.id === customerSel.value);
        siteSel.replaceChildren(el('option', '', c ? 'Standort wählen …' : 'Erst einen Kunden wählen'));
        siteSel.firstChild.value = '';
        if (c) for (const s of c.sites) { const o = el('option', '', s.name); o.value = s.id; siteSel.append(o); }
        siteSel.disabled = !c;
        if (c && c.sites.length >= 1) siteSel.value = c.sites[0].id;
        updateButtons();
    }
    // Vorauswahl eines Standorts (Knopf „Agent für diesen Standort“ oder alter Link /install?site=…).
    function preselect(siteId) {
        if (!options || !siteId) return;
        const c = options.customers.find(x => x.sites.some(s => s.id === siteId));
        if (!c) return;
        customerSel.value = c.id;
        fillSites();
        siteSel.value = siteId;
        updateButtons();
    }
    const openDialog = async e => {
        const siteId = e?.currentTarget?.dataset?.installSiteId || e?.siteId || '';
        showView('install');
        dialog.showModal();
        if (options) { preselect(siteId); return; }
        try {
            const res = await fetch('/install?handler=Options', { headers: { Accept: 'application/json' } });
            if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
            options = await res.json();
            customerSel.replaceChildren(el('option', '', options.customers.length ? 'Kunde wählen …' : 'Noch keine Kunden mit Standort angelegt'));
            customerSel.firstChild.value = '';
            for (const c of options.customers) { const o = el('option', '', c.name); o.value = c.id; customerSel.append(o); }
            if (options.customers.length === 1) { customerSel.value = options.customers[0].id; }
            fillSites();
            updateArch();
            preselect(siteId);
        } catch (err) { showError(err.message); }
    };
    document.addEventListener('click', e => { const b = e.target.closest('[data-install-open]'); if (b) openDialog({ currentTarget: b }); });
    // /?install=1 bzw. /?install=<Standort> öffnet den Dialog direkt (Ziel alter Links auf „Agent-Pakete“).
    const auto = new URLSearchParams(location.search).get('install');
    if (auto) {
        history.replaceState(null, '', location.pathname + location.search.replace(/[?&]install=[^&]*/, '').replace(/^&/, '?') + location.hash);
        openDialog({ siteId: /^[0-9a-f-]{36}$/i.test(auto) ? auto : '' });
    }
    customerSel.addEventListener('change', fillSites);
    siteSel.addEventListener('change', updateButtons);
    daysInput.addEventListener('input', updateButtons);
    dialog.querySelectorAll('input[name="os"]').forEach(r => r.addEventListener('change', () => { updateArch(); updateButtons(); }));

    function showError(text) { errorBox.textContent = text; errorBox.hidden = !text; }
    async function create() {
        if (result && resultKey === key()) return result;
        showError('');
        const res = await fetch('/install?handler=Create', {
            method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token },
            body: new URLSearchParams({ os: os(), site: siteSel.value, days: daysInput.value}),
        });
        if (!res.ok) { showError(res.status === 403 ? 'Keine Berechtigung für diesen Kunden.' : `Fehler ${res.status}`); return null; }
        result = await res.json(); resultKey = key();
        return result;
    }
    function render(r) {
        const set = (s, v) => q(s).textContent = v;
        const force = q('[data-install-force]').checked, quiet = q('[data-install-quiet]').checked;
        set('[data-install-oneliner]', r.commands[quiet ? (force ? 'quietForce' : 'quiet') : force ? 'force' : 'plain']);
        set('[data-install-url]', r.scriptUrl);
        set('[data-install-token]', r.token);
        set('[data-install-server]', r.server);
        set('[data-install-start]', force ? r.commands.startForce : r.commands.start);
        set('[data-install-script]', r.script);
        set('[data-install-expires]', r.expires ? `· gültig bis ${new Date(r.expires).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' })}` : '· unbegrenzt gültig');
        set('[data-install-hint]', quiet
            ? (os() === 'windows' ? 'Als Startskript des Computers oder als geplante Aufgabe mit dem Konto SYSTEM ausführen. ' : 'Als root ausführen. ') + 'Darf bei jedem Start laufen, ein fertiges Gerät bleibt unverändert. Dafür ein unbegrenzt gültiges Token wählen. Der Rückgabewert nennt das Ergebnis (0 = der Agent läuft).'
            : os() === 'windows'
            ? 'In einer PowerShell auf dem Gerät ausführen. Fehlen Administratorrechte, fragt das Skript per Benutzerkontensteuerung nach.'
            : 'Im Terminal auf dem Gerät ausführen, sudo fragt nach dem Kennwort.');
        q('[data-install-file]').href = r.downloadUrl;
        q('[data-install-file]').setAttribute('download', r.fileName);
        q('[data-install-result]').hidden = false;
        if (r.insecure) showError('Achtung: Die Server-Adresse beginnt nicht mit https://. Token und Agent gehen dann unverschlüsselt über das Netz.');
    }
    ['force', 'quiet'].forEach(x => q(`[data-install-${x}]`).addEventListener('change', () => { if (result) render(result); }));
    showBtn.addEventListener('click', async () => {
        showBtn.disabled = true;
        const r = await create();
        showBtn.disabled = false;
        if (r) { render(r); q('[data-install-result]').scrollIntoView({ behavior: 'smooth', block: 'nearest' }); }
    });
    downloadBtn.addEventListener('click', async () => {
        downloadBtn.disabled = true;
        const r = await create();
        downloadBtn.disabled = false;
        if (!r) return;
        render(r);
        const a = el('a'); a.href = r.downloadUrl; a.download = r.fileName; document.body.append(a); a.click(); a.remove();
    });
    dialog.querySelectorAll('[data-copy]').forEach(b => b.addEventListener('click', async () => {
        if (!result) return;
        const v = b.dataset.copy === 'script' ? result.script : b.parentElement.querySelector('code').textContent;
        try { await navigator.clipboard.writeText(v); b.classList.add('copied'); setTimeout(() => b.classList.remove('copied'), 1200); }
        catch { showError('Kopieren ging nicht. Bitte den Text markieren und mit Strg+C kopieren.'); }
    }));
})();

// Klick auf „Geräte“ in der Seitenleiste öffnet die Geräteliste ohne Filter.
// Die Sortierung bleibt erhalten.
document.addEventListener('click', e => {
    const a = e.target.closest('.side-nav a[href="/"], a.brand[href="/"]');
    if (!a || e.button !== 0) return;
    try {
        const key = 'bastion.devices.state';
        const old = JSON.parse(localStorage.getItem(key) || 'null');
        if (old) localStorage.setItem(key, JSON.stringify({ sort: old.sort, dir: old.dir }));
    } catch { }
});
