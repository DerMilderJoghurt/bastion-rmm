// Bastion RMM – Reiter Software, Rollen und Hyper-V auf der Geräteseite (Abfragen beim Agent).
(() => {
    'use strict';
    const root = document.querySelector('[data-inv]');
    if (!root) return;
    const kind = root.dataset.inv, base = root.dataset.base;
    const can = { uninstall: root.dataset.canUninstall === '1', control: root.dataset.canControl === '1', checkpoints: root.dataset.canCheckpoints === '1', console: root.dataset.canConsole === '1', logoff: root.dataset.canLogoff === '1', message: root.dataset.canMessage === '1' };
    const token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const $ = s => root.querySelector(s);
    const rows = $('[data-live-rows]'), stateEl = $('[data-live-state]'), filter = $('[data-live-filter]');
    if (!rows) return;
    const links = kind === 'hyperv' ? window.bastionVmLinks(root) : null;
    let items = [], busy = false;

    const fmtBytes = n => n == null || n < 0 ? '–' : n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(0)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(n < 104857600 ? 1 : 0).replace('.', bastionLang.comma)} MB` : `${(n / 1073741824).toFixed(1).replace('.', bastionLang.comma)} GB`;
    const fmtDate = d => d ? new Date(d + 'T00:00:00').toLocaleDateString(bastionLang.dates) : '—';
    const fmtTime = d => d ? new Date(d).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }) : '—';
    const fmtUptime = s => {
        if (!s) return '—';
        const d = Math.floor(s / 86400), h = Math.floor(s % 86400 / 3600), m = Math.floor(s % 3600 / 60);
        return d > 0 ? `${d} T ${h} h` : h > 0 ? `${h} h ${m} min` : `${m} min`;
    };
    const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; };
    const td = (text, cls) => el('td', cls, text ?? '—');

    async function get(handler, params = {}) {
        const q = new URLSearchParams({ handler, ...params });
        const res = await fetch(`${base}?${q}`, { headers: { Accept: 'application/json' } });
        if (!res.ok) throw new Error(res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}`);
        return res.json();
    }
    async function post(handler, params) {
        const res = await fetch(`${base}?handler=${handler}`, {
            method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params),
        });
        if (!res.ok) return { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        return res.json();
    }
    // Oben rechts; in offenen Dialogen bleibt die Meldung im Dialog (Dialoge liegen über allem).
    function toast(text, ok, where = root) {
        if (where === root || !where.closest('dialog')) { window.bastionToast(text, ok ? 'ok' : 'error', ok ? 5000 : 8000); return; }
        where.querySelectorAll(':scope > .live-toast').forEach(t => t.remove());
        const n = el('div', 'notice live-toast ' + (ok ? 'ok-box' : 'error-box'), text);
        where.prepend(n);
        setTimeout(() => n.remove(), ok ? 5000 : 9000);
    }
    function iconButton(label, path, fn, cls = '') {
        const b = el('button', 'icon-button ' + cls);
        b.type = 'button'; b.dataset.tip = label; b.setAttribute('aria-label', label);
        b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
        b.addEventListener('click', e => { e.stopPropagation(); fn(); });
        return b;
    }
    const Icons = {
        start: 'M8 5v14l11-7z', shutdown: 'M12 3v9M6.3 6.3a8 8 0 1 0 11.4 0', stop: 'M7 7h10v10H7z', pause: 'M8 5h3v14H8zM13 5h3v14h-3z',
        save: 'M5 4h11l3 3v13H5zM8 4v5h7V4M8 20v-6h8v6', console: 'M3 4h18v12H3zM8 20h8M12 16v4', restore: 'M4 12a8 8 0 1 0 2.3-5.7M4 4v5h5', trash: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
        uninstall: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', details: 'M12 8h.01M11 12h1v5h1M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z',
    };
    // Normal ist nach dem Namen. Alles andere sortiert der Spaltenkopf, siehe sort.js.
    const Usual = { roles: 'displayName', sessions: 'user' }[kind] ?? 'name';
    const usual = list => list.slice().sort((a, b) => String(a[Usual] ?? '').localeCompare(String(b[Usual] ?? ''), bastionLang.numbers, { sensitivity: 'base', numeric: true }));
    window.bastionSort.values(rows.closest('table'), (x, key) => x[key] ?? '', { installed: 'date', logon: 'date', uptime: 'dur', idleSeconds: 'dur', update: 'rank', version: 'ver' });
    const title = (text, shown) => $('[data-live-title]').textContent = `${text} (${shown}${shown !== items.length ? ` von ${items.length}` : ''})`;
    filter.addEventListener('input', () => { swFoot?.reset(); render(); });

    // ---- Software ----
    const Badges = { dpkg: 'outline', rpm: 'outline', flatpak: 'brand', snap: 'brand' };
    const SourceText = { msi: 'MSI', msi32: 'MSI (32 Bit)', exe: 'Setup', exe32: 'Setup (32 Bit)', dpkg: 'APT', rpm: 'RPM', flatpak: 'Flatpak', snap: 'Snap', apk: 'APK', opkg: 'OPKG', pkg: 'pkg', plugin: 'Plugin', homeassistant: 'Home Assistant', app: 'App', brew: 'Homebrew (Terminal)', cask: 'Homebrew (App)', agent: 'Bastion' };
    // Abgleich mit der Paketverwaltung (nur wenn das Gerät online ist; ab 0.22.0, Linux/macOS und „Aktualisieren“ ab 0.23.0).
    const appsWanted = root.dataset.apps === '1', windows = root.dataset.os === 'windows', canInstall = root.dataset.canInstall === '1';
    const MgrName = { winget: 'Winget', ...Object.fromEntries((window.bastionSources || []).map(s => [s.id, s.name])), apt: 'APT', dnf: 'DNF', zypper: 'Zypper', pacman: 'Pacman', apk: 'APK', opkg: 'OPKG', pkg: 'pkg', opnsense: 'OPNsense', homeassistant: 'Home Assistant', truenas: 'TrueNAS', plugin: 'Unraid', brew: 'Homebrew', cask: 'Homebrew', snap: 'Snap', flatpak: 'Flatpak', mau: 'Microsoft AutoUpdate', office: 'Office' };
    let apps = null, managers = [], extras = [], matches = new Map(), adopting = null, compared = new Set(), searching = false, queue = false;
    const Queue = window.bastionInstalls;
    const takeApps = d => { apps = d.apps || []; managers = d.managers || []; extras = d.extras || []; compared = new Set(d.compared || []); searching = !!d.job; queue = !!d.queue; matches = new Map((d.matches || []).map(c => [c.app, c])); };
    const swFoot = kind === 'software' ? window.bastionPaging.footerAfter(root.querySelector('.table-scroll'), 'software', () => render()) : null;
    const norm = v => (v || '').toLowerCase().replace(/[^a-z0-9]/g, '');
    function appMatch(s) {
        if (!apps || s.scope === 'user' && s.source !== 'flatpak') return null;
        const n = norm(s.name);
        // Linux/macOS: Software-Liste und Updates kommen aus derselben Paketdatenbank, der Name passt genau. Apps auf dem Mac tragen die Kennung aus Homebrew.
        if (!windows) return apps.find(a => s.id === `${a.source}|${a.id}`) || (s.source === 'app' ? apps.find(a => a.source === 'mau' && a.name === s.name) : ['cask', 'agent'].includes(s.source) ? null : apps.find(a => a.id === s.name || a.name === s.name)) || null;
        const own = matches.get(s.id);
        if (own?.managed) return apps.find(a => a.source === own.source && a.id.toLowerCase() === own.package.toLowerCase()) || null;
        // Kann Winget das Programm nicht aktualisieren, zählt der Vergleich mit den Paketquellen.
        if (own && !own.elsewhere) return null;
        return apps.find(a => { const an = norm(a.name.replace(/…$/, '')); return an === n || norm(a.id) === n || (an.length >= 8 && (n.startsWith(an) || an.startsWith(n) && n.length >= 8)); }) || null;
    }
    // Ohne Treffer aktuell: nur, was die Paketverwaltung auch kennt.
    const comparable = s => !windows && s.source !== 'agent' && (s.source !== 'app' || compared.has(s.id));
    // Mac-Apps ohne Homebrew: die neuere Version steht unter „Weitere Quellen“ im Reiter „Updates“.
    const extraFor = s => extras.find(x => x.app === s.id && x.available);
    async function loadApps() {
        try {
            const r = await get('Apps');
            if (r.ok) {
                takeApps(r.data);
                if (searching) setTimeout(loadApps, 5000);
                if (adopting && !searching) {
                    const failed = (r.data.failures || []).find(f => f.id === `takeover:${adopting.source}/${adopting.package}`);
                    toast(failed ? `${adopting.name}: ${failed.reason}` : `${adopting.name} läuft jetzt über ${MgrName[adopting.source]}.`, !failed);
                    adopting = null; load(true);
                }
                if (searching && !apps.length) { apps = null; return; }
                render();
            }
        } catch { /* Spalte bleibt leer */ }
    }
    if (appsWanted && kind === 'software') loadApps();
    // Nach einer Installation im Dialog neu abgleichen.
    // Solange die erste Prüfung läuft, ist die leere Liste kein Ergebnis und hieße für jedes Programm „Aktuell“.
    document.addEventListener('bastion:apps', e => { if (appsWanted && kind === 'software' && e.detail?.apps && !(e.detail.job && !e.detail.managers?.length)) { takeApps(e.detail); render(); } });
    function softwareMatches() {
        const q = filter.value.trim().toLowerCase(), scope = $('[data-inv-scope]').value;
        return usual(items).filter(s => (!q || [s.name, s.publisher, s.version, s.user, s.detail].some(v => (v || '').toLowerCase().includes(q))) && (!scope || s.scope === scope));
    }
    const swFilter = swFoot && window.bastionFilter.attach(rows.closest('table'), { items: softwareMatches, row: softwareRow, change: () => { swFoot.reset(); render(); } });
    function renderSoftware() {
        if (apps) items.forEach(s => { const m = appMatch(s); s.update = m ? (m.available ? 'a' : 'b') : extraFor(s) ? 'a' : matches.get(s.id)?.sure ? 'b' : comparable(s) ? 'b' : 'c'; });
        // Die Spalte „Update“ füllt sich nach und nach, ohne dass die Einträge neu kommen.
        swFilter.refresh();
        const list = swFilter.apply(softwareMatches());
        title('Software', list.length);
        rows.replaceChildren(...swFoot.slice(list).map(softwareRow));
        markedButton();
    }
    function softwareRow(s) {
        const tr = el('tr');
        const name = el('td');
        name.append(el('span', 'sw-name', s.name));
        if (s.detail) { const d = el('span', 'muted fine sw-path sw-detail', s.detail); d.dataset.tip = s.detail; name.append(d); };
        if (s.location) name.append(el('span', 'muted fine sw-path', s.location));
        const area = el('td');
        area.append(s.scope === 'user' ? el('span', 'badge warn', s.user ? `Nur ${s.user}` : 'Nur ein Benutzer') : 'Alle Benutzer');
        const act = el('td', 'live-actions ck-acts');
        const wanted = packageOf(s), coming = wanted && Queue?.find(wanted);
        if (Again?.may && s.source !== 'agent' && !coming) {
            const why = !appsWanted || !apps ? 'Die Paketquellen des Geräts sind noch nicht gelesen.' : Again.why(wanted);
            const b = iconButton(why || 'Neu installieren …', Again.Icon, () => { if (!why) Again.open([reinstallItem(s)]); }, why ? 'off' : '');
            b.setAttribute('aria-label', 'Neu installieren');
            act.append(b);
        } else if (coming && !coming.op.endsWith('upgrade')) act.append(Queue.mini(coming));
        const leaving = Queue?.find(s.id, true);
        if (leaving) act.append(Queue.mini(leaving));
        else if (can.uninstall && s.canUninstall) act.append(iconButton('Deinstallieren', Icons.uninstall, () => uninstall(s), 'danger'));
        const m = appsWanted ? appMatch(s) : null;
        const src = td(SourceText[s.source] || s.source, 'muted fine');
        if (Badges[s.source] !== undefined) src.replaceChildren(el('span', 'badge ' + Badges[s.source], SourceText[s.source].toUpperCase()));
        // Über eine Paketverwaltung erkannt: Badge statt Installationsart.
        if (m && windows) { src.replaceChildren(el('span', 'badge brand', (MgrName[m.source] || m.source).toUpperCase())); src.title = `${MgrName[m.source] || m.source}: ${m.id} · ${SourceText[s.source] || s.source || ''}`; }
        if (Again?.may) {
            const c = el('td', 'sel'), box = el('input'); box.type = 'checkbox'; box.checked = marked.has(s.id); box.disabled = !wanted || !Again.can(wanted); box.setAttribute('aria-label', `${s.name} auswählen`);
            if (box.disabled) c.dataset.tip = Again.why(wanted);
            box.addEventListener('change', () => { box.checked ? marked.add(s.id) : marked.delete(s.id); markedButton(); });
            c.append(box); tr.append(c);
        }
        tr.append(name, td(s.version, 'muted'), td(s.publisher), area, td(fmtDate(s.installed), 'muted'), td(s.sizeBytes ? fmtBytes(s.sizeBytes) : '—', 'num'), src);
        if (appsWanted) {
            const u = el('td');
            if (!apps) u.textContent = '…';
            else if (!m && matches.get(s.id)) u.append(matchCell(matches.get(s.id)));
            else if (!m && extraFor(s)) {
                const x = extraFor(s), box = el('span', 'inv-upd'), tab = document.querySelector('.tabs a[href*="tab=updates"]');
                box.append(el('span', 'badge upd', `↑ ${x.available}`));
                if (tab) { const a = el('a', 'button small secondary', 'Ansehen'); a.href = `${tab.getAttribute('href')}&view=extra`; box.append(a); }
                u.append(box); if (x.note) u.title = x.note;
            }
            else if (s.source === 'agent' || s.id === 'app|rmm.bastion.connect') u.append(el('span', 'muted fine', 'Über Bastion'));
            else if (!m && !comparable(s)) {
                if (searching) u.textContent = '…';
                else { u.append(el('span', 'badge outline', 'Nicht vergleichbar')); u.title = 'Für dieses Programm kennt keine der Quellen eine neueste Version.'; }
            }
            else if (m?.available) {
                const box = el('span', 'inv-upd');
                box.append(el('span', 'badge upd', `↑ ${m.available}`));
                const waits = Queue?.find(`${m.source}:${m.id}`, false, true);
                if (waits) box.append(Queue.badge(waits));
                else if (canInstall && window.bastionMay('software.install.upgrade') && window.bastionApps && m.source !== 'opnsense') {
                    const b = el('button', 'button small secondary', 'Aktualisieren'); b.type = 'button';
                    b.addEventListener('click', () => { b.disabled = true; window.bastionApps.upgrade(m.source, m.id, s.name); });
                    box.append(b);
                }
                u.append(box); u.title = m.source === 'opnsense' ? 'Die OPNsense aktualisiert sich nur im Ganzen. Das geht im Reiter „Updates“.' : `${MgrName[m.source] || m.source}: ${m.id}`;
            }
            else if (m?.note) { u.append(el('span', 'badge outline', 'Über Windows')); u.title = m.note; }
            else { u.append(el('span', 'muted fine', 'Aktuell')); if (m) u.title = `${MgrName[m.source] || m.source}: ${m.id}`; }
            tr.append(u);
        }
        tr.append(act);
        return tr;
    }
    // ---- Neu installieren (ab 0.80.0) ----
    /** Fehlt die Spalte mit den Kästchen im Kopf, installiert der Agent auf diesem System nichts. */
    const Again = kind === 'software' && $('[data-inv-all]') ? window.bastionReinstall : null, marked = new Set();
    /** „quelle:paket“, wenn eine Paketverwaltung das Programm kennt, sonst leer. */
    function packageOf(s) {
        const [pre, id] = (s.id || '').split('|');
        if (!windows && id) {
            const own = pre === 'dpkg' ? 'apt' : pre === 'rpm' ? managers.find(m => m === 'dnf' || m === 'zypper') : ['flatpak', 'snap', 'cask', 'brew', 'pacman'].includes(pre) ? pre : '';
            return own ? `${own}:${id}` : '';
        }
        const m = appsWanted ? appMatch(s) : null;
        return m && !m.note ? `${m.source}:${m.id}` : '';
    }
    const reinstallItem = s => ({ agent: base.split('/').pop(), package: packageOf(s), name: s.name });
    function markedButton() {
        const b = $('[data-inv-reinstall]'); if (!b) return;
        const list = items.filter(s => marked.has(s.id)), all = $('[data-inv-all]'), boxes = [...rows.querySelectorAll('tr:not(.cf-out) > td.sel input:not(:disabled)')];
        b.hidden = !list.length;
        b.querySelector('span').textContent = `${list.length} neu installieren`;
        all.checked = boxes.length > 0 && boxes.every(x => x.checked); all.disabled = !boxes.length;
    }
    $('[data-inv-reinstall]')?.addEventListener('click', async () => {
        const done = await Again.open(items.filter(s => marked.has(s.id)).map(reinstallItem));
        if (done?.some(x => x.ok)) { marked.clear(); render(); }
    });
    $('[data-inv-all]')?.addEventListener('change', e => { for (const x of rows.querySelectorAll('tr:not(.cf-out) > td.sel input:not(:disabled)')) if (x.checked !== e.target.checked) x.click(); });

    // Nicht über Chocolatey oder eine Erweiterung installiert, aber dort zu finden (Agent ab 0.69.0).
    function matchCell(c) {
        const box = el('span', 'inv-upd'), source = MgrName[c.source] || c.source;
        if (!c.sure) {
            const text = el('span', 'inv-unsure');
            text.append(el('span', 'badge outline', 'Zuordnung unsicher'), el('span', 'muted fine', `vielleicht „${c.title || c.package}“ ${c.version}`));
            box.append(text); box.title = `Aus ${source}. Bastion ist sich nicht sicher, ob es dasselbe Programm ist, und meldet deshalb kein Update.`;
        }
        else if (c.newer) { box.append(el('span', 'badge upd', `↑ ${c.version}`)); box.title = `${source}: ${c.package}`; }
        else { box.append(el('span', 'muted fine', 'Aktuell')); box.title = `Verglichen mit ${c.package} ${c.version} aus ${source}`; }
        const waits = Queue?.find(`takeover:${c.source}/${c.package}`);
        if (waits) box.append(Queue.badge(waits));
        else if (canInstall && window.bastionMay('software.install.source')) {
            const b = el('button', 'button small secondary', `In ${source} übernehmen`); b.type = 'button'; b.disabled = !queue && (searching || !!adopting);
            b.addEventListener('click', () => adopt(c, b));
            box.append(b);
        }
        return box;
    }
    async function adopt(c, b) {
        if (!await bastionConfirm(window.bastionTakeoverQuestion(c))) return;
        b.disabled = true;
        const r = await post('Updates', { op: 'extra', extra: `takeover:${c.source}/${c.package}`, name: c.name });
        toast(r.message, r.ok);
        if (!r.ok) { b.disabled = false; return; }
        if (Queue?.active) { Queue.refresh(); return; }
        adopting = c;
        setTimeout(loadApps, 1500);
    }
    async function uninstall(s) {
        if (!await bastionConfirm(`„${s.name}“ still deinstallieren?${Queue?.active ? '' : ' Das Gerät meldet sich erst, wenn die Deinstallation fertig ist (bis zu 10 Minuten).'}`)) return;
        setState(`${s.name}: wird deinstalliert …`, 'maint');
        let r = await post('Uninstall', { app: s.id, name: s.name });
        if (!r.ok && r.data) {
            // Weitere Pakete hängen daran (Linux). Entfernt wird erst, wenn auch die bestätigt sind.
            const others = r.data.split(',');
            setState('', '');
            if (!await bastionConfirm(`Ohne „${s.name}“ funktionieren diese Pakete nicht mehr und werden mit entfernt (${others.length}):`, { title: 'Weitere Pakete entfernen?', items: others, ok: 'Alle entfernen', danger: true })) { await load(true); return; }
            setState(`${s.name}: wird deinstalliert …`, 'maint');
            r = await post('Uninstall', { app: s.id, name: s.name, with: r.data });
        }
        if (r.ok && r.output && Queue) { setState('', ''); toast(r.message, true); Queue.refresh(); return; }
        if (r.ok || !r.report || !await window.bastionInstallError.open({ agent: base.split('/').pop(), job: r.report, wait: true, message: r.message })) toast(r.message, r.ok);
        await load(true);
    }

    // Fertiges verschwindet aus der Liste, ohne dass jemand neu lädt.
    if (kind === 'software') document.addEventListener('bastion:installs', e => {
        if (e.detail.done.length) { load(true); if (appsWanted) loadApps(); }
        else render();
    });

    // ---- Rollen ----
    const TypeText = { role: 'Rolle', roleservice: 'Rollendienst', feature: 'Feature' };
    const closed = new Set(), lower = v => (v || '').toLowerCase();
    const roleMatches = () => {
        const q = lower(filter.value.trim()), type = $('[data-inv-type]').value;
        return items.filter(r => (!q || [r.displayName, r.name, r.parent].some(v => lower(v).includes(q))) && (!type || r.type === type));
    };
    function roleRow(r) {
        const tr = el('tr'), t = el('td');
        t.append(el('span', 'badge ' + (r.type === 'role' ? 'brand' : r.type === 'roleservice' ? 'info' : ''), TypeText[r.type] || r.type));
        tr.append(td(r.displayName, 'sw-name'), td(r.name, 'mono fine'), t, td(r.parent, 'mono fine'));
        return tr;
    }
    const roleFilter = kind === 'roles' && window.bastionFilter.attach(rows.closest('table'), { items: roleMatches, row: roleRow, change: () => renderRoles() });
    /** Übergeordnetes → Kinder. Fehlt es in den Daten oder führt der Weg im Kreis, steht der Eintrag ganz oben. */
    function roleTree() {
        const byName = new Map(items.map(r => [lower(r.name), r])), children = new Map(), roots = [], parentOf = r => byName.get(lower(r.parent));
        for (const r of items) {
            const way = new Set([r]);
            let p = parentOf(r);
            while (p && !way.has(p)) { way.add(p); p = parentOf(p); }
            const parent = p === r ? null : parentOf(r);
            if (!parent) roots.push(r); else if (children.has(parent)) children.get(parent).push(r); else children.set(parent, [r]);
        }
        return { roots, children };
    }
    const typeRank = r => r.type === 'feature' ? 1 : 0;
    const roleSort = list => roleFilter.order(usual(list).sort((a, b) => typeRank(a) - typeRank(b)));
    function renderRoles() {
        const found = roleMatches(), hits = new Set(roleFilter.apply(found)), all = hits.size === items.length, { roots, children } = roleTree(), out = [];
        // Mit Suche oder Filter ist alles aufgeklappt, und das Übergeordnete eines Treffers bleibt blass stehen.
        const wanted = r => hits.has(r) || (children.get(r) || []).some(wanted);
        const add = (list, depth) => {
            for (const r of roleSort(list)) {
                if (!wanted(r)) continue;
                const tr = roleRow(r), kids = children.get(r) || [], name = tr.cells[0], text = el('span', null, r.displayName);
                name.classList.add('tree-cell'); name.style.setProperty('--depth', depth);
                tr.classList.toggle('tree-dim', !hits.has(r));
                if (kids.length) {
                    const shut = all && closed.has(r.name), b = el('button', 'tree-toggle');
                    b.type = 'button'; b.dataset.tree = r.name; b.disabled = !all; b.setAttribute('aria-expanded', String(!shut)); b.setAttribute('aria-label', shut ? `${r.displayName} aufklappen` : `${r.displayName} zuklappen`);
                    b.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6l6 6-6 6" /></svg>';
                    b.addEventListener('click', () => { shut ? closed.delete(r.name) : closed.add(r.name); renderRoles(); rows.querySelector(`[data-tree="${CSS.escape(r.name)}"]`)?.focus({ preventScroll: true }); });
                    name.replaceChildren(b, text);
                    out.push(tr);
                    if (!shut) add(kids, depth + 1);
                } else { name.replaceChildren(el('span', 'tree-toggle'), text); out.push(tr); }
            }
        };
        add(roots, 0);
        title('Rollen und Features', hits.size);
        const toggle = $('[data-tree-all]'), parents = [...children.keys()];
        toggle.hidden = !parents.length; toggle.disabled = !all;
        toggle.textContent = parents.some(r => !closed.has(r.name)) ? 'Alle zuklappen' : 'Alle aufklappen';
        rows.replaceChildren(...out);
    }
    if (kind === 'roles') $('[data-tree-all]').addEventListener('click', () => {
        const parents = items.filter(r => items.some(c => lower(c.parent) === lower(r.name)));
        if (parents.some(r => !closed.has(r.name))) parents.forEach(r => closed.add(r.name)); else closed.clear();
        renderRoles();
    });

    // ---- Hyper-V ----
    const StateText = { running: 'Läuft', off: 'Aus', paused: 'Angehalten', saved: 'Gespeichert', starting: 'Startet', stopping: 'Wird beendet', other: 'Unbekannt' };
    const StateCls = { running: 'ok', off: '', paused: 'warn', saved: 'info', starting: 'warn', stopping: 'warn', other: '' };
    const OpText = { start: 'starten', shutdown: 'herunterfahren', stop: 'ausschalten', pause: 'anhalten', resume: 'fortsetzen', save: 'Zustand speichern' };
    function vmButtons(vm, onDone) {
        const list = [];
        if (!can.control) return list;
        const Need = { start: 'start', resume: 'start', stop: 'kill' };
        const add = (op, label, icon, enabled, cls) => { if (!window.bastionMay('hyperv.control.' + (Need[op] ?? 'stop'))) return; const b = iconButton(label, icon, () => vmOp(vm, op, onDone), cls); b.disabled = !enabled || stand.offline; list.push(b); };
        const s = vm.state;
        add(s === 'paused' ? 'resume' : 'start', s === 'paused' ? 'Fortsetzen' : 'Starten', Icons.start, ['off', 'saved', 'paused'].includes(s));
        add('shutdown', 'Herunterfahren', Icons.shutdown, s === 'running');
        add('stop', 'Ausschalten', Icons.stop, ['running', 'paused', 'stopping'].includes(s), 'danger');
        add('pause', 'Anhalten', Icons.pause, s === 'running');
        add('save', 'Zustand speichern', Icons.save, s === 'running' || s === 'paused');
        return list;
    }
    async function vmOp(vm, op, onDone) {
        const confirmText = {
            shutdown: `„${vm.name}“ herunterfahren? Das Gastsystem wird ordentlich beendet.`,
            stop: `„${vm.name}“ ausschalten? Das ist wie Stecker ziehen, nicht gespeicherte Daten in der VM gehen verloren.`,
            save: `Zustand von „${vm.name}“ speichern? Die VM wird danach angehalten.`,
        }[op];
        if (confirmText && !await bastionConfirm(confirmText)) return;
        setState(`${vm.name}: ${OpText[op]} …`, 'maint');
        const r = await post('Vm', { vm: vm.id, op, vmName: vm.name });
        toast(r.message, r.ok, dialog?.open ? dialog.querySelector('.modal-body') : root);
        await load(true);
        if (onDone) await onDone();
    }
    function consoleButton(vm, label) {
        const b = iconButton(label, Icons.console, async () => { b.disabled = true; await openVmConsole(vm); b.disabled = vm.state !== 'running' || stand.offline; });
        b.disabled = vm.state !== 'running' || stand.offline;
        return b;
    }
    // Hyper-V-Konsole: vmconnect auf dem Host öffnen, dann die Fernwartung. Fenster, Tab oder Overlay gehen sofort auf (sonst blockt der Browser),
    // die Fernwartung startet erst, wenn vmconnect läuft.
    async function openVmConsole(vm) {
        const form = document.querySelector('form[data-popup][target^="bastion-remote-"]');
        if (!form) { toast('Für die Konsole fehlt dir das Recht „Fernwartung: Gerät steuern“.', false, dialog?.open ? dialog.querySelector('.modal-body') : root); return; }
        const win = bastionPopup.prepare(form.action, form.target, form.dataset.popup, form.closest('[data-popup-device]')?.dataset.popupName);
        setState(`${vm.name}: Konsole wird geöffnet …`, 'maint');
        const r = await post('Vm', { vm: vm.id, op: 'console', vmName: vm.name });
        toast(r.message, r.ok, dialog?.open ? dialog.querySelector('.modal-body') : root);
        if (r.ok) {
            // Damit Strg+V dort in die VM tippt.
            const vm = Object.assign(document.createElement('input'), { type: 'hidden', name: 'vm', value: 'true' });
            form.append(vm); form.submit(); vm.remove();
        } else win?.remove ? win.remove() : win?.close();
        load(true);
    }
    function renderVms() {
        const q = filter.value.trim().toLowerCase();
        const list = q ? items.filter(v => v.name.toLowerCase().includes(q)) : items;
        title('Virtuelle Maschinen', list.length);
        rows.replaceChildren(...usual(list).map(v => {
            const tr = el('tr', 'clickable');
            tr.sortItem = v;
            tr.dataset.rowDetails = '';
            tr.addEventListener('click', () => openVm(v));
            const st = el('td'); st.append(el('span', 'badge ' + StateCls[v.state], StateText[v.state] || v.state));
            const act = el('td', 'live-actions');
            act.append(...vmButtons(v));
            if (can.console) act.append(consoleButton(v, 'Konsole (vmconnect auf dem Host + Fernwartung)'));
            act.append(iconButton('Details', Icons.details, () => openVm(v)));
            const name = td('', 'vm-name'), device = links.row(v.id, v.name);
            name.append(el('span', 'sw-name', v.name));
            if (device) name.append(' ', device);
            tr.append(name, st, td(v.state === 'running' ? `${v.cpu} %` : '—', 'num'),
                td(v.memoryAssigned ? fmtBytes(v.memoryAssigned) : '—', 'num'), td(v.state === 'running' ? fmtUptime(v.uptime) : '—', 'num muted'),
                window.bastionSnaps.count(v.checkpoints, () => { openVm(v); showPane('checkpoints'); }), act);
            return tr;
        }));
    }

    // VM-Dialog
    const dialog = $('[data-vm-dialog]');
    let current = null;
    if (dialog) {
        dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));
        dialog.querySelectorAll('[data-vm-tab]').forEach(a => a.addEventListener('click', e => { e.preventDefault(); showPane(a.dataset.vmTab); }));
        dialog.querySelector('[data-vm-refresh]').addEventListener('click', () => current && loadVm(current.id));
        dialog.querySelector('[data-vm-checkpoint-form]')?.addEventListener('submit', async e => {
            e.preventDefault();
            if (!current) return;
            const input = dialog.querySelector('[data-vm-checkpoint-name]');
            const btn = e.target.querySelector('button'); btn.disabled = true;
            const r = await post('Vm', { vm: current.id, op: 'checkpoint', vmName: current.name, name: input.value.trim() });
            btn.disabled = false;
            toast(r.message, r.ok, dialog.querySelector('.modal-body'));
            if (r.ok) input.value = '';
            await loadVm(current.id);
            load(true);
        });
    }
    function showPane(name) {
        dialog.querySelectorAll('[data-vm-tab]').forEach(a => a.classList.toggle('active', a.dataset.vmTab === name));
        dialog.querySelectorAll('[data-vm-pane]').forEach(p => p.hidden = p.dataset.vmPane !== name);
    }
    function openVm(v) {
        current = v;
        dialog.querySelector('[data-vm-title]').textContent = v.name;
        dialog.querySelector('[data-vm-overview]').hidden = true;
        dialog.querySelector('[data-vm-loading]').hidden = false;
        dialog.querySelector('[data-vm-loading]').textContent = 'Lade …';
        dialog.querySelector('[data-vm-checkpoints]').replaceChildren();
        dialog.querySelector('[data-vm-tab=checkpoints]').textContent = 'Prüfpunkte';
        showPane('overview');
        renderVmHead(v);
        if (!dialog.open) dialog.showModal();
        loadVm(v.id);
    }
    function renderVmHead(v) {
        const badge = dialog.querySelector('[data-vm-state]');
        badge.className = 'badge ' + StateCls[v.state]; badge.textContent = StateText[v.state] || v.state;
        dialog.querySelector('[data-vm-actions]').replaceChildren(...[...vmButtons(v, () => loadVm(v.id)), ...can.console ? [consoleButton(v, 'Konsole')] : []].map(b => {
            b.classList.add('labeled'); b.append(el('span', '', b.dataset.tip)); return b;
        }), links.button(v.id) || '');
    }
    function facts(target, pairs) {
        target.replaceChildren(...pairs.filter(p => p[1] !== undefined).flatMap(([k, v]) => [el('dt', '', k), el('dd', '', v ?? '—')]));
    }
    async function loadVm(id) {
        try {
            const r = await get('Vm', { vm: id });
            if (current?.id !== id) return;
            if (!r.ok) { dialog.querySelector('[data-vm-loading]').textContent = r.message; return; }
            const x = r.data, vm = x.vm;
            current = vm;
            renderVmHead(vm);
            facts(dialog.querySelector('[data-vm-system]'), [
                ['Betriebssystem', x.guestOs], ['FQDN', x.guestName], ['Laufzeit', vm.state === 'running' ? fmtUptime(vm.uptime) : '—'],
                ['Generation', x.generation ? `Generation ${x.generation}` : null], ['Konfigurationsversion', x.version],
                ['Integrationsdienste', x.integration], ['Automatische Startaktion', x.autoStart],
            ]);
            facts(dialog.querySelector('[data-vm-cpu]'), [['Virtuelle Prozessoren', String(x.processors)], ['Auslastung', vm.state === 'running' ? `${vm.cpu} %` : '—']]);
            facts(dialog.querySelector('[data-vm-mem]'), [
                ['Zugewiesen', vm.memoryAssigned ? fmtBytes(vm.memoryAssigned) : '—'], ['Bedarf', vm.memoryDemand ? fmtBytes(vm.memoryDemand) : '—'],
                ['Beim Start', fmtBytes(x.memoryStartup)], ['Dynamischer Speicher', x.dynamicMemory ? `Ja (${fmtBytes(x.memoryMin)} bis ${fmtBytes(x.memoryMax)})` : 'Nein'],
            ]);
            const net = dialog.querySelector('[data-vm-net]');
            net.replaceChildren(...(x.network.length ? x.network.map(n => {
                const tr = el('tr');
                tr.sortItem = n;
                tr.append(td(n.name), td(n.switch), td(n.addresses.length ? n.addresses.join(', ') : '—', 'mono fine'), td(n.mac, 'mono fine'), td(n.vlan != null ? String(n.vlan) : '—'));
                return tr;
            }) : [emptyRow(5, 'Keine Netzwerkkarten')]));
            const disks = dialog.querySelector('[data-vm-disks]');
            disks.replaceChildren(...(x.disks.length ? x.disks.map(d => {
                const tr = el('tr');
                tr.sortItem = d;
                const file = td(d.path.split('\\').pop(), 'mono fine'); file.title = d.path;
                tr.append(file, td(d.controller), td([d.format, d.type].filter(Boolean).join(' · ') || '—'), td(d.size ? fmtBytes(d.size) : '—', 'num'), td(d.used ? fmtBytes(d.used) : '—', 'num'));
                return tr;
            }) : [emptyRow(5, 'Keine Festplatten')]));
            renderCheckpoints(x.checkpoints);
            const note = dialog.querySelector('[data-vm-loading]');
            note.hidden = !r.at; if (r.at) note.textContent = `Gerät offline, Stand der Inventarisierung ${fmtTime(r.at)}`;
            dialog.querySelector('[data-vm-overview]').hidden = false;
        } catch (e) { dialog.querySelector('[data-vm-loading]').textContent = e.message; }
    }
    function emptyRow(cols, text) { const tr = el('tr'); const c = el('td', 'muted', text); c.colSpan = cols; tr.append(c); return tr; }
    function renderCheckpoints(list) {
        const body = dialog.querySelector('[data-vm-checkpoints]');
        dialog.querySelector('[data-vm-tab=checkpoints]').textContent = `Prüfpunkte (${list.length})`;
        body.replaceChildren(...(list.length ? window.bastionSnaps.rows(list, { id: c => c.id, parent: c => c.parentId || list.find(p => p.name === c.parent)?.id, time: c => c.created }).map(entry => {
            const c = entry.item;
            if (!c) return window.bastionSnaps.now(entry, 4);
            const tr = el('tr');
            tr.sortItem = c;
            const act = el('td', 'live-actions');
            if (can.checkpoints) {
                act.append(window.bastionNeed('hyperv.checkpoints.restore', iconButton('Auf diesen Prüfpunkt zurücksetzen', Icons.restore, () => checkpointOp(c, 'restore'))),
                    window.bastionNeed('hyperv.checkpoints.delete', iconButton('Prüfpunkt löschen', Icons.trash, () => checkpointOp(c, 'deletecheckpoint'), 'danger')));
                act.querySelectorAll('button').forEach(b => { b.disabled = stand.offline; });
            }
            tr.append(window.bastionSnaps.cell(entry, c.name), td(fmtTime(c.created), 'muted'), td(c.parent, 'muted'), act);
            return tr;
        }) : [emptyRow(4, 'Keine Prüfpunkte')]));
    }
    async function checkpointOp(c, op) {
        const text = op === 'restore'
            ? `„${current.name}“ auf den Prüfpunkt „${c.name}“ zurücksetzen? Alles seit dem Prüfpunkt geht verloren.`
            : `Prüfpunkt „${c.name}“ löschen? Hyper-V führt die Differenzdatei im Hintergrund zusammen.`;
        if (!await bastionConfirm(text)) return;
        const r = await post('Vm', { vm: current.id, op, vmName: current.name, checkpoint: c.id, checkpointName: c.name });
        toast(r.message, r.ok, dialog.querySelector('.modal-body'));
        await loadVm(current.id);
        load(true);
    }

    // ---- Terminalserver (ab 0.46.0) ----
    const SessionState = { active: ['Aktiv', 'online'], connected: ['Verbunden', 'maint'], disconnected: ['Getrennt', 'offline'], other: ['Sonstiges', ''] };
    const LogoffIcon = 'M10 4H5v16h5M15 8l4 4-4 4M19 12H9';
    const leaving = new Set();
    function renderSessions() {
        const q = filter.value.trim().toLowerCase(), state = $('[data-inv-state]').value;
        const list = items.filter(s => (!q || [s.user, s.client].some(v => (v || '').toLowerCase().includes(q))) && window.bastionPick.has(state, s.state));
        title('Angemeldete Benutzer', list.length);
        rows.replaceChildren(...(list.length ? usual(list).map(s => {
            const tr = el('tr'), user = el('td'), st = el('td'), act = el('td', 'live-actions');
            tr.sortItem = s;
            user.append(el('strong', '', s.user));
            if (s.console) user.append(' ', el('span', 'badge', 'Konsole'));
            const [text, cls] = leaving.has(s.id) ? ['Wird abgemeldet …', 'maint'] : SessionState[s.state] || SessionState.other;
            st.append(el('span', 'status ' + cls, text));
            if (can.message) {
                const b = el('button', 'button secondary small', 'Nachricht senden');
                b.type = 'button'; b.dataset.noticeOpen = s.user; b.disabled = stand.offline;
                if (s.state === 'disconnected') b.dataset.tip = 'Die Sitzung ist getrennt. Die Nachricht erscheint erst nach dem Wiederverbinden.';
                b.insertAdjacentHTML('afterbegin', '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 5h16v11H8l-4 4z" /></svg> ');
                act.append(b);
            }
            if (can.logoff) {
                const b = el('button', 'button secondary small', 'Abmelden');
                b.type = 'button'; b.disabled = leaving.has(s.id) || stand.offline;
                b.insertAdjacentHTML('afterbegin', `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${LogoffIcon}" /></svg> `);
                b.addEventListener('click', () => logoff(s));
                act.append(b);
            }
            tr.append(user, st, td(fmtTime(s.logon), 'muted'), td(s.idleSeconds == null ? '—' : s.idleSeconds < 60 ? 'Keiner' : fmtUptime(s.idleSeconds)), td(s.client), td(s.id, 'num muted'), act);
            return tr;
        }) : [emptyRow(7, items.length ? 'Kein Benutzer passt zum Filter' : 'Niemand ist angemeldet')]));
    }
    async function logoff(s) {
        if (!await bastionConfirm(`${s.user} abmelden? Alle Programme dieser Sitzung werden beendet, nicht gespeicherte Arbeit geht verloren.`, { danger: true, ok: 'Abmelden' })) return;
        leaving.add(s.id); render();
        try {
            const r = await post('Logoff', { session: s.id, user: s.user });
            toast(r.message, r.ok);
        } catch { toast('Der Server antwortet nicht.', false); }
        leaving.delete(s.id);
        await load(true);
        render();
    }

    // ---- Laden ----
    async function load(refresh = false) {
        if (busy) return;
        busy = true;
        try {
            const r = await get({ software: 'Software', roles: 'Roles', sessions: 'Sessions', hyperv: 'Vms' }[kind], refresh ? { refresh: '1' } : {});
            if (!stand.show(r)) return;
            items = r.data || [];
            render();
            links?.open(items, openVm);
        } catch (e) { setState(e.message, ''); }
        finally { busy = false; }
    }
    function render() {
        if (kind === 'software') renderSoftware(); else if (kind === 'roles') renderRoles(); else if (kind === 'sessions') renderSessions(); else renderVms();
    }
    $('[data-inv-scope]')?.addEventListener('change', render);
    $('[data-inv-type]')?.addEventListener('change', render);
    $('[data-inv-state]')?.addEventListener('change', render);
    const stand = window.bastionStand({ root, setState, load, every: { sessions: 15000, hyperv: 10000 }[kind] });
    load();
})();
