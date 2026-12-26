// Warteschlange der Installationen eines Geräts (ab 0.80.0): Schild im Kopf, Fenster mit Stand und Ausgabe, Meldung am Ende.
// Geführt wird sie am Gerät, sie läuft also weiter, wenn hier niemand mehr zusieht.
//   bastionInstalls.find(id, uninstall)   wartender oder laufender Eintrag zu einem Paket, Update oder Programm
//   bastionInstalls.badge(job)            Schild „Wartet, Platz 2“, ein Klick öffnet das Fenster
//   bastionInstalls.mini(job)             nur ein Symbol dafür
//   bastionInstalls.cards(box, jobs, …)   Karten mit Ausgabe, auch für „Software installieren“
//   Ereignis bastion:installs             der Stand hat sich geändert, detail = { jobs, done }
(() => {
    'use strict';
    const { el, icon, button, iconButton, call } = window.bastionDom, base = location.pathname;
    // Die Paketquellen aus Erweiterungen nennt erst der Reiter.
    const manager = m => ({ winget: 'Winget', ...Object.fromEntries((window.bastionSources || []).map(s => [s.id, s.name])), apt: 'APT', dnf: 'DNF', zypper: 'Zypper', pacman: 'Pacman', apk: 'APK', opkg: 'OPKG', pkg: 'pkg', opnsense: 'OPNsense', homeassistant: 'Home Assistant', truenas: 'TrueNAS', plugin: 'Unraid', brew: 'Homebrew (Terminal)', cask: 'Homebrew (App)', snap: 'Snap', flatpak: 'Flatpak', mau: 'Microsoft AutoUpdate', office: 'Microsoft 365 / Office' })[m] || m;
    const Title = { appinstall: 'Installation', appupgrade: 'Aktualisierung', appreinstall: 'Neuinstallation', appuninstall: 'Deinstallation', uninstall: 'Deinstallation', install: 'Updates', extra: 'Weitere Quellen' };
    const Done = { appinstall: 'installiert', appupgrade: 'aktualisiert', appreinstall: 'neu installiert', appuninstall: 'deinstalliert', uninstall: 'deinstalliert' };
    const Path = { ok: 'M5 12l5 5L20 7', bad: 'M6 6l12 12M18 6L6 18', console: 'M3 6a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2zM7 9l3 3-3 3M12 15h5' };
    const isOpen = j => j.status === 'queued' || j.status === 'running';
    const single = j => (j.op === 'install' || j.op === 'extra') && j.items?.length === 1;
    const title = j => single(j) ? 'Update' : Title[j.op] || 'Installation';
    let jobs = [], queue = false, sign = '', timer = null, dialog = null, box = null, seen = null, failures = 0;
    const unfolded = new Map();

    /** „Wartet, Platz 2“, „Läuft“ … */
    const text = j => j.wait ? 'Wartet' : j.status === 'running' ? 'Läuft' : j.status === 'queued' ? j.place > 0 ? `Wartet, Platz ${j.place}` : 'Wartet' : j.status === 'ok' ? 'Erfolgreich' : 'Fehlgeschlagen';
    const duration = ms => { const s = Math.max(0, Math.round(ms / 1000)); return s < 60 ? `${s} s` : `${Math.floor(s / 60)} min ${s % 60} s`; };
    const shown = j => unfolded.has(j.id) ? unfolded.get(j.id) : j.status === 'running' || j.status === 'failed';

    const same = (a, b) => a.toLowerCase() === b.toLowerCase();
    /** all = der Eintrag gehört zu System oder Programmen, dann zählt auch „Alle installieren“. */
    function find(id, uninstall = false, all = false) {
        return jobs.find(j => isOpen(j) && (j.op === 'uninstall' || j.op === 'appuninstall') === uninstall && (j.items ? j.items.some(i => same(i, id)) : all && j.op === 'install')) || null;
    }
    function badge(j) {
        const b = el('button', 'badge info upd-run-state iq-state', text(j));
        b.type = 'button'; b.dataset.tip = j.wait || 'Warteschlange zeigen';
        b.addEventListener('click', e => { e.stopPropagation(); unfolded.set(j.id, true); show(); });
        return b;
    }

    /** Dasselbe als kleines Symbol, wo für das Schild kein Platz ist. */
    function mini(j) {
        const b = badge(j);
        b.className = 'icon-button iq-sign';
        b.dataset.tip = `${text(j)}${j.wait ? `. ${j.wait}` : ''}`;
        b.setAttribute('aria-label', b.dataset.tip);
        b.replaceChildren(el('span', j.status === 'running' && !j.wait ? 'spinner' : 'iq-dot'));
        return b;
    }

    async function remove(j) {
        const waits = isOpen(j);
        if (!await window.bastionConfirm(waits ? `„${j.name}“ aus der Warteschlange nehmen?` : 'Eintrag aus der Liste löschen? Am Programm ändert sich nichts.', { ok: waits ? 'Herausnehmen' : 'Löschen' })) return;
        try {
            const r = await call('?handler=InstallRemove', { job: j.id });
            if (!r.ok) window.bastionToast(r.message, 'error');
        } catch (e) { window.bastionToast(e.message, 'error'); }
        load();
    }

    function cards(host, list, { agent = base.split('/').pop(), drop = remove } = {}) {
        const keep = new Set(list.map(j => j.id));
        host.querySelectorAll('[data-job]').forEach(n => { if (!keep.has(n.dataset.job)) n.remove(); });
        list.forEach((j, i) => {
            let card = host.querySelector(`[data-job="${j.id}"]`);
            if (!card) {
                card = el('div', 'apps-install'); card.dataset.job = j.id;
                const act = el('div', 'apps-actions'), fold = iconButton(Path.console, 'Ausgabe ein- oder ausblenden', () => { const now = card.job; unfolded.set(now.id, !shown(now)); cards(host, host.jobs, { agent, drop }); });
                const del = iconButton(Path.bad, 'Entfernen', () => drop(card.job)); del.dataset.del = '';
                act.append(fold, del);
                card.append(el('div', 'apps-install-head', el('span', 'apps-install-icon'), el('div', 'apps-info', el('strong'), el('div', 'apps-install-badges')), act), el('p', 'muted fine iq-wait'), el('div', 'apps-output'));
                host.append(card);
            }
            card.job = j;
            if (host.children[i] !== card) host.insertBefore(card, host.children[i]);
            card.className = 'apps-install ' + j.status;
            card.querySelector('.apps-install-icon').replaceChildren(j.status === 'ok' ? icon(Path.ok) : j.status === 'failed' ? icon(Path.bad) : j.status === 'running' && !j.wait ? el('span', 'spinner') : el('span', 'iq-dot'));
            card.querySelector('strong').textContent = j.name + (j.version ? ` ${j.version}` : '');
            card.querySelector('.apps-install-badges').replaceChildren(...[el('span', 'badge brand', title(j)), j.manager && el('span', 'badge outline', manager(j.manager)),
                el('span', 'badge ' + (j.status === 'ok' ? 'ok' : j.status === 'failed' ? 'bad' : j.status === 'running' && !j.wait ? 'info' : 'warn'), text(j)),
                j.runAs === 'user' && el('span', 'badge info', 'Benutzer'), j.finishedUtc && el('span', 'muted fine', duration(new Date(j.finishedUtc) - new Date(j.startedUtc)))].filter(Boolean));
            const del = card.querySelector('[data-del]');
            del.hidden = j.status === 'running' || j.status === 'queued' && !queue;
            del.dataset.tip = j.status === 'queued' ? 'Aus der Warteschlange nehmen' : 'Eintrag entfernen'; del.setAttribute('aria-label', del.dataset.tip);
            const why = card.querySelector('.iq-wait'); why.hidden = !(j.wait || j.status === 'failed' && j.message); why.textContent = j.wait || j.message || '';
            const out = card.querySelector('.apps-output');
            out.hidden = !shown(j);
            if (!out.hidden) window.bastionOutput.show(out, j.output, { running: j.status === 'running', empty: j.status === 'queued' ? j.wait || 'Wartet, bis der vorige Auftrag fertig ist …' : 'Noch keine Ausgabe.' });
            const helps = j.status === 'failed' && !['install', 'extra', 'sourceinstall', 'wingetinstall', 'brewinstall', 'flathubinstall'].includes(j.op);
            if (helps && !card.querySelector('.ie-open')) {
                const again = window.bastionReinstall, item = { agent, package: `${j.manager}:${j.package}`, name: j.name };
                const box = el('div', 'ie-open', window.bastionInstallError.button({ agent, job: j.id, wait: true }));
                // Fehlt das Programm schon, hilft nur noch installieren.
                if (j.missing) box.append(button('Erneut versuchen', 'small', () => window.bastionInstalls.install(item)));
                else if (j.package && j.op !== 'appuninstall' && again.can(item.package)) box.append(again.button([item], { failed: true }));
                card.append(box);
            }
        });
        host.jobs = list;
    }

    // ---- Schild und Fenster ----
    const mark = document.querySelector('[data-iq-open]');
    const order = list => [...list.filter(j => j.status === 'running'), ...list.filter(j => j.status === 'queued').sort((a, b) => a.place - b.place), ...list.filter(j => !isOpen(j))];
    function draw() {
        const n = jobs.filter(isOpen).length;
        if (mark) {
            mark.hidden = !n;
            mark.textContent = n === 1 ? '1 Installation' : `${n} Installationen`;
            mark.dataset.tip = 'Läuft und wartet auf diesem Gerät. Klick zeigt Stand und Ausgabe.';
        }
        if (!box) return;
        const list = order(jobs);
        box.querySelector('[data-iq-none]').hidden = list.length > 0;
        cards(box.querySelector('[data-iq-list]'), list);
    }
    function show() {
        if (!dialog) {
            dialog = el('dialog', 'modal apps-modal iq-modal');
            box = el('div', 'modal-body', el('div', 'modal-head', el('div', null, el('h2', null, 'Installationen auf diesem Gerät'), el('small', 'muted', 'Immer eins nach dem anderen. Es läuft am Gerät weiter, auch wenn du die Seite schließt.')), iconButton(Path.bad, 'Schließen', () => dialog.close())),
                el('p', 'muted', 'Gerade läuft und wartet nichts.'), el('div', 'apps-install-list'));
            box.children[1].dataset.iqNone = ''; box.children[2].dataset.iqList = '';
            dialog.append(box); document.body.append(dialog);
            dialog.addEventListener('close', () => load());
        }
        draw();
        if (!dialog.open) dialog.showModal();
        load();
    }

    /** Sagt Bescheid, sobald etwas fertig ist, das diese Seite hat warten oder laufen sehen. */
    function notify() {
        const done = [];
        if (seen) for (const j of jobs) {
            if (isOpen(j) || !seen.has(j.id)) continue;
            done.push(j);
            const ok = j.status === 'ok', what = single(j) ? 'aktualisiert' : Done[j.op];
            window.bastionToast(ok ? what ? `${j.name} wurde ${what}.` : `${j.name}: fertig.` : j.message || 'Der Auftrag ist fehlgeschlagen.', ok ? 'ok' : 'error', ok ? 6000 : 10000, { title: `${title(j)} ${ok ? 'erfolgreich' : 'fehlgeschlagen'}` });
        }
        seen = new Set(jobs.filter(isOpen).map(j => j.id));
        return done;
    }

    async function load() {
        clearTimeout(timer);
        if (!mark) return;
        const live = !!dialog?.open;
        if (!document.hidden || !seen) {
            try {
                const r = await call(`${base}?handler=Installs${live ? '&output=true' : ''}`);
                failures = 0; queue = r.queue; jobs = r.jobs || [];
                const now = JSON.stringify(jobs.map(j => [j.id, j.status, j.place, j.wait]));
                const done = notify();
                if (live || now !== sign) draw();
                if (now !== sign) { sign = now; document.dispatchEvent(new CustomEvent('bastion:installs', { detail: { jobs, done } })); }
            } catch { if (++failures > 5) return; }
        }
        clearTimeout(timer);
        timer = setTimeout(load, live && jobs.some(isOpen) ? 1500 : jobs.some(isOpen) ? 2500 : 10000);
    }
    async function install(item) {
        try {
            const r = await call(`/devices/${item.agent}?handler=Apps`, { op: 'appinstall', package: item.package, name: item.name });
            window.bastionToast(r.message, r.ok ? 'ok' : 'error');
        } catch (e) { window.bastionToast(e.message, 'error'); }
        load();
    }
    window.bastionInstalls = { find, install, badge, mini, cards, order, show, text, isOpen, refresh: load, get active() { return queue; } };
    mark?.addEventListener('click', show);
    document.addEventListener('visibilitychange', () => { if (!document.hidden) load(); });
    load();
})();
