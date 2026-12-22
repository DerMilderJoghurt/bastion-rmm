// Bastion RMM – Dialog „Software installieren“ (winget, Chocolatey; ab 0.22.0).
(() => {
    'use strict';
    const dialog = document.querySelector('[data-apps-dialog]');
    if (!dialog) return;
    const base = dialog.dataset.base, canUninstall = dialog.dataset.canUninstall === '1';
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const $ = s => dialog.querySelector(s);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; };
    const toast = (text, ok) => window.bastionToast(text, ok ? 'ok' : 'error', ok ? 5000 : 8000);
    const Names = { winget: 'Winget', choco: 'Chocolatey', apt: 'APT', dnf: 'DNF', zypper: 'Zypper', pacman: 'Pacman', brew: 'Homebrew', cask: 'Homebrew-Apps' };
    let state = null, tab = null, timer = null, searchTimer = null, searchSeq = 0, lastError = null;

    async function get(handler, params = {}) {
        const res = await fetch(`${base}?${new URLSearchParams({ handler, ...params })}`, { headers: { Accept: 'application/json' } });
        if (!res.ok) return { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        return res.json();
    }
    async function post(params) {
        const res = await fetch(`${base}?handler=Apps`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
        if (!res.ok) return { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        return res.json();
    }
    const trash = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3"/></svg>';
    const refresh = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5"/></svg>';

    function render() {
        if (!state) return;
        const managers = state.managers || [];
        if (!tab || !managers.includes(tab)) tab = managers[0] || null;
        const tabs = $('[data-apps-tabs]');
        tabs.replaceChildren(...managers.map(m => {
            const a = el('a', m === tab ? 'active' : ''); a.href = '#';
            const n = (state.apps || []).filter(x => x.source === m && x.available).length;
            a.append(Names[m] || m); if (n) a.append(' ', el('span', 'count-badge', String(n)));
            a.addEventListener('click', e => { e.preventDefault(); tab = m; $('[data-apps-q]').value = ''; $('[data-apps-results]').hidden = true; render(); });
            return a;
        }));
        const busy = !!state.job;
        const q = $('[data-apps-q]');
        q.disabled = !tab;
        q.placeholder = tab ? `${Names[tab]} durchsuchen … (mindestens 2 Zeichen)` : 'Weder winget noch Chocolatey ist auf dem Gerät vorhanden.';
        $('[data-apps-hint]').hidden = !tab;
        renderInstallable(managers, busy);
        const job = $('[data-apps-job]');
        job.hidden = !busy;
        $('[data-apps-job-text]').textContent = state.jobMessage || '';
        const list = (state.apps || []).filter(a => a.source === tab && a.available);
        $('[data-apps-upd-title]').textContent = `Updates verfügbar (${list.length})`;
        const box = $('[data-apps-updates]');
        if (!tab) { box.replaceChildren(el('p', 'muted', state.job ? 'Wird geprüft …' : 'Keine Paketverwaltung vorhanden.')); return; }
        if (!(state.apps || []).length && busy) { box.replaceChildren(el('p', 'muted', 'Wird geprüft …')); return; }
        box.replaceChildren(...(list.length ? list.map(a => row(a, true)) : [el('p', 'muted', 'Alle Anwendungen sind aktuell.')]));
        box.querySelectorAll('button').forEach(b => b.disabled = busy);
    }
    // Fehlende Paket-Manager: großer Hinweis, wenn gar keiner da ist, sonst eine Zeile „Zusätzlich installierbar“.
    const ManagerInfo = {
        winget: ['wingetinstall', 'Paketverwaltung von Microsoft (App Installer), wird aus dem offiziellen Release auf GitHub installiert.',
            'winget auf diesem Gerät installieren? Das Paket kommt aus dem offiziellen Release von microsoft/winget-cli auf GitHub.'],
        choco: ['chocoinstall', 'Wird über das offizielle Skript von community.chocolatey.org installiert.',
            'Chocolatey auf diesem Gerät installieren? Das Skript kommt von community.chocolatey.org.'],
        brew: ['brewinstall', 'Paketverwaltung für macOS, wird über das offizielle Installationspaket (.pkg) von GitHub installiert. Besitzer wird der angemeldete Benutzer.',
            'Homebrew auf diesem Mac installieren? Das Paket kommt aus dem offiziellen Release von Homebrew/brew auf GitHub.'],
    };
    const os = dialog.dataset.os;
    function installButton(m, busy, small) {
        const [op, , question] = ManagerInfo[m];
        const b = el('button', 'button ' + (small ? 'secondary small' : 'small'));
        b.type = 'button';
        b.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3v12M7 10l5 5 5-5M4 21h16"/></svg>';
        b.append(small ? ' ' + Names[m] : ' Jetzt installieren');
        b.disabled = busy;
        b.addEventListener('click', () => run(op, null, question));
        return b;
    }
    function renderInstallable(managers, busy) {
        const installable = state.supported ? (state.installable || []) : [];
        const missing = $('[data-apps-missing]');
        missing.hidden = !(managers.length === 0 && state.supported && !(busy && state.job === 'appscan'));
        if (!missing.hidden) {
            const need = os === 'windows' ? 'winget oder Chocolatey' : os === 'macos' || os === 'osx' ? 'Homebrew' : 'apt, dnf, zypper oder pacman';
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
        extra.hidden = managers.length === 0 || rest.length === 0;
        extra.replaceChildren(document.createTextNode('Zusätzlich installierbar:'), ...rest.map(m => installButton(m, busy, true)));
    }
    function row(a, update) {
        const r = el('div', 'apps-row');
        const info = el('div', 'apps-info');
        info.append(el('strong', '', a.name));
        const sub = el('span', 'muted fine');
        if (update) { sub.append(`Installiert: ${a.version} → `, el('span', 'badge info', a.available)); }
        else sub.append([a.id !== a.name ? a.id : '', a.version, a.description].filter(Boolean).join(' · '));
        info.append(sub);
        r.append(info);
        const act = el('div', 'apps-actions');
        if (update) {
            const b = el('button', 'button small'); b.type = 'button'; b.innerHTML = refresh + ' Aktualisieren';
            b.addEventListener('click', () => run('appupgrade', a, `„${a.name}“ auf ${a.available} aktualisieren?`));
            act.append(b);
        } else {
            const installed = a.installed || (state.apps || []).find(x => x.source === tab && x.id.toLowerCase() === a.id.toLowerCase());
            if (installed) act.append(el('span', 'badge ok', 'Installiert'));
            else {
                const b = el('button', 'button small'); b.type = 'button'; b.textContent = 'Installieren';
                b.disabled = !!state?.job;
                b.addEventListener('click', () => run('appinstall', a, `„${a.name}“ (${a.id}) installieren?`));
                act.append(b);
            }
        }
        if (canUninstall && (update || a.installed || (state.apps || []).some(x => x.source === tab && x.id.toLowerCase() === a.id.toLowerCase()))) {
            const d = el('button', 'icon-button danger'); d.type = 'button'; d.innerHTML = trash; d.dataset.tip = 'Deinstallieren'; d.setAttribute('aria-label', 'Deinstallieren');
            d.addEventListener('click', () => run('appuninstall', a, `„${a.name}“ deinstallieren?`));
            act.append(d);
        }
        r.append(act);
        return r;
    }
    async function run(op, a, question) {
        if (question && !confirm(question)) return;
        const r = await post({ op, package: a ? `${tab}:${a.id}` : '', name: a?.name || '' });
        toast(r.message, r.ok);
        if (r.ok) { $('[data-apps-q]').value = ''; $('[data-apps-results]').hidden = true; }
        setTimeout(load, 800);
    }
    async function search() {
        const q = $('[data-apps-q]').value.trim(), box = $('[data-apps-results]');
        if (q.length < 2 || !tab) { box.hidden = true; return; }
        const seq = ++searchSeq;
        box.hidden = false; box.replaceChildren(el('p', 'muted', 'Suche …'));
        const r = await get('AppSearch', { manager: tab, q });
        if (seq !== searchSeq) return;
        if (!r.ok) { box.replaceChildren(el('p', 'muted', r.message)); return; }
        const hits = r.data || [];
        box.replaceChildren(...(hits.length ? hits.map(h => row(h, false)) : [el('p', 'muted', 'Nichts gefunden.')]));
    }
    async function load() {
        clearTimeout(timer);
        const r = await get('Apps');
        if (r.ok) { state = r.data; if (state.lastError && !state.job && state.lastError !== lastError) toast(state.lastError, false); lastError = state.lastError; render(); }
        else $('[data-apps-updates]').replaceChildren(el('p', 'muted', r.message));
        if (dialog.open) timer = setTimeout(load, state?.job ? 3000 : 30000);
    }

    document.querySelectorAll('[data-apps-open]').forEach(b => b.addEventListener('click', () => {
        b.closest('details')?.removeAttribute('open');
        dialog.showModal();
        load();
    }));
    dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));
    dialog.addEventListener('click', e => { if (e.target === dialog) dialog.close(); });
    dialog.addEventListener('close', () => clearTimeout(timer));
    $('[data-apps-refresh]').addEventListener('click', () => post({ op: 'appscan' }).then(r => { toast(r.message, r.ok); setTimeout(load, 800); }));
    $('[data-apps-q]').addEventListener('input', () => { clearTimeout(searchTimer); searchTimer = setTimeout(search, 500); });
})();
