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
        // Der Pfeil sitzt in der Mitte der Trennlinie. Kommt die Maus an die Linie, springt er zu ihr (ab 0.76.0).
        const side = collapseBtn.parentElement;
        let there = false;
        document.addEventListener('pointermove', e => {
            if (e.pointerType === 'touch') return;
            const box = side.getBoundingClientRect(), near = Math.abs(e.clientX - box.right) <= (there ? 22 : 14) && !e.target.closest?.('dialog');
            if (near) collapseBtn.style.setProperty('--at', `${Math.max(18, Math.min(box.height - 18, e.clientY - box.top))}px`);
            else if (there) collapseBtn.style.removeProperty('--at');
            there = near;
        }, { passive: true });
    }

    // ---- Gruppen ----
    const closed = new Set(store.get('bastion.nav.closed', []));
    bastionFresh.each('[data-nav-group]', group => {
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

    // ---- Die Leiste bleibt beim Seitenwechsel, wo sie war, und der offene Eintrag ist immer zu sehen (ab 0.98.0) ----
    const list = document.querySelector('.side-nav');
    if (list) {
        const show = () => {
            const a = list.querySelector('a.active');
            if (!a) return;
            const box = list.getBoundingClientRect(), at = a.getBoundingClientRect(), air = 32;
            if (at.top < box.top + air) list.scrollTop -= box.top + air - at.top;
            else if (at.bottom > box.bottom - air) list.scrollTop += at.bottom - box.bottom + air;
        };
        try { list.scrollTop = Number(sessionStorage.getItem('bastion.nav.top')) || 0; } catch { }
        show();
        // Die zuletzt verwendeten Geräte kommen erst weiter unten dazu, die Stelle von vorhin gibt es vorher noch nicht.
        queueMicrotask(() => { try { list.scrollTop = Number(sessionStorage.getItem('bastion.nav.top')) || 0; } catch { } show(); });
        list.addEventListener('scroll', () => { try { sessionStorage.setItem('bastion.nav.top', String(Math.round(list.scrollTop))); } catch { } }, { passive: true });
    }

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
    /**
     * Angeheftete lassen sich an der ganzen Zeile ziehen (ab 0.76.1): mit der Maus gedrückt halten und bewegen, mit dem Finger kurz halten. Ein Klick öffnet weiter das Gerät.
     */
    let dragging = false;
    function sortable(row, r, link) {
        const Far = 5, Hold = 350;
        // Sonst zieht der Browser die Adresse des Links.
        row.addEventListener('dragstart', e => e.preventDefault());
        row.addEventListener('pointerdown', down => {
            if (down.button || dragging || down.target.closest('button')) return;
            const items = [...row.parentElement.querySelectorAll('.recent-item.pinned')], touch = down.pointerType === 'touch';
            if (items.length < 2) return;
            const start = e => {
                off(); dragging = true;
                document.body.classList.add('recent-sorting');
                // Der Zeiger hat nach dem Greifen kein Ziel mehr unter sich, der Klick danach soll trotzdem nichts öffnen.
                const swallow = e => { e.preventDefault(); e.stopPropagation(); }, still = e => e.preventDefault();
                addEventListener('click', swallow, true); if (touch) addEventListener('touchmove', still, { passive: false });
                window.bastionSortDrag({ start: { target: link, clientY: down.clientY, pointerId: down.pointerId, button: 0, preventDefault() { e?.preventDefault(); } }, item: row, items, scroll: row.closest('.side-scroll, nav, aside'),
                    done(moved) {
                        dragging = false; document.body.classList.remove('recent-sorting');
                        setTimeout(() => removeEventListener('click', swallow, true)); removeEventListener('touchmove', still);
                        if (!moved) return;
                        const order = [...recentBox.querySelectorAll('.recent-item.pinned')].map(x => x.dataset.id), place = x => order.indexOf(x.id);
                        recent = [...recent.filter(x => x.pinned).sort((x, y) => place(x) - place(y)), ...recent.filter(x => !x.pinned)];
                        recentChange({ op: 'sort', order });
                    } });
            };
            const move = e => { if (e.pointerId !== down.pointerId) return; const far = Math.hypot(e.clientX - down.clientX, e.clientY - down.clientY) > Far; if (far) { if (touch) off(); else start(e); } };
            const timer = touch ? setTimeout(() => start(null), Hold) : 0;
            const off = () => { clearTimeout(timer); removeEventListener('pointermove', move); removeEventListener('pointerup', off); removeEventListener('pointercancel', off); };
            addEventListener('pointermove', move); addEventListener('pointerup', off); addEventListener('pointercancel', off);
        });
    }
    function renderRecent() {
        if (!recentBox || dragging) return;
        const list = recentBox.querySelector('[data-recent-list]');
        const sorted = [...recent.filter(r => r.pinned), ...recent.filter(r => !r.pinned)];
        recentBox.hidden = sorted.length === 0;
        list.replaceChildren(...sorted.map(r => {
            const row = el('div', 'recent-item' + (r.pinned ? ' pinned' : '') + (location.pathname.toLowerCase() === (r.href ?? `/devices/${r.id}`) ? ' active' : ''));
            row.dataset.id = r.id;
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
            if (r.pinned) sortable(row, r, a);
            return row;
        }));
    }
    renderRecent();
    bastionFresh.on('[data-recent]', box => { recent = JSON.parse(box.dataset.items || '[]'); renderRecent(); });

    // ---- „Das ist mein Computer“: Meldung, sobald die Installation ihn eingetragen hat (ab 0.108.0) ----
    // Auch wenn inzwischen eine andere Seite offen ist, deshalb merkt sich der Tab, worauf er wartet.
    const OwnKey = 'bastion-install-own';
    let ownTimer;
    const ownWaiting = () => { try { return JSON.parse(sessionStorage.getItem(OwnKey)) || []; } catch { return []; } };
    const ownStore = list => { try { list.length ? sessionStorage.setItem(OwnKey, JSON.stringify(list)) : sessionStorage.removeItem(OwnKey); } catch { /* privates Fenster */ } };
    async function checkOwn() {
        for (const id of ownWaiting()) {
            let r;
            try { const res = await fetch(`/api/connect/claims/${id}`, { cache: 'no-store' }); if (!res.ok || res.redirected) continue; r = await res.json(); } catch { continue; }
            if (r.state === 'waiting') continue;
            ownStore(ownWaiting().filter(x => x !== id));
            if (r.state === 'added') window.bastionToast?.(`${r.name} ist jetzt dein Computer. Eingetragen bei der Installation, Konto ${r.account}.`, 'ok', 10000);
            else if (r.state === 'refused') window.bastionToast?.('Der Computer ließ sich nach der Installation nicht eintragen. Füge ihn im Profil unter „Bastion Connect“ hinzu.', 'error', 10000);
        }
        clearTimeout(ownTimer);
        if (ownWaiting().length) ownTimer = setTimeout(checkOwn, 10000);
    }
    function watchOwn(id) { ownStore([...ownWaiting().filter(x => x !== id), id].slice(-5)); clearTimeout(ownTimer); ownTimer = setTimeout(checkOwn, 10000); }
    if (ownWaiting().length) checkOwn();

    // ---- Dialog „Agent installieren“ ----
    const dialog = document.querySelector('[data-install-dialog]');
    const openBtns = document.querySelectorAll('[data-install-open]');
    if (!dialog || !openBtns.length) return;
    const q = s => dialog.querySelector(s);
    const token = q('input[name="__RequestVerificationToken"]')?.value ?? '';
    const customerSel = q('[data-install-customer]'), siteSel = q('[data-install-site]'), daysInput = q('[data-install-days]');
    const downloadBtn = q('[data-install-download]'), showBtn = q('[data-install-show]'), errorBox = q('[data-install-error]');
    // Auf Firewalls und NAS gibt es meist kein sudo.
    const AsRoot = 'Als root auf dem Gerät ausführen, zum Beispiel über SSH. Auf der OPNsense geht es in der Shell (Punkt 8 im Menü), auf einer Synology vorher mit „sudo -i“ anmelden.';
    let options = null, result = null, resultKey = '';
    const combos = [customerSel, siteSel].map(s => window.bastionCombo(s, { placeholder: true }));
    const os = () => q('input[name="os"]:checked').value;
    // „Das ist mein Computer“ (ab 0.108.0): nur, wo auch Bastion Connect läuft.
    const ownRow = q('[data-install-own]'), ownInput = q('[data-install-mine]');
    const mine = () => !ownRow.hidden && ownInput.checked;
    const key = () => `${os()}|${siteSel.value}|${mine() ? 'mine' : daysInput.value}`;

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
        dialog.dataset.system = os();
        const u = options?.uninstall?.[os()];
        if (!u) return;
        q('[data-remove-command]').textContent = quiet.checked ? u.quiet : u.command;
        q('[data-remove-hint]').textContent = os() === 'windows' ? 'In einer PowerShell auf dem Gerät ausführen, die als Administrator läuft.' : os() === 'small' ? AsRoot : 'Im Terminal auf dem Gerät ausführen, sudo fragt nach dem Kennwort.';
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
            ? os() === 'homeassistant'
            ? 'Für Home Assistant OS, zum Beispiel auf Home Assistant Green, Yellow, Raspberry Pi, Mini-PC oder in einer VM. Der Agent läuft dort als App. Bei Home Assistant in einem eigenen Docker-Container gibt es keine Apps, nimm dort „Linux“ für das Gerät darunter.'
            : os() === 'small'
            ? 'Für OPNsense, pfSense, FreeBSD, OpenWrt, NAS von Synology, QNAP, Unraid und TrueNAS, Alpine und Linux ohne systemd. Der kleine Agent kann weniger als der große, zeigt dafür auch den Zustand der OPNsense und gibt das VPN ins Netz dahinter. Auf Linux mit systemd nimm „Linux“.'
            : `Das Skript wählt die passende Variante selbst: ${pk.map(p => p.arch).join(', ')}.`
            : 'Für dieses Betriebssystem liegt noch kein Agent-Paket auf dem Server.';
    }
    function updateButtons() {
        combos.forEach(c => c.sync());
        ownRow.hidden = !options?.mine || !['windows', 'linux', 'macos'].includes(os());
        const own = mine(), d = Number(daysInput.value);
        ownRow.classList.toggle('on', own);
        q('[data-install-own-on]').hidden = q('[data-install-fixed]').hidden = !own;
        q('[data-install-own-off]').hidden = q('[data-install-free]').hidden = own;
        const ok = !!siteSel.value && (own || daysInput.value !== '' && d >= 0 && d <= (options?.maxDays || 365) && Number.isInteger(d));
        downloadBtn.disabled = !ok; showBtn.disabled = !ok;
        q('[data-install-days-label]').textContent = d === 0 && daysInput.value !== '' ? 'Tage (unbegrenzt gültig)' : d === 1 ? 'Tag' : 'Tage';
        if (result && resultKey !== key()) { q('[data-install-result]').hidden = q('[data-app-result]').hidden = true; result = null; }
    }
    function fillSites() {
        const c = options.customers.find(x => x.id === customerSel.value);
        siteSel.replaceChildren(el('option', '', c ? 'Standort wählen …' : 'Erst einen Kunden wählen'));
        siteSel.firstChild.value = '';
        if (c) for (const s of c.sites) { const o = el('option', '', s.name); o.value = s.id; siteSel.append(o); }
        siteSel.disabled = !c;
        // Der Hauptsitz ist vorausgewählt (ab 0.111.0), ohne einen der erste Standort.
        if (c?.sites.length) siteSel.value = (c.sites.find(s => s.main) ?? c.sites[0]).id;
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
        // Beim Öffnen immer an, auch wenn es beim letzten Mal abgewählt war.
        quiet.checked = q('[data-install-quiet]').checked = true; updateRemove();
        ownInput.checked = false; updateButtons();
        if (result) render(result);
        dialog.showModal();
        if (options) { preselect(siteId); return; }
        try {
            const res = await fetch('/install?handler=Options', { headers: { Accept: 'application/json' } });
            if (!res.ok) throw new Error(res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}`);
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
    ownInput.addEventListener('change', updateButtons);
    dialog.querySelectorAll('input[name="os"]').forEach(r => r.addEventListener('change', () => { updateArch(); updateButtons(); }));

    function showError(text) { errorBox.textContent = text; errorBox.hidden = !text; }
    async function create() {
        if (result && resultKey === key()) return result;
        showError('');
        const res = await fetch('/install?handler=Create', {
            method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token },
            body: new URLSearchParams({ os: os(), site: siteSel.value, days: mine() ? 1 : daysInput.value, mine: mine() }),
        });
        if (!res.ok) { showError(res.status === 403 ? 'Keine Berechtigung für diesen Kunden.' : `Fehler ${res.status}`); return null; }
        result = await res.json(); resultKey = key();
        if (result.own) watchOwn(result.own);
        return result;
    }
    function render(r) {
        const set = (s, v) => q(s).textContent = v, until = r.expires ? `· gültig bis ${new Date(r.expires).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' })}` : '· unbegrenzt gültig';
        if (r.insecure) showError('Achtung: Die Server-Adresse beginnt nicht mit https://. Token und Agent gehen dann unverschlüsselt über das Netz.');
        if (r.app) {
            set('[data-app-expires]', until); set('[data-app-repository]', r.app.repository); set('[data-app-server]', r.server); set('[data-app-token]', r.token); set('[data-app-fingerprint]', r.app.fingerprint || '');
            q('[data-app-link]').href = r.app.addLink; q('[data-app-pinned]').hidden = !r.app.fingerprint; q('[data-app-result]').hidden = false;
            return;
        }
        const force = q('[data-install-force]').checked, quiet = q('[data-install-quiet]').checked;
        set('[data-install-oneliner]', r.commands[quiet ? (force ? 'quietForce' : 'quiet') : force ? 'force' : 'plain']);
        set('[data-install-url]', r.scriptUrl);
        set('[data-install-token]', r.token);
        set('[data-install-server]', r.server);
        set('[data-install-start]', force ? r.commands.startForce : r.commands.start);
        set('[data-install-script]', r.script);
        set('[data-install-expires]', until);
        set('[data-install-hint]', quiet
            ? (os() === 'windows' ? 'Geht von Hand in der PowerShell oder Eingabeaufforderung und unbeaufsichtigt als Startskript des Computers oder geplante Aufgabe mit dem Konto SYSTEM. Fehlen Administratorrechte, fragt das Skript per Benutzerkontensteuerung nach. '
                : os() === 'small' ? AsRoot + ' ' : 'Geht von Hand im Terminal, dort fragt sudo nach dem Kennwort, und unbeaufsichtigt als root. ')
                + 'Für den Einsatz bei jedem Start ein unbegrenzt gültiges Token wählen, ein fertiges Gerät bleibt unverändert. Der Rückgabewert nennt das Ergebnis (0 = der Agent läuft).'
            : os() === 'small' ? AsRoot
            : os() === 'windows'
            ? 'In einer PowerShell auf dem Gerät ausführen. Fehlen Administratorrechte, fragt das Skript per Benutzerkontensteuerung nach.'
            : 'Im Terminal auf dem Gerät ausführen, sudo fragt nach dem Kennwort.');
        q('[data-install-file]').href = r.downloadUrl;
        q('[data-install-file]').setAttribute('download', r.fileName);
        q('[data-install-result]').hidden = false;
    }
    ['force', 'quiet'].forEach(x => q(`[data-install-${x}]`).addEventListener('change', () => { if (result) render(result); }));
    showBtn.addEventListener('click', async () => {
        showBtn.disabled = true;
        const r = await create();
        showBtn.disabled = false;
        if (r) { render(r); q(r.app ? '[data-app-result]' : '[data-install-result]').scrollIntoView({ behavior: 'smooth', block: 'nearest' }); }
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

// Ein Klick im Menü öffnet die Seite ohne Filter, die Sortierung bleibt (Geräte seit 0.41, alle Seiten seit 0.76). Dasselbe gilt für Kacheln im Cockpit:
// Was dahinter steht, ist die ganze Liste oder der Filter im Link, nie der von neulich.
for (const kind of ['click', 'auxclick']) document.addEventListener(kind, e => {
    const a = e.target.closest('.sidebar a[href], a.ctile-title[href], a.cockpit-banner[href]');
    if (!a || e.button > 1) return;
    const path = new URL(a.href).pathname, user = document.body.dataset.user || '';
    const keep = (store, key, fields) => {
        const old = JSON.parse(store.getItem(key) || 'null');
        if (old) store.setItem(key, JSON.stringify(Object.fromEntries(fields.filter(f => old[f] !== undefined).map(f => [f, old[f]]))));
    };
    const forget = url => localStorage.removeItem(`bastion-view:${user}:${url}`);
    try {
        if (path === '/devices') { keep(localStorage, 'bastion.devices.state', ['sort', 'dir']); forget('/api/me/device-views'); }
        else if (path === '/customers') keep(sessionStorage, 'bastion.customers', ['sort']);
        else if (path === '/software-updates') keep(sessionStorage, 'bastion.swu.state', ['runs']);
        else if (path === '/security') keep(sessionStorage, 'bastion.vuln.all', []);
        else if (path === '/infrastructure') for (const key of Object.keys(localStorage).filter(k => k.startsWith('bastion.infra.'))) { keep(localStorage, key, ['sort', 'desc']); forget('/api/me/infrastructure-views/' + key.slice(14)); }
    } catch { /* ohne Speicher gibt es auch keine gemerkten Filter */ }
});
