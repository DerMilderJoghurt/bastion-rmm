// Bastion RMM – die Fenster „Autostart“ und „Geplante Aufgaben“ (ab 0.68.8, vorher ein Reiter). Daten kommen von der Geräteseite (Details.Autostart.cs).
(() => {
    'use strict';
    const root = document.querySelector('[data-autostart]');
    if (!root) return;
    const base = root.dataset.base, view = root.dataset.view;
    const canAct = root.dataset.canAct === '1', canEdit = root.dataset.canEdit === '1';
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
    let state = null, stand, sort = { key: 'name', dir: 1 }, working = false;
    root.querySelector('[data-tool-close]').addEventListener('click', () => bastionPopup.leave(() => history.back()));
    bastionPopup.tabButton(root.querySelector('[data-tool-tab]'), () => location.href);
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
    async function change(params, text, quiet = false) {
        working = true; render();
        setState(text, 'maint');
        let r;
        try {
            const res = await fetch(`${base}?handler=Autostart`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
            r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist gerade nicht erreichbar.' }; }
        working = false;
        await load(!r.ok && !stand.offline);
        if (quiet !== null && (!quiet || r.ok)) window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 12000);
        return r;
    }
    const ready = () => !working, usable = () => canAct && ready();

    // Der Kopf wird bei jedem Zeichnen neu gebaut, die Auswahlspalte bleibt dieselbe.
    const selHead = canEdit ? $('head').querySelector('.sel') : null;
    const bulk = selHead && window.bastionBulk($('head').closest('table'), {
        one: view === 'task' ? 'Aufgabe' : 'Eintrag', many: view === 'task' ? 'Aufgaben' : 'Einträge',
        text: list => [view === 'task' ? 'Die Aufgaben werden am Gerät entfernt und laufen nicht mehr.' : 'Die Einträge werden am Gerät entfernt und starten nicht mehr mit. Die Programme selbst bleiben installiert.',
            list.some(i => i.system) && 'Darunter sind Einträge des Betriebssystems. Ohne sie können Updates, Wartung oder andere Funktionen ausfallen.'].filter(Boolean).join('\n\n'),
        remove: i => change({ op: 'delete', entry: i.id }, 'Wird gelöscht …', null),
    });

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

    async function remove(i) {
        const lines = [i.system ? 'Der Eintrag gehört zum Betriebssystem. Ohne ihn können Updates, Wartung oder andere Funktionen ausfallen. Meist reicht es, ihn auszuschalten.'
            : i.task ? 'Die Aufgabe wird am Gerät entfernt und läuft nicht mehr.' : 'Der Eintrag wird am Gerät entfernt und startet nicht mehr mit. Das Programm selbst bleibt installiert.',
        i.command && `Befehl: ${i.command}`, 'Das Löschen lässt sich nicht rückgängig machen.'].filter(Boolean);
        if (!await window.bastionConfirm(lines.join('\n\n'), { title: `„${i.name}“ ${i.system ? 'wirklich ' : ''}löschen?`, ok: 'Löschen', danger: true })) return;
        await change({ op: 'delete', entry: i.id }, 'Wird gelöscht …');
    }

    const time = v => v ? new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }) : '–';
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
        if (bulk) tr.append(i.canDelete && !working ? bulk.cell(i.id, i.name, i) : bulk.cell());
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
        const button = (label, path, run, cls = '', off = false) => {
            const b = Object.assign(el('button', `icon-button ${cls}`), { type: 'button', disabled: !ready() || off });
            b.dataset.tip = label; b.setAttribute('aria-label', label);
            b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
            b.addEventListener('click', run);
            act.append(b);
        };
        if (canAct && i.canRun) button('Starten', 'M8 5v14l11-7z', () => run(i), '', !!i.running);
        if (dialog && i.canEdit) button('Bearbeiten', 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', () => edit(i), '', stand.offline);
        if (canEdit && i.canDelete) button('Löschen', 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', () => remove(i), 'danger');
        tr.append(act);
        return tr;
    }

    // ---- Aufgabe anlegen und bearbeiten ----
    const dialog = canEdit ? $('dialog') : null, add = dialog && $('add'), form = dialog && $('form'), f = form?.elements;
    let editing = null, original = null;
    const showError = text => { $('error').textContent = text || ''; $('error').hidden = !text; };
    function fields() {
        for (const n of form.querySelectorAll('[data-as-kind]')) n.hidden = !n.dataset.asKind.split(' ').includes(f.kind.value);
        for (const n of form.querySelectorAll('[data-as-field="command"]')) n.hidden = !!original && original.command == null;
        $('named').hidden = f.user.value !== 'named';
    }
    function fill(plan) {
        original = plan;
        form.reset();
        showError('');
        const p = plan || { name: '', kind: 'daily', user: 'system', time: '03:00', minutes: 60 };
        const option = (select, value, on, label) => { const o = [...select.options].find(x => x.value === value); if (!o) return; o.hidden = !on; if (label) o.textContent = label; };
        option(f.kind, 'cron', p.kind === 'cron');
        option(f.kind, 'keep', p.kind === 'keep', `Unverändert${p.text ? `: ${p.text}` : ''}`);
        option(f.user, 'keep', p.user === 'keep', `Unverändert${p.userText ? `: ${p.userText}` : ''}`);
        f.name.value = p.name; f.name.disabled = !!plan;
        f.command.value = p.command ?? '';
        if (f.arguments) f.arguments.value = p.arguments ?? '';
        if (f.folder) f.folder.value = p.folder ?? '';
        f.kind.value = p.kind;
        f.time.value = p.time || '03:00';
        // Einen Abstand, den die Auswahl nicht kennt, gibt es nur bei dieser Aufgabe.
        f.minutes.querySelectorAll('[data-own]').forEach(o => o.remove());
        const minutes = String(p.minutes || 60);
        if (![...f.minutes.options].some(o => o.value === minutes)) { const o = new Option(`Alle ${minutes} Minuten`, minutes); o.dataset.own = ''; f.minutes.add(o, 0); }
        f.minutes.value = minutes;
        const today = new Date();
        f.date.value = p.date || `${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, '0')}-${String(today.getDate()).padStart(2, '0')}`;
        f.days.value = (p.days || [1]).join(', ');
        f.cron.value = p.cron || '';
        const week = new Set(p.weekdays || [1]);
        form.querySelectorAll('[name="weekday"]').forEach(b => { b.checked = week.has(Number(b.value)); });
        const known = ['system', 'users', 'keep'].includes(p.user);
        f.user.value = known ? p.user : 'named';
        f.person.value = known ? '' : p.user;
        $('hint').textContent = p.hint || ''; $('hint').hidden = !p.hint;
        $('dialog').querySelector('h2').textContent = plan ? `„${plan.name}“ bearbeiten` : 'Aufgabe anlegen';
        $('save').textContent = plan ? 'Speichern' : 'Aufgabe anlegen';
        fields();
    }
    async function edit(i) {
        working = true; render();
        setState('Aufgabe wird gelesen …', 'maint');
        let r;
        try {
            const res = await fetch(`${base}?handler=TaskPlan&entry=${encodeURIComponent(i.id)}`, { headers: { Accept: 'application/json' } });
            r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist gerade nicht erreichbar.' }; }
        working = false;
        await load();
        if (!r.ok) { window.bastionToast(r.message, 'error', 12000); return; }
        editing = i;
        fill(r.plan);
        dialog.showModal();
    }
    async function save(ev) {
        ev.preventDefault();
        const text = n => f[n]?.value.trim() || null, days = f.days.value.split(/[\s,;]+/).filter(Boolean).map(Number);
        if (f.kind.value === 'monthly' && days.some(d => !Number.isInteger(d) || d < 1 || d > 31)) { showError('Bitte die Tage im Monat als Zahlen von 1 bis 31 angeben, zum Beispiel 1, 15.'); return; }
        const plan = {
            name: f.name.value.trim(), kind: f.kind.value, command: original && original.command == null ? null : text('command') ?? '', arguments: text('arguments'), folder: text('folder'),
            user: f.user.value === 'named' ? f.person.value.trim() : f.user.value, time: f.time.value || null, date: f.date.value || null, minutes: Number(f.minutes.value),
            weekdays: [...form.querySelectorAll('[name="weekday"]:checked')].map(b => Number(b.value)), days, cron: text('cron'),
        };
        showError('');
        const button = $('save'), label = button.textContent;
        button.disabled = true; button.textContent = 'Wird gespeichert …';
        const r = await change({ op: editing ? 'edit' : 'create', entry: editing?.id ?? '', plan: JSON.stringify(plan) }, 'Wird gespeichert …', true);
        button.disabled = false; button.textContent = label;
        if (r.ok) dialog.close(); else showError(r.message);
    }
    if (dialog) {
        add.addEventListener('click', () => { editing = null; fill(null); dialog.showModal(); f.name.focus(); });
        form.addEventListener('submit', save);
        f.kind.addEventListener('change', fields);
        f.user.addEventListener('change', () => { fields(); if (f.user.value === 'named') f.person.focus(); });
        dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));
    }

    function render() {
        if (!state) return;
        const notes = [...(state.notes || [])];
        if (state.more) notes.push(`${state.more} weitere Einträge des Systems werden nicht angezeigt.`);
        $('note').hidden = !notes.length; $('note').textContent = notes.join(' ');
        const mine = state.items.filter(i => !!i.task === (view === 'task')), system = mine.filter(i => i.system).length;
        $('system-label').textContent = `Einträge des Systems (${system})`;
        $('system').closest('label').hidden = !system;
        const q = $('filter').value.trim().toLowerCase();
        const list = mine.filter(i => (!i.system || $('system').checked)
            && (!q || [i.name, i.command, i.userText, i.location, i.description, i.schedule].some(v => v?.toLowerCase().includes(q))));
        const columns = Columns[view];
        if (!columns.some(c => c[0] === sort.key)) sort = { key: 'name', dir: 1 };
        $('head').replaceChildren(...(selHead ? [selHead] : []), ...columns.map(([key, label]) => {
            const th = el('th', '', label);
            th.dataset.sort = key;
            if (key === sort.key) th.dataset.dir = sort.dir > 0 ? 'asc' : 'desc';
            th.addEventListener('click', () => { sort = { key, dir: sort.key === key ? -sort.dir : 1 }; render(); });
            return th;
        }), el('th'));
        const value = i => sort.key === 'enabled' ? (i.enabled ? 0 : 1) : ['next', 'last'].includes(sort.key) ? (i[sort.key] ? Date.parse(i[sort.key]) : Infinity) : i[sort.key] || '';
        list.sort((a, b) => {
            const x = value(a), y = value(b);
            return (typeof x === 'number' ? (x === y ? 0 : x < y ? -1 : 1) : x.localeCompare(y, bastionLang.numbers, { numeric: true, sensitivity: 'base' })) * sort.dir || a.name.localeCompare(b.name, bastionLang.numbers);
        });
        if (add) add.disabled = !ready();
        const total = mine.length - ($('system').checked ? 0 : system);
        $('title').textContent = `${view === 'task' ? 'Geplante Aufgaben' : 'Autostart'} (${list.length === total ? total : `${list.length} von ${total}`})`;
        const empty = el('tr'), cell = el('td', 'muted', total ? 'Nichts passt zum Filter.' : system ? 'Nur Einträge des Systems vorhanden.' : 'Keine Einträge.');
        cell.colSpan = columns.length + (bulk ? 2 : 1); empty.append(cell);
        $('rows').replaceChildren(...(list.length ? list.map(row) : [empty]));
    }

    $('filter').addEventListener('input', render);
    $('system').addEventListener('change', render);
    stand = window.bastionStand({ root, setState, load });
    load();
})();
