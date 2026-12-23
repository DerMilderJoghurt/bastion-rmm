// Bastion RMM – Reiter „Autostart“ auf der Geräteseite (ab 0.68.7).
(() => {
    'use strict';
    const root = document.querySelector('[data-autostart]');
    if (!root) return;
    const base = root.dataset.base, canAct = root.dataset.canAct === '1';
    const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const $ = name => root.querySelector(`[data-as-${name}]`);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
    const Types = {
        run: 'Registrierung', runonce: 'Registrierung, einmalig', policy: 'Richtlinie', folder: 'Autostart-Ordner', task: 'Aufgabe', timer: 'systemd-Timer', cron: 'Cron',
        crondir: 'Cron-Skript', desktop: 'Anmeldung am Desktop', agent: 'LaunchAgent', daemon: 'LaunchDaemon',
    };
    const Columns = {
        start: [['enabled', 'Ein'], ['name', 'Name'], ['typeText', 'Art'], ['userText', 'Benutzer'], ['location', 'Ort']],
        task: [['enabled', 'Ein'], ['name', 'Name'], ['schedule', 'Zeitplan'], ['next', 'Nächster Lauf'], ['last', 'Letzter Lauf'], ['userText', 'Läuft als']],
    };
    let state = null, stand, view = 'start', sort = { key: 'name', dir: 1 }, working = false;
    try { if (localStorage.getItem('bastion.autostart') === 'task') view = 'task'; } catch { }
    const setState = (text, cls) => { $('state').textContent = text; $('state').className = 'status' + (cls ? ' ' + cls : ''); };

    async function load(refresh = false) {
        try {
            const res = await fetch(`${base}?handler=Autostart${refresh ? '&refresh=1' : ''}`, { headers: { Accept: 'application/json' } });
            if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
            const r = await res.json();
            if (!stand.show(r)) return;
            state = r.data;
            for (const i of state.items) { i.typeText = Types[i.type] || i.type; i.userText = i.user || (i.task ? 'System' : 'Alle'); }
            render();
        } catch (e) { setState(e.message, ''); }
    }
    async function change(params, text) {
        working = true; render();
        setState(text, 'maint');
        let r;
        try {
            const res = await fetch(`${base}?handler=Autostart`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
            r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist gerade nicht erreichbar.' }; }
        working = false;
        await load(!r.ok && !stand.offline);
        window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 12000);
    }
    const usable = () => canAct && !stand.offline && !working;

    async function toggle(i, on) {
        // Was zum Betriebssystem gehört, fehlt ihm unter Umständen: Updates, Sicherungen, Aufräumen.
        if (!on && i.system && !await window.bastionConfirm('Der Eintrag gehört zum Betriebssystem. Ohne ihn können Updates, Wartung oder andere Funktionen ausfallen.', { title: `„${i.name}“ ausschalten?`, ok: 'Ausschalten', danger: true })) return;
        await change({ op: 'toggle', entry: i.id, on }, on ? 'Wird eingeschaltet …' : 'Wird ausgeschaltet …');
    }
    async function run(i) {
        const how = [i.command && `Befehl: ${i.command}`, `Benutzer: ${i.userText}`].filter(Boolean).join('. ');
        if (!await window.bastionConfirm(`Die Aufgabe läuft sofort, unabhängig vom Zeitplan. ${how}.`, { title: `„${i.name}“ jetzt starten?`, ok: 'Starten', danger: false })) return;
        await change({ op: 'run', entry: i.id }, 'Wird gestartet …');
    }

    const time = v => v ? new Date(v).toLocaleString('de-DE', { dateStyle: 'short', timeStyle: 'short' }) : '–';
    function row(i) {
        const tr = el('tr', i.enabled ? '' : 'as-off');
        const first = el('td'), box = el('label', 'asg-switch'), input = Object.assign(el('input'), { type: 'checkbox', checked: !!i.enabled, disabled: !i.canToggle || !usable() });
        input.setAttribute('aria-label', `${i.name} ein- oder ausschalten`);
        if (!i.canToggle && i.note) first.dataset.tip = i.note;
        // Der Schalter springt erst um, wenn das Gerät die Änderung bestätigt hat.
        input.addEventListener('click', ev => { ev.preventDefault(); toggle(i, !i.enabled); });
        box.append(input, el('span', 'asg-switch-track'));
        first.append(box);
        const name = el('td');
        name.append(el('span', 'sw-name', i.name));
        if (i.running) name.append(' ', el('span', 'badge ok', 'Läuft'));
        if (i.system) name.append(' ', el('span', 'badge', 'System'));
        const sub = i.command || i.description;
        if (sub) { const s = el('span', 'sw-path muted fine mono', sub); s.title = [i.command, i.description].filter(Boolean).join('\n\n'); name.append(s); }
        tr.append(first, name);
        if (view === 'start') {
            const where = el('td', 'as-where muted fine', i.location || '–');
            where.title = i.location || '';
            tr.append(el('td', '', i.typeText), el('td', '', i.userText), where);
        } else {
            const plan = el('td', 'as-plan', i.schedule || 'Nur von Hand');
            plan.title = [i.schedule, i.typeText, i.location].filter(Boolean).join('\n');
            const last = el('td', '', time(i.last));
            if (i.result) last.append(el('span', 'as-result fine ' + (i.failed ? 'bad' : 'muted'), i.result));
            tr.append(plan, el('td', '', i.enabled ? time(i.next) : '–'), last, el('td', '', i.userText));
        }
        const act = el('td', 'live-actions');
        if (canAct && i.canRun) {
            const b = Object.assign(el('button', 'button secondary small', 'Starten'), { type: 'button', disabled: !usable() || !!i.running });
            b.addEventListener('click', () => run(i));
            act.append(b);
        }
        tr.append(act);
        return tr;
    }

    function render() {
        if (!state) return;
        const notes = [...(state.notes || [])];
        if (state.more) notes.push(`${state.more} weitere Einträge des Systems werden nicht angezeigt.`);
        $('note').hidden = !notes.length; $('note').textContent = notes.join(' ');
        const mine = state.items.filter(i => !!i.task === (view === 'task')), system = mine.filter(i => i.system).length;
        for (const b of $('view').children) {
            b.setAttribute('aria-pressed', String(b.dataset.view === view));
            const n = state.items.filter(i => !!i.task === (b.dataset.view === 'task') && !i.system).length;
            b.textContent = `${b.dataset.view === 'task' ? 'Geplante Aufgaben' : 'Autostart'} ${n}`;
        }
        $('system-label').textContent = `Auch vom System (${system})`;
        $('system').closest('label').hidden = !system;
        const q = $('filter').value.trim().toLowerCase(), enabled = $('enabled').value;
        const list = mine.filter(i => (!i.system || $('system').checked)
            && (!enabled || (enabled === 'failed' ? i.failed : !!i.enabled === (enabled === '1')))
            && (!q || [i.name, i.command, i.userText, i.location, i.description, i.schedule].some(v => v?.toLowerCase().includes(q))));
        const columns = Columns[view];
        if (!columns.some(c => c[0] === sort.key)) sort = { key: 'name', dir: 1 };
        $('head').replaceChildren(...columns.map(([key, label]) => {
            const th = el('th', '', label);
            th.dataset.sort = key;
            if (key === sort.key) th.dataset.dir = sort.dir > 0 ? 'asc' : 'desc';
            th.addEventListener('click', () => { sort = { key, dir: sort.key === key ? -sort.dir : 1 }; render(); });
            return th;
        }), el('th'));
        const value = i => sort.key === 'enabled' ? (i.enabled ? 0 : 1) : ['next', 'last'].includes(sort.key) ? (i[sort.key] ? Date.parse(i[sort.key]) : Infinity) : i[sort.key] || '';
        list.sort((a, b) => {
            const x = value(a), y = value(b);
            return (typeof x === 'number' ? (x === y ? 0 : x < y ? -1 : 1) : x.localeCompare(y, 'de', { numeric: true, sensitivity: 'base' })) * sort.dir || a.name.localeCompare(b.name, 'de');
        });
        const total = mine.length - ($('system').checked ? 0 : system);
        $('title').textContent = `${view === 'task' ? 'Geplante Aufgaben' : 'Autostart'} (${list.length === total ? total : `${list.length} von ${total}`})`;
        const empty = el('tr'), cell = el('td', 'muted', total ? 'Nichts passt zum Filter.' : system ? 'Nur Einträge des Systems vorhanden.' : 'Keine Einträge.');
        cell.colSpan = columns.length + 1; empty.append(cell);
        $('rows').replaceChildren(...(list.length ? list.map(row) : [empty]));
    }

    for (const b of $('view').children) b.addEventListener('click', () => { view = b.dataset.view; try { localStorage.setItem('bastion.autostart', view); } catch { } render(); });
    $('filter').addEventListener('input', render);
    $('enabled').addEventListener('change', render);
    $('system').addEventListener('change', render);
    stand = window.bastionStand({ root, setState, load });
    load();
})();
