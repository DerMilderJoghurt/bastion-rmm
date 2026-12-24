// Bastion RMM – Taskmanager und Dienste auf der Geräteseite (Live-Abfragen beim Agent).
(() => {
    'use strict';
    const root = document.querySelector('[data-live]');
    if (!root) return;
    const kind = root.dataset.live, base = root.dataset.base, canAct = root.dataset.canAct === '1';
    const token = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const $ = s => root.querySelector(s);
    const rows = $('[data-live-rows]'), stateEl = $('[data-live-state]'), filter = $('[data-live-filter]');
    if (!rows) return;
    let items = [], sort = kind === 'processes' ? { key: 'cpu', dir: -1 } : { key: 'name', dir: 1 }, busy = false;
    const fmtBytes = n => n < 0 ? '–' : n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(0)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(n < 104857600 ? 1 : 0)} MB` : `${(n / 1073741824).toFixed(1)} GB`;
    const fmtRate = n => n < 0 ? '–' : fmtBytes(n) + '/s';
    const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };

    async function get(handler, refresh = false) {
        const res = await fetch(`${base}?handler=${handler}${refresh ? '&refresh=1' : ''}`, { headers: { Accept: 'application/json' } });
        if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
        return res.json();
    }
    async function post(handler, params) {
        const res = await fetch(`${base}?handler=${handler}`, {
            method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params),
        });
        if (!res.ok) return { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        return res.json();
    }
    const toast = (text, ok) => window.bastionToast(text, ok ? 'ok' : 'error', ok ? 5000 : 8000);
    function sortBy(list) {
        const { key, dir } = sort;
        return list.slice().sort((a, b) => {
            const x = a[key] ?? '', y = b[key] ?? '';
            return (typeof x === 'number' ? x - y : String(x).localeCompare(String(y), 'de', { sensitivity: 'base' })) * dir;
        });
    }
    root.querySelectorAll('th[data-sort]').forEach(th => th.addEventListener('click', () => {
        const key = th.dataset.sort;
        sort = sort.key === key ? { key, dir: -sort.dir } : { key, dir: ['cpu', 'memory', 'pid'].includes(key) ? -1 : 1 };
        render();
    }));
    function markSort() {
        root.querySelectorAll('th[data-sort]').forEach(th => th.dataset.dir = th.dataset.sort === sort.key ? (sort.dir > 0 ? 'asc' : 'desc') : '');
    }
    filter.addEventListener('input', () => render());
    function iconButton(label, path, fn, cls = '') {
        const b = el('button', 'icon-button ' + cls);
        b.type = 'button'; b.dataset.tip = label; b.setAttribute('aria-label', label);
        b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
        b.addEventListener('click', fn);
        return b;
    }

    // ---- Taskmanager ----
    const history = { cpu: [], mem: [], disk: [], net: [] };
    function meter(name, value, side, sample, max) {
        const m = $(`[data-meter="${name}"]`);
        m.querySelector('.lm-value').textContent = value;
        m.querySelector('.lm-side').textContent = side;
        const h = history[name];
        h.push(sample); if (h.length > 60) h.shift();
        const top = max ?? Math.max(1, ...h);
        m.querySelector('polyline').setAttribute('points', h.map((v, i) => `${(120 * i / 59).toFixed(1)},${(30 - 28 * Math.max(0, v) / top).toFixed(1)}`).join(' '));
    }
    function renderProcesses() {
        const q = filter.value.trim().toLowerCase();
        const list = sortBy(q ? items.filter(p => p.name.toLowerCase().includes(q) || (p.user || '').toLowerCase().includes(q) || String(p.pid) === q) : items);
        rows.replaceChildren(...list.map(p => {
            const tr = el('tr');
            const nm = el('td', 'mono-name', p.name); nm.title = p.name;
            tr.append(nm, el('td', 'num muted', String(p.pid)));
            const cpu = el('td', 'num'); cpu.append(el('span', 'cpu-pill' + (p.cpu >= 50 ? ' hot' : p.cpu >= 10 ? ' warm' : ''), `${p.cpu.toFixed(1).replace('.', bastionLang.comma)} %`));
            const user = el('td', '', p.user || '—');
            if (p.session > 0) user.append(' ', el('span', 'badge info', `Sitzung ${p.session}`));
            const act = el('td', 'live-actions');
            if (canAct && p.pid > 4) act.append(iconButton('Beenden', 'M6 6l12 12M18 6L6 18', () => kill(p), 'danger'));
            tr.append(cpu, el('td', 'num', fmtBytes(p.memory)), user, act);
            return tr;
        }));
    }
    async function kill(p) {
        if (!await bastionConfirm(`„${p.name}“ (PID ${p.pid}) beenden? Nicht gespeicherte Daten gehen verloren.`)) return;
        const r = await post('Kill', { pid: p.pid, name: p.name, tree: 'false' });
        toast(r.message, r.ok);
        if (r.ok) { items = items.filter(x => x.pid !== p.pid); render(); }
    }
    async function loadProcesses() {
        if (busy || $('[data-live-pause]').checked || document.hidden) return;
        busy = true;
        try {
            const r = await get('Processes');
            if (!r.ok) { setState(r.message, ''); return; }
            items = r.data.processes;
            const l = r.data.load;
            $('[data-live-title]').textContent = `Prozesse (${r.data.total})`;
            meter('cpu', `${l.cpu.toFixed(1).replace('.', bastionLang.comma)} %`, '', l.cpu, 100);
            const memPct = l.memoryTotal > 0 && l.memoryUsed >= 0 ? 100 * l.memoryUsed / l.memoryTotal : 0;
            meter('mem', l.memoryUsed >= 0 ? `${fmtBytes(l.memoryUsed)} / ${fmtBytes(l.memoryTotal)}` : fmtBytes(l.memoryTotal), `${memPct.toFixed(0)} %`, memPct, 100);
            meter('disk', fmtRate(l.diskRead < 0 ? -1 : l.diskRead + l.diskWrite), `L ${fmtRate(l.diskRead)} · S ${fmtRate(l.diskWrite)}`, Math.max(0, l.diskRead) + Math.max(0, l.diskWrite));
            meter('net', fmtRate(l.netReceive + l.netSend), `↓ ${fmtRate(l.netReceive)} · ↑ ${fmtRate(l.netSend)}`, l.netReceive + l.netSend);
            setState('Live', 'online');
            render();
        } catch (e) { setState(e.message, ''); }
        finally { busy = false; }
    }

    // ---- Dienste ----
    const StatusText = { running: 'Läuft', stopped: 'Gestoppt', starting: 'Startet', stopping: 'Stoppt', paused: 'Angehalten', failed: 'Fehler' };
    const StartText = { auto: 'Automatisch', delayed: 'Automatisch (verzögert)', manual: 'Manuell', disabled: 'Deaktiviert', boot: 'Boot', system: 'System' };
    let stand;
    function renderServices() {
        const q = filter.value.trim().toLowerCase();
        const st = $('[data-live-status]').value, start = $('[data-live-start]').value;
        let list = items;
        if (q) list = list.filter(s => s.name.toLowerCase().includes(q) || s.displayName.toLowerCase().includes(q));
        if (st) list = list.filter(s => st === 'other' ? !['running', 'stopped'].includes(s.status) : s.status === st);
        if (start) list = list.filter(s => s.startType === start);
        $('[data-live-title]').textContent = `Dienste (${list.length}${list.length !== items.length ? ` von ${items.length}` : ''})`;
        rows.replaceChildren(...sortBy(list).map(s => {
            const tr = el('tr');
            const name = el('td');
            name.append(el('span', 'mono svc-name', s.name));
            if (s.displayName && s.displayName !== s.name) name.append(el('span', 'muted fine svc-display', s.displayName));
            if (s.description) name.title = s.description;
            if (canDelete) tr.append(s.own ? bulk.cell(s.name, s.displayName || s.name, s) : bulk.cell());
            const status = el('td'); status.append(el('span', 'badge ' + (s.status === 'running' ? 'ok' : s.status === 'failed' ? 'bad' : s.status === 'stopped' ? '' : 'warn'), StatusText[s.status] || s.status));
            const act = el('td', 'live-actions');
            if (canAct) {
                const running = s.status === 'running';
                const start = iconButton('Starten', 'M8 5v14l11-7z', () => control(s, 'start'));
                const stop = iconButton('Stoppen', 'M7 7h10v10H7z', () => control(s, 'stop'));
                const restart = iconButton('Neu starten', 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', () => control(s, 'restart'));
                // Offline ist der angezeigte Stand alt. Vorgemerkt geht deshalb alles, geprüft wird am Gerät.
                start.disabled = !stand.offline && running || s.startType === 'disabled';
                stop.disabled = restart.disabled = !stand.offline && !running;
                act.append(start, stop, restart);
            }
            if (canDelete && s.own) { const b = iconButton('Löschen', 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', () => removeService(s)); b.classList.add('danger'); act.append(b); }
            tr.append(name, status, startCell(s), el('td', 'num muted', s.pid ? String(s.pid) : '—'), act);
            return tr;
        }));
    }
    // Starttyp festlegen (ab 0.46.0): Klick auf den Wert öffnet die Auswahl. Linux kennt nur Autostart an oder aus, der Mac nur aktiviert oder deaktiviert.
    const windows = root.dataset.os === 'windows', startMenu = $('[data-start-menu]');
    const StartChoice = windows ? { auto: 'Automatisch', delayed: 'Automatisch (verzögert)', manual: 'Manuell', disabled: 'Deaktiviert' } : root.dataset.os === 'macos' ? { auto: 'Aktiviert', disabled: 'Deaktiviert' } : { auto: 'Autostart an', manual: 'Autostart aus' };
    function startCell(s) {
        const cell = el('td'), text = StartText[s.startType] || s.startType;
        if (!canAct || !(s.startType in StartText) || ['boot', 'system'].includes(s.startType)) { cell.textContent = text; return cell; }
        const b = el('button', 'svc-start', text);
        b.type = 'button'; b.dataset.tip = 'Starttyp ändern'; b.setAttribute('aria-haspopup', 'menu');
        b.insertAdjacentHTML('beforeend', '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 9l6 6 6-6"/></svg>');
        b.addEventListener('click', e => { e.stopPropagation(); openStart(s, b); });
        cell.append(b);
        return cell;
    }
    function openStart(s, button) {
        if (!startMenu.hidden && startMenu.dataset.name === s.name) { startMenu.hidden = true; return; }
        startMenu.dataset.name = s.name;
        startMenu.replaceChildren(...Object.entries(StartChoice).map(([type, label]) => {
            const on = type === s.startType || root.dataset.os === 'macos' && type === 'auto' && s.startType === 'manual', b = el('button', 'menu-item');
            b.type = 'button'; b.setAttribute('role', 'menuitemradio'); b.setAttribute('aria-checked', String(on));
            b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${on ? 'M5 12l5 5L20 7' : ''}"/></svg> `;
            b.append(label);
            b.addEventListener('click', () => { startMenu.hidden = true; if (!on) setStart(s, type, label); });
            return b;
        }));
        startMenu.hidden = false;
        const r = button.getBoundingClientRect();
        startMenu.style.left = Math.max(4, Math.min(r.left, innerWidth - startMenu.offsetWidth - 4)) + 'px';
        startMenu.style.top = Math.max(4, Math.min(r.bottom + 4, innerHeight - startMenu.offsetHeight - 4)) + 'px';
    }
    if (startMenu) {
        document.addEventListener('click', e => { if (!startMenu.contains(e.target)) startMenu.hidden = true; });
        document.addEventListener('keydown', e => { if (e.key === 'Escape') startMenu.hidden = true; });
        addEventListener('scroll', () => { startMenu.hidden = true; }, true);
    }
    async function setStart(s, type, label) {
        const title = s.displayName || s.name;
        if (type === 'disabled' && !await bastionConfirm(`Dienst „${title}“ deaktivieren? Er lässt sich danach nicht mehr starten, bis der Starttyp wieder geändert wird. Läuft er gerade, läuft er bis zum nächsten Stopp weiter.`, { ok: 'Deaktivieren' })) return;
        setState(`${s.name}: ${label} …`, 'maint');
        const r = await post('Service', { name: s.name, op: 'starttype', type });
        toast(r.message, r.ok);
        await loadServices(true);
    }
    async function control(s, op) {
        const what = { start: 'starten', stop: 'stoppen', restart: 'neu starten' }[op];
        if (op !== 'start' && !await bastionConfirm(`Dienst „${s.displayName || s.name}“ ${what}?`)) return;
        setState(`${s.name}: ${what} …`, 'maint');
        const r = await post('Service', { name: s.name, op });
        toast(r.message, r.ok);
        await loadServices(true);
    }
    // Löschen (ab 0.71.0): nur, was nicht zum Betriebssystem gehört. Der Agent sichert den Dienst vorher.
    const canDelete = root.dataset.canDelete === '1';
    const bulk = kind === 'services' && canDelete && window.bastionBulk(rows.closest('table'), {
        one: 'Dienst', many: 'Dienste', final: false, text: 'Laufende Dienste und alle, die sie brauchen, werden vorher beendet. Die Programme bleiben auf dem Gerät. Zurückholen geht unter „Gelöschte Dienste“.', done: () => loadServices(true),
        async remove(s) { setState(`${s.name}: wird gelöscht …`, 'maint'); return post('Service', { name: s.name, op: 'delete' }); },
    });
    async function removeService(s) {
        const title = s.displayName || s.name;
        let text = `Dienst „${title}“ löschen? `, items;
        if (stand.offline) text += 'Das Gerät ist offline, Bastion merkt das vor. ';
        else {
            setState(`${s.name}: wird geprüft …`, 'maint');
            let r;
            try { r = await get(`ServiceInfo&name=${encodeURIComponent(s.name)}`); } catch (e) { r = { ok: false, message: e.message }; }
            setState('', '');
            const i = r.data;
            if (!r.ok || i?.locked) { await window.bastionAlert(i?.locked || r.message, { title: `„${title}“ lässt sich nicht löschen` }); return; }
            const active = i.needed.filter(n => n.running);
            items = [`Dienstname: ${i.name}`, `Programm: ${i.program || 'nicht zu erkennen'}${i.found === false ? ' (nicht mehr vorhanden)' : ''}`, i.account && `Läuft als: ${i.account}`,
                ...i.needed.map(n => `Braucht diesen Dienst: ${n.display}${n.running ? ' (läuft)' : ''}`)].filter(Boolean);
            if (i.running) text += active.length ? `Er läuft gerade und wird vorher beendet, ebenso ${active.length === 1 ? 'der Dienst, der' : `die ${active.length} Dienste, die`} ihn ${active.length === 1 ? 'braucht' : 'brauchen'}. ` : 'Er läuft gerade und wird vorher beendet. ';
            else if (i.needed.length) text += 'Andere Dienste brauchen ihn und starten danach nicht mehr. ';
        }
        if (!await bastionConfirm(text + 'Das Programm bleibt auf dem Gerät, zurückholen geht unter „Gelöschte Dienste“.', { items })) return;
        setState(`${s.name}: wird gelöscht …`, 'maint');
        const r = await post('Service', { name: s.name, op: 'delete' });
        toast(r.message, r.ok);
        await loadServices(true);
    }
    $('[data-svc-deleted]')?.addEventListener('click', async e => {
        const button = e.currentTarget;
        button.disabled = true;
        let r;
        try { r = await get('DeletedServices'); } catch (x) { r = { ok: false, message: x.message }; }
        button.disabled = false;
        if (!r.ok) { toast(r.message, false); return; }
        if (!r.data.length) { window.bastionAlert('Auf diesem Gerät hat Bastion noch keinen Dienst gelöscht.', { title: 'Gelöschte Dienste' }); return; }
        const pick = await window.bastionChoose('Welchen Dienst wiederherstellen? Er kommt mit allen Einstellungen zurück, das Programm muss noch da sein.', {
            ok: 'Wiederherstellen', choices: r.data.slice(0, 30).map(d => ({ value: d.id, label: d.display, hint: [d.name !== d.display && d.name, d.program, `gelöscht ${new Date(d.utc).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' })}${d.by ? ` von ${d.by}` : ''}`].filter(Boolean).join(' · ') })),
        });
        if (!pick) return;
        setState('Wird wiederhergestellt …', 'maint');
        const done = await post('ServiceRestore', { backup: pick, name: r.data.find(d => d.id === pick).display });
        toast(done.message, done.ok);
        await loadServices(true);
    });
    async function loadServices(refresh = false) {
        try {
            const r = await get('Services', refresh);
            if (!stand.show(r)) return;
            items = r.data;
            render();
        } catch (e) { setState(e.message, ''); }
    }

    function render() { markSort(); if (kind === 'processes') renderProcesses(); else renderServices(); }
    if (kind === 'processes') {
        loadProcesses();
        setInterval(loadProcesses, 2500);
    } else {
        $('[data-live-status]').addEventListener('change', render);
        $('[data-live-start]').addEventListener('change', render);
        stand = window.bastionStand({ root, setState, load: loadServices, every: 15000 });
        loadServices();
    }
})();
