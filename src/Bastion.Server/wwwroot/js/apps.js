// Bastion RMM – Dialog „Software installieren“ (ab 0.22.0; Detailansicht und Installationen mit Ausgabe ab 0.23.0).
(() => {
    'use strict';
    const dialog = document.querySelector('[data-apps-dialog]');
    if (!dialog) return;
    const base = dialog.dataset.base, canUninstall = dialog.dataset.canUninstall === '1';
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const $ = s => dialog.querySelector(s);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; };
    const toast = (text, ok) => window.bastionToast(text, ok ? 'ok' : 'error', ok ? 5000 : 8000);
    // Paketquellen aus Erweiterungen (ab 0.68.5).
    const Sources = window.bastionSources || [];
    const Names = { winget: 'Winget', ...Object.fromEntries(Sources.map(s => [s.id, s.name])), apt: 'APT', dnf: 'DNF', zypper: 'Zypper', pacman: 'Pacman', apk: 'APK', opkg: 'OPKG', pkg: 'pkg', opnsense: 'OPNsense', homeassistant: 'Home Assistant', truenas: 'TrueNAS', plugin: 'Unraid', brew: 'Homebrew', cask: 'Homebrew', snap: 'Snap', flatpak: 'Flatpak', mau: 'Microsoft AutoUpdate', flathub: 'Flathub', office: 'Office' };
    let offline = false, state = null, tab = null, timer = null, searchTimer = null, searchSeq = 0, lastError = null, detail = null;
    // Homebrew kennt zwei Arten von Paketen, beide stehen in einem Reiter (ab 0.80.0). Installiert wird immer mit der Art der Zeile.
    const groupOf = m => m === 'cask' ? 'brew' : m, inTab = m => groupOf(m) === tab, sources = () => (state?.managers || []).filter(inTab), sourceOf = a => a.source && inTab(a.source) ? a.source : tab;
    const Kind = { cask: ['App', 'brand', 'App mit Fenster, liegt danach im Ordner „Programme“'], brew: ['Terminal', 'dark', 'Programm oder Bibliothek fürs Terminal'] };
    let brewKind = '';
    const shown = a => tab !== 'brew' || !brewKind || sourceOf(a) === brewKind;
    const host = dialog.dataset.host || '';
    const seen = new Map();      // Installations-ID → zuletzt gesehener Status (für die Benachrichtigung am Ende)
    const Queue = window.bastionInstalls;
    const download = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3v12M7 10l5 5 5-5M4 21h16"/></svg>';
    const Stores = { flathub: 'Flathub', 'flathub-beta': 'Flathub Beta' }, storeName = r => Stores[r] || r;
    const OpDone = { appinstall: 'installiert', appupgrade: 'aktualisiert', appuninstall: 'deinstalliert' };
    const OpTitle = { appinstall: 'Installation', appupgrade: 'Aktualisierung', appuninstall: 'Deinstallation' };

    async function get(handler, params = {}) {
        const res = await fetch(`${base}?${new URLSearchParams({ handler, ...params })}`, { headers: { Accept: 'application/json' } });
        if (!res.ok) return { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        return res.json();
    }
    async function post(params) {
        const res = await fetch(`${base}?handler=Apps`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
        if (!res.ok) return { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        return res.json();
    }
    const trash = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3"/></svg>';
    const again = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${window.bastionReinstall.Icon}"/></svg>`;
    const refresh = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5"/></svg>';

    /**
     * Was über die Paketverwaltungen des Geräts bekannt ist: ready = mindestens eine da, checking = die Prüfung läuft noch,
     * unknown = nie geprüft oder gescheitert, none = geprüft und keine gefunden. Eine leere Liste allein heißt nicht „keine“.
     */
    function stageOf() {
        if ((state.managers || []).length) return 'ready';
        if (!state.supported) return 'none';
        if (['scan', 'appscan'].includes(state.job)) return 'checking';
        const lacks = m => (state.installable || []).includes(m);
        // Ob winget oder Homebrew fehlt, sieht der Agent bei jeder Abfrage nach. Linux ohne Paketverwaltung meldet er als nicht unterstützt.
        if (os === 'windows' ? lacks('winget') && Sources.every(s => lacks(s.id)) || state.scannedUtc : lacks('brew')) return 'none';
        // Eine Installation verdeckt die Suche, die daneben läuft.
        if (state.job) return 'checking';
        return os === 'windows' && !state.lastError && !offline ? 'none' : 'unknown';
    }
    const unknownText = () => state.lastError ? [`Die Prüfung der Paketverwaltung ist fehlgeschlagen: ${state.lastError}`, 'Mit „Neu laden“ prüfst du sie noch einmal.'] : ['Die Paketverwaltung dieses Geräts ist noch nicht geprüft.'];

    function render() {
        if (!state) return;
        const stage = stageOf();
        const managers = [...new Set((state.managers || []).map(groupOf))];
        if (!tab || !managers.includes(tab)) tab = managers[0] || null;
        const tabs = $('[data-apps-tabs]');
        tabs.replaceChildren(...managers.map(m => {
            const a = el('a', m === tab ? 'active' : ''); a.href = '#';
            const n = (state.apps || []).filter(x => groupOf(x.source) === m && x.available).length;
            a.append(Names[m] || m); if (n) a.append(' ', el('span', 'count-badge', String(n)));
            a.addEventListener('click', e => { e.preventDefault(); tab = m; found = []; $('[data-apps-q]').value = ''; $('[data-apps-results]').hidden = true; render(); });
            return a;
        }));
        tabs.hidden = !managers.length;
        const kinds = $('[data-apps-kind]');
        kinds.hidden = tab !== 'brew' || sources().length < 2 || !!detail;
        kinds.querySelectorAll('button').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.kind === brewKind)));
        // Mit Warteschlange (Agent ab 0.84.0) sperrt weder eine Suche noch eine Installation die Knöpfe.
        const busy = !!state.job && !state.queue;
        const q = $('[data-apps-q]');
        q.disabled = !tab;
        q.placeholder = tab && offline ? `Kennung des Pakets aus ${Names[tab]} genau eingeben` : tab ? `${Names[tab]} durchsuchen … (mindestens 2 Zeichen)` : stage === 'none' ? 'Auf dem Gerät ist keine Paketverwaltung vorhanden.' : stage === 'checking' ? 'Die Paketverwaltung wird geprüft …' : 'Die Paketverwaltung ist noch nicht geprüft.';
        $('[data-apps-hint]').hidden = !tab || !offline && q.value.trim().length >= 2;
        $('[data-apps-hint]').textContent = offline ? 'Das Gerät ist offline, eine Suche geht erst wieder online. Mit der genauen Kennung lässt sich ein Paket trotzdem vormerken, ebenso die Updates hier.' : 'Mindestens 2 Zeichen eingeben, um zu suchen.';
        $('[data-apps-refresh]').disabled = offline;
        renderInstallable(managers, busy, stage);
        const job = $('[data-apps-job]');
        job.hidden = !state.job;
        $('[data-apps-job-text]').textContent = state.jobMessage || '';
        renderInstalls();
        const list = (state.apps || []).filter(a => inTab(a.source) && shown(a) && a.available).sort((a, b) => (b.source === 'cask') - (a.source === 'cask'));
        $('[data-apps-upd-title]').textContent = stage === 'checking' || stage === 'unknown' ? 'Updates verfügbar' : `Updates verfügbar (${list.length})`;
        const box = $('[data-apps-updates]');
        if (!tab) { box.replaceChildren(...(stage === 'checking' ? ['Wird geprüft …'] : stage === 'unknown' ? unknownText() : ['Keine Paketverwaltung vorhanden.']).map(t => el('p', 'muted', t))); return; }
        if (!(state.apps || []).length && state.job) { box.replaceChildren(el('p', 'muted', 'Wird geprüft …')); return; }
        box.replaceChildren(...(list.length ? list.map(a => row(a, true)) : [el('p', 'muted', 'Alle Anwendungen sind aktuell.')]));
        // Updates, die winget zeigt, aber nicht einspielen kann (ab Agent 0.66.0).
        const other = (state.apps || []).filter(a => inTab(a.source) && shown(a) && a.note);
        if (other.length) box.append(el('h4', 'apps-other', `Nicht über ${Names[tab]} (${other.length})`), ...other.map(a => row(a, false)));
        box.querySelectorAll('button').forEach(b => b.disabled = busy);
    }

    // ---- Laufende und abgeschlossene Installationen mit Ausgabe ----
    function renderInstalls() {
        const jobs = state?.installs || [];
        const wrap = $('[data-apps-installs]'), list = $('[data-apps-install-list]');
        wrap.hidden = jobs.length === 0;
        Queue.cards(list, Queue.order(jobs), state.queue ? undefined : { drop: dismiss });
    }
    async function dismiss(j) {
        if (!await window.bastionConfirm('Eintrag aus der Liste löschen? Am Programm ändert sich nichts.')) return;
        const r = await post({ op: 'appdismiss', job: j.id });
        if (!r.ok) toast(r.message, false);
        load();
    }

    /** Benachrichtigung, sobald ein Auftrag fertig ist, den diese Seite hat laufen sehen. */
    function notify() {
        // Mit Warteschlange meldet es install-queue.js, auf jedem Reiter.
        if (state?.queue) return;
        for (const j of state?.installs || []) {
            const before = seen.get(j.id);
            if ((before === 'running' || before === 'queued') && (j.status === 'ok' || j.status === 'failed')) {
                const ok = j.status === 'ok';
                window.bastionToast(ok ? `${j.name} wurde über ${Names[j.manager] || j.manager} ${OpDone[j.op] || 'installiert'}.` : (j.message || 'Der Auftrag ist fehlgeschlagen.'),
                    ok ? 'ok' : 'error', ok ? 6000 : 10000, { title: `${OpTitle[j.op] || 'Installation'} ${ok ? 'erfolgreich' : 'fehlgeschlagen'}` });
            }
            if (seen.has(j.id) || j.status === 'running' || j.status === 'queued') seen.set(j.id, j.status);
        }
    }

    // ---- Detailansicht vor dem Installieren: Version und Konto ----
    const RunAsHint = {
        system: 'Läuft im Dienstkonto mit vollen Rechten. Standard, passt für die meisten Pakete (sie werden maschinenweit installiert).',
        user: 'Läuft als der am Bildschirm angemeldete Benutzer und installiert nur für ihn (winget „--scope user“). Nötig für Pakete, die es nur pro Benutzer gibt.',
    };
    // Was der Agent bei jedem Aufruf selbst setzt (AppManagers.CommandAsync).
    const Always = {
        winget: user => ['--silent', '--accept-source-agreements', '--accept-package-agreements', '--disable-interactivity', `--scope ${user ? 'user' : 'machine'}`],
        ...Object.fromEntries(Sources.filter(s => s.always.length).map(s => [s.id, () => s.always])),
    };
    function fixedHint() {
        const list = Always[detail.manager]($('[data-apps-runas]').value === 'user');
        $('[data-apps-fixed]').replaceChildren(`${Names[detail.manager]} bekommt immer: `, ...list.flatMap((x, i) => [i ? ' ' : '', el('code', '', x)]), '. Diese nicht erneut angeben.');
    }
    const install = () => offline ? 'Vormerken' : 'Installieren';
    async function openDetail(a) {
        const src = sourceOf(a);
        detail = { ...a, manager: src };
        $('[data-apps-detail-name]').replaceChildren(a.name, ...(Kind[src] ? [' ', kindBadge(src)] : []));
        $('[data-apps-detail-id]').textContent = a.id;
        $('[data-apps-detail-desc]').textContent = a.description || (a.version ? `Aktuelle Version ${a.version}` : '');
        const ver = $('[data-apps-version]');
        ver.replaceChildren(new Option('Neueste', ''));
        ver.disabled = !offline;
        const runAs = $('[data-apps-runas]');
        runAs.replaceChildren(new Option('System (Dienstkonto)', 'system'));
        if (tab === 'winget') runAs.append(new Option('Angemeldeter Benutzer', 'user'));
        runAs.value = 'system';
        $('[data-apps-runas-hint]').textContent = RunAsHint.system;
        $('[data-apps-extra-args]').value = '';
        const flat = tab === 'flatpak' || tab === 'snap';
        $('[data-apps-usual]').hidden = flat;
        $('[data-apps-flat]').hidden = !flat;
        if (flat) flatDetail(a);
        const always = Always[tab];
        $('[data-apps-args]').hidden = !always;
        if (always) fixedHint();
        $('[data-apps-do-install]').lastChild.textContent = ` ${install()}`;
        showDetail(true);
        if (offline || flat) return;
        const r = await get('AppVersions', { manager: src, package: a.id });
        if (detail?.id !== a.id || detail.manager !== src) return;
        if (r.ok && Array.isArray(r.data)) for (const v of r.data) ver.append(new Option(v, v));
        ver.disabled = false;
    }
    // Flatpak geht auch nur für einen Benutzer, Snap immer für alle (ab 0.70.4).
    function flatDetail(a) {
        const people = $('[data-apps-for]'), from = $('[data-apps-from]'), hint = $('[data-apps-flat-hint]');
        people.replaceChildren(new Option('Alle Benutzer', ''));
        if (tab === 'snap') {
            from.replaceChildren(new Option('Snap Store', ''));
            hint.textContent = 'Snaps gelten immer für alle Benutzer des Geräts.' + (a.classic ? ' Dieser Snap läuft ohne Abschottung und hat vollen Zugriff auf das System, Bastion fragt vor dem Installieren noch einmal nach.' : '');
        } else {
            const users = state.flatpak?.users || [], known = state.flatpak?.remotes || [];
            people.append(...users.map(u => new Option(u, u)));
            const remotes = (a.origin || '').split(',').filter(Boolean);
            from.replaceChildren(...(remotes.length ? remotes : known.length ? known : ['flathub']).map(r => new Option(storeName(r), r)));
            if ([...from.options].some(o => o.value === 'flathub')) from.value = 'flathub';
            hint.textContent = users.length ? `Statt für alle Benutzer geht es auch nur für einen, zum Beispiel ${users[0]}.` : 'Auf diesem Gerät gibt es gerade keinen einzelnen Benutzer zur Auswahl.';
        }
        for (const s of [people, from]) { s.disabled = s.options.length < 2; if (s.dataset.combo) window.bastionCombo(s).sync(); }
    }
    function showDetail(on) {
        $('[data-apps-detail]').hidden = !on;
        for (const s of ['[data-apps-search]', '[data-apps-results]', '[data-apps-installs]', '[data-apps-head]', '[data-apps-updates]', '[data-apps-hint]', '[data-apps-extra]', '[data-apps-kind]'])
            if (on) $(s).dataset.wasHidden = $(s).hidden ? '1' : '', $(s).hidden = true; else if ($(s).dataset.wasHidden !== undefined) { $(s).hidden = $(s).dataset.wasHidden === '1'; delete $(s).dataset.wasHidden; }
        if (!on) { detail = null; render(); }
    }
    async function enqueue(op, manager, a, version = '', runAs = 'system', extra = '', more = {}) {
        const r = await post({ op, package: `${manager}:${a.id}`, name: a.name || a.id, version, runAs, extra, ...more });
        if (!r.ok) { toast(r.message, false); return; }
        if (r.queued) { toast(r.message, true); return; }
        if (r.output) seen.set(r.output, 'queued');
        if (Queue.active) { toast(r.message, true); Queue.refresh(); }
        load();
    }
    // Fehlende Paket-Manager: großer Hinweis, wenn gar keiner da ist, sonst eine Zeile „Zusätzlich installierbar“.
    const ManagerInfo = {
        winget: ['wingetinstall', 'Paketverwaltung von Microsoft (App Installer), wird aus dem offiziellen Release auf GitHub installiert.',
            'winget auf diesem Gerät installieren? Das Paket kommt aus dem offiziellen Release von microsoft/winget-cli auf GitHub.'],
        ...Object.fromEntries(Sources.map(s => [s.id, ['sourceinstall', s.setupHint || 'Paketquelle aus einer Erweiterung.', `${s.name} auf diesem Gerät installieren? ${s.setupHint || ''}`]])),
        brew: ['brewinstall', 'Paketverwaltung für macOS, wird über das offizielle Installationspaket (.pkg) von GitHub installiert. Besitzer wird der angemeldete Benutzer.',
            'Homebrew auf diesem Mac installieren? Das Paket kommt aus dem offiziellen Release von Homebrew/brew auf GitHub.'],
        flathub: ['flathubinstall', 'Die übliche Quelle für Flatpaks.', 'Flathub auf diesem Gerät für alle Benutzer als Quelle einrichten?'],
    };
    const os = dialog.dataset.os;
    function installButton(m, busy, small) {
        const [op, , question] = ManagerInfo[m];
        const b = el('button', 'button ' + (small ? 'secondary small' : 'small'));
        b.type = 'button';
        b.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3v12M7 10l5 5 5-5M4 21h16"/></svg>';
        b.append(small ? ' ' + Names[m] : ' Jetzt installieren');
        b.disabled = busy;
        b.addEventListener('click', () => run(op, null, question, m));
        return b;
    }
    function renderInstallable(managers, busy, stage) {
        const installable = state.supported ? (state.installable || []) : [];
        const missing = $('[data-apps-missing]');
        missing.hidden = stage !== 'none' || !state.supported || !window.bastionMay('software.install.manager');
        if (!missing.hidden) {
            const need = os === 'windows' ? ['winget', ...Sources.map(s => s.name)].join(' oder ') : os === 'macos' || os === 'osx' ? 'Homebrew' : 'apt, dnf, zypper oder pacman';
            $('[data-apps-missing-text]').textContent = `Damit Bastion Software installieren und aktualisieren kann, braucht das Gerät ${need}. `
                + (installable.length ? 'Folgendes lässt sich hier nachinstallieren:' : 'Auf diesem Gerät lässt sich gerade nichts davon nachinstallieren.');
            $('[data-apps-missing-list]').replaceChildren(...installable.map(m => {
                const r = el('div', 'apps-missing-row');
                const info = el('div', 'apps-info');
                info.append(el('strong', '', Names[m] || m), el('span', 'fine muted', ManagerInfo[m][1]));
                r.append(info, installButton(m, busy, false));
                return r;
            }));
            if (os === 'windows' && !installable.includes('winget')) $('[data-apps-missing-list]').append(el('p', 'fine', 'winget braucht Windows 10 1809, Windows Server 2019 oder neuer.'));
        }
        const extra = $('[data-apps-extra]');
        const rest = installable.filter(m => ManagerInfo[m]);
        extra.hidden = !['ready', 'unknown'].includes(stage) || rest.length === 0 || !window.bastionMay('software.install.manager');
        extra.replaceChildren(document.createTextNode(rest.length === 1 && rest[0] === 'flathub' ? 'Flathub, die übliche Quelle für Flatpaks, fehlt auf diesem Gerät. Einrichten:' : 'Zusätzlich installierbar:'), ...rest.map(m => installButton(m, busy, true)));
    }
    function kindBadge(src) { const [text, cls, tip] = Kind[src], b = el('span', 'badge ' + cls, text); b.dataset.tip = tip; return b; }
    function row(a, update) {
        const r = el('div', 'apps-row');
        const info = el('div', 'apps-info');
        const src = sourceOf(a), title = el('strong', '', a.name);
        if (Kind[src]) title.append(' ', kindBadge(src));
        info.append(title);
        const known = (state.apps || []).some(x => x.source === src && x.id.toLowerCase() === a.id.toLowerCase());
        const sub = el('span', 'muted fine');
        if (update) { sub.append(`Installiert: ${a.version} → `, el('span', 'badge info', a.available)); }
        else if (a.note) sub.append(`Installiert: ${a.version}. ${a.note}`);
        else sub.append([a.id !== a.name ? a.id : '', a.origin ? '' : a.version, a.description].filter(Boolean).join(' · '));
        info.append(sub);
        r.append(info);
        if (!update && a.origin) r.append(el('span', 'muted fine apps-origin', [a.version, a.origin.split(',').map(x => storeName(x.trim())).join(', ')].filter(Boolean).join(' · ')));
        const act = el('div', 'apps-actions');
        if (update) {
            const waits = Queue.find(`${src}:${a.id}`, false, true);
            if (waits) act.append(Queue.badge(waits));
            else if (src !== 'opnsense' && window.bastionMay('software.install.upgrade')) {
                const b = el('button', 'button small'); b.type = 'button'; b.innerHTML = refresh + ' Aktualisieren';
                b.addEventListener('click', () => { b.disabled = true; enqueue('appupgrade', src, a); });
                act.append(b);
            }
        } else if (!a.note) {
            const installed = a.installed || known;
            if (installed) act.append(el('span', 'badge ok', 'Installiert'));
            else {
                const b = window.bastionNeed('software.install.new', el('button', 'icon-button')); b.type = 'button'; b.innerHTML = download; b.dataset.tip = 'Installieren …'; b.setAttribute('aria-label', 'Installieren');
                // Der ganze Eintrag öffnet die Installation (ab 0.89.1), der Knopf bleibt für die Tastatur. Markierter Text ist kein Klick.
                r.classList.add('pick');
                r.addEventListener('click', () => { if (!r.contains(getSelection().anchorNode) || getSelection().isCollapsed) openDetail(a); });
                act.append(b);
            }
        }
        if (!a.note && (update || a.installed || known) && !Queue.find(`${src}:${a.id}`, false, true) && window.bastionReinstall.may) {
            const item = { agent: location.pathname.split('/').pop(), package: `${src}:${a.id}`, name: a.name || a.id }, no = window.bastionReinstall.why(item.package);
            const b = el('button', 'icon-button'); b.type = 'button'; b.innerHTML = again; b.dataset.tip = no || 'Neu installieren …'; b.setAttribute('aria-label', 'Neu installieren'); b.classList.toggle('off', !!no);
            if (!no) b.addEventListener('click', () => window.bastionReinstall.open([item]).then(r => { if (r) load(); }));
            act.append(b);
        }
        if (canUninstall && (update || a.installed || known)) {
            const d = el('button', 'icon-button danger'); d.type = 'button'; d.innerHTML = trash; d.dataset.tip = 'Deinstallieren'; d.setAttribute('aria-label', 'Deinstallieren');
            d.addEventListener('click', async () => { if (await bastionConfirm(`„${a.name}“ deinstallieren?`)) enqueue('appuninstall', src, a); });
            act.append(d);
        }
        r.append(act);
        return r;
    }
    async function run(op, a, question, manager = '') {
        if (question && !await bastionConfirm(question)) return;
        const r = await post({ op, package: a ? `${tab}:${a.id}` : manager, name: a?.name || '' });
        toast(r.message, r.ok);
        if (r.ok) { $('[data-apps-q]').value = ''; $('[data-apps-results]').hidden = true; }
        setTimeout(load, 800);
    }
    async function search() {
        const q = $('[data-apps-q]').value.trim(), box = $('[data-apps-results]');
        if (q.length < 2 || !tab) { box.hidden = true; return; }
        const seq = ++searchSeq;
        if (offline) { box.hidden = false; box.replaceChildren(...(/^[\w.+@/-]+$/.test(q) ? sources().filter(m => shown({ source: m })).sort((a, b) => (b === 'cask') - (a === 'cask')).map(m => row({ id: q, name: q, source: m, description: 'Das Gerät prüft die Kennung erst beim Installieren.' }, false)) : [el('p', 'muted', 'Eine Kennung enthält keine Leerzeichen, zum Beispiel 7zip.7zip bei Winget oder 7zip bei APT.')])); return; }
        box.hidden = false; box.replaceChildren(el('p', 'muted', 'Suche …'));
        // Bei Homebrew beide Arten auf einmal, Apps zuerst. Was nicht antwortet, steht als Hinweis darunter.
        const from = [...sources()].sort((a, b) => (b === 'cask') - (a === 'cask'));
        const parts = await Promise.all(from.map(m => get('AppSearch', { manager: m, q }).then(r => ({ m, r }), () => ({ m, r: { ok: false, message: 'Der Server ist nicht erreichbar.' } }))));
        if (seq !== searchSeq) return;
        const failed = parts.filter(x => !x.r.ok);
        if (failed.length === parts.length) { found = []; box.replaceChildren(el('p', 'muted', failed[0]?.r.message || 'Nichts gefunden.')); return; }
        found = parts.flatMap(({ m, r }) => r.ok ? (r.data || []).map(h => ({ ...h, source: m })) : []);
        missed = failed.map(x => `${Kind[x.m]?.[0] || Names[x.m]}: ${x.r.message}`);
        showHits();
    }
    let found = [], missed = [], installedKeys = '';
    function showHits() {
        const box = $('[data-apps-results]'), hits = found.filter(shown);
        if (!hits.length && tab === 'flatpak') load();
        box.replaceChildren(...(hits.length ? hits.map(h => row(h, false)) : [el('p', 'muted', 'Nichts gefunden.')]), ...missed.map(t => el('p', 'muted fine', t)));
    }
    async function load() {
        clearTimeout(timer);
        const r = await get('Apps');
        if (r.ok) {
            state = r.data;
            offline = r.online === false;
            if (offline) { state.job = null; state.lastError = null; state.installs = []; }
            if (state.lastError && !state.job && state.lastError !== lastError) toast(state.lastError, false);
            lastError = state.lastError;
            notify();
            if (!detail) render();
            // Hat das Gerät inzwischen neu gesucht, stimmt „Installiert“ in den Treffern vielleicht nicht mehr.
            const now = (state.apps || []).map(x => `${x.source}:${x.id}`).sort().join('\n');
            if (now !== installedKeys && !detail && !offline && found.length && !$('[data-apps-results]').hidden) showHits();
            installedKeys = now;
            document.dispatchEvent(new CustomEvent('bastion:apps', { detail: state }));
        }
        else $('[data-apps-updates]').replaceChildren(el('p', 'muted', r.message));
        const active = (state?.installs || []).some(j => j.status === 'running' || j.status === 'queued');
        // Läuft etwas, weiter nachsehen (auch bei geschlossenem Dialog, für die Benachrichtigung am Ende).
        if (active) timer = setTimeout(load, 1500);
        else if (dialog.open) timer = setTimeout(load, state?.job ? 3000 : 30000);
    }

    document.addEventListener('bastion:installs', () => { if (dialog.open) load(); });
    bastionFresh.each('[data-apps-open]', b => b.addEventListener('click', () => {
        b.closest('details')?.removeAttribute('open');
        dialog.showModal();
        load();
    }));
    dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));
    dialog.addEventListener('close', () => { if (detail) showDetail(false); if (!(state?.installs || []).some(j => j.status === 'running' || j.status === 'queued')) clearTimeout(timer); });
    dialog.querySelectorAll('[data-apps-back]').forEach(b => b.addEventListener('click', () => showDetail(false)));
    $('[data-apps-runas]').addEventListener('change', e => { $('[data-apps-runas-hint]').textContent = RunAsHint[e.target.value] || ''; if (detail && Always[detail.manager]) fixedHint(); });
    $('[data-apps-do-install]').addEventListener('click', async () => {
        if (!detail) return;
        const d = detail, extra = Always[d.manager] ? $('[data-apps-extra-args]').value.trim() : '';
        if (d.manager === 'flatpak') {
            const user = $('[data-apps-for]').value, from = $('[data-apps-from]').value;
            showDetail(false);
            await enqueue('appinstall', 'flatpak', user ? { id: `${d.id}@${user}`, name: `${d.name} (${user})` } : d, '', 'system', '', { from });
            return;
        }
        if (d.manager === 'snap') {
            if (d.classic && !await bastionConfirm(`„${d.name}“ läuft ohne Abschottung (classic) und hat danach vollen Zugriff auf das System, wie ein normales Programm. Trotzdem installieren?`, { ok: 'Installieren', danger: true })) return;
            showDetail(false);
            await enqueue('appinstall', 'snap', d, '', 'system', '', d.classic ? { classic: 'true' } : {});
            return;
        }
        showDetail(false);
        $('[data-apps-q]').focus();
        await enqueue('appinstall', d.manager, d, $('[data-apps-version]').value, $('[data-apps-runas]').value, extra);
    });
    // Für den Reiter „Software“: Update direkt aus der Tabelle installieren, Ausgabe im Dialog.
    window.bastionApps = {
        upgrade: async (manager, id, name) => {
            // Ohne Warteschlange zeigt nur der Dialog, wie weit es ist.
            if (!Queue.active && !dialog.open) dialog.showModal();
            if (manager) tab = groupOf(manager);
            await enqueue('appupgrade', manager, { id, name });
        },
    };
    dialog.querySelectorAll('[data-apps-kind] button').forEach(b => b.addEventListener('click', () => {
        brewKind = b.dataset.kind; render();
        if (offline) search(); else if (!$('[data-apps-results]').hidden && found.length) showHits();
    }));
    $('[data-apps-refresh]').addEventListener('click', () => post({ op: 'appscan' }).then(r => { toast(r.message, r.ok); setTimeout(load, 800); }));
    $('[data-apps-q]').addEventListener('input', e => { $('[data-apps-hint]').hidden = !offline && e.target.value.trim().length >= 2; clearTimeout(searchTimer); searchTimer = setTimeout(search, 800); });
})();
