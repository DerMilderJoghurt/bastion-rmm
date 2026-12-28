// Einstellungen → Sensoren (ab 0.70.4, neu ab 0.76.0): Sensoren mit ihren Versionen, dazu suchen, hochladen, testen und freigeben.
(() => {
    'use strict';
    const card = document.querySelector('[data-sensors]');
    if (!card) return;
    const { el, icon, button, iconButton, token, check: tick } = window.bastionDom;
    const table = card.querySelector('table'), box = card.querySelector('.table-scroll'), search = card.querySelector('input[type=search]'), mayRelease = !!card.dataset.canRelease;
    const Icons = { close: 'M6 6l12 12M18 6L6 18', search: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.500' };
    const From = { image: 'Mitgeliefert', upload: 'Hochgeladen', github: 'Von GitHub' };
    let all = [], open = null, ordered = false;

    const size = b => b < 1048576 ? `${Math.max(1, Math.round(b / 1024)).toLocaleString(bastionLang.numbers)} KB` : `${(b / 1048576).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} MB`;
    const when = t => new Date(t).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
    const devices = n => n === 1 ? '1 Gerät' : `${n} Geräte`;
    const active = s => s.versions.find(v => v.active);
    /** Versionen, die neuer als die laufende sind. Die Liste kommt absteigend sortiert. */
    const newer = s => { const i = s.versions.findIndex(v => v.active); return i < 0 ? s.versions : s.versions.slice(0, i); };
    function status(s) {
        const next = newer(s)[0];
        if (!active(s)) return ['warn', next?.needsServer ? 'Braucht neueres Bastion' : 'Noch nicht freigegeben'];
        if (!next) return ['ok', 'Aktuell'];
        return next.needsServer ? ['', 'Neuere braucht Bastion-Update'] : next.test.length ? ['info', 'Neue Version im Test'] : ['warn', 'Neue Version wartet'];
    }
    async function post(handler, body, raw = false) {
        try {
            const r = await fetch('?handler=' + handler, { method: 'POST', headers: { RequestVerificationToken: token(), ...(raw ? { 'Content-Type': 'application/octet-stream' } : {}) }, body: raw ? body : new URLSearchParams(body) });
            if (r.status === 413) return { ok: false, message: 'Die Datei ist zu groß.' };
            return r.ok && !r.redirected ? await r.json() : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
        } catch { return { ok: false, message: 'Keine Verbindung zum Server.' }; }
    }
    const say = r => window.bastionToast(r.message, r.ok ? 'ok' : 'error');

    // ---------------- Liste ----------------
    const found = () => { const words = search.value.toLowerCase().split(/\s+/).filter(Boolean); return all.filter(s => { const t = [s.name, s.id, s.category, s.description, ...s.tags].join(' ').toLowerCase(); return words.every(w => t.includes(w)); }); };
    function row(s) {
        const [tone, text] = status(s), v = active(s);
        const tr = el('tr', 'row-link', el('td', 'wrap', el('strong', 'sw-name', s.name), el('div', 'muted fine', s.description)), el('td', null, s.category), el('td', null, v ? v.version : '–'),
            el('td', null, el('span', 'badge ' + tone, text)), el('td', 'num', String(s.checks)), el('td', null, s.platforms || 'Alle'), el('td', 'nowrap', s.every, s.form?.own && el('div', 'muted fine', 'Eigene Standardwerte')),
            el('td', 'ck-acts', s.form && adjust(s, load)));
        tr.tabIndex = 0;
        tr.dataset.rowDetails = '';
        tr.addEventListener('click', e => { if (!String(getSelection()) && !e.target.closest('button')) show(s.id); });
        tr.addEventListener('keydown', e => { if (e.key === 'Enter' && e.target === tr) show(s.id); });
        return tr;
    }
    const filter = window.bastionFilter.attach(table, { items: found, row, change: () => { foot.reset(); draw(); } });
    const foot = window.bastionPaging.footerAfter(box, 'sensors', () => draw());
    function draw() {
        const list = foot.slice(filter.apply(found())), none = el('td', 'empty', all.length ? 'Nichts gefunden.' : 'Es ist kein Sensor da.');
        none.colSpan = 8;
        table.tBodies[0].replaceChildren(...(list.length ? list.map(row) : [el('tr', null, none)]));
    }
    search.addEventListener('input', () => { foot.reset(); draw(); });

    // ---------------- Ein Sensor ----------------
    function show(id) {
        const s = all.find(x => x.id === id);
        open?.remove();
        if (!s) return;
        const d = open = el('dialog', 'modal sensor-dialog'), [tone, text] = status(s), body = el('tbody');
        for (const v of s.versions) {
            const state = v.active ? ['ok', s.server ? 'Läuft im Server' : v.waiting ? 'Freigegeben' : 'Läuft auf den Geräten'] : v.needsServer ? ['warn', `Braucht Bastion ${v.needsServer}`] : v.released ? ['', 'Abgelöst'] : v.test.length ? ['info', v.test.length === 1 ? 'Auf 1 Testgerät' : `Auf ${v.test.length} Testgeräten`] : v.withdrawn ? ['', 'Zurückgezogen'] : ['warn', 'Nicht freigegeben'];
            const acts = el('td', 'asg-actions ck-acts');
            if (mayRelease && v.id && v.waiting && v.released) acts.append(button('Jetzt an alle', 'small secondary', () => now(s, v)), ' ');
            if (mayRelease && v.id && !v.needsServer) {
                if (!v.released) acts.append(...(s.server ? [] : [button(v.test.length ? 'Testgeräte …' : 'Testen …', 'small secondary', () => testers(s, v)), ' ']), button(s.server || ordered ? 'Freigeben' : 'Für alle freigeben', 'small', () => release(s, v, true)));
                else if (v.active) acts.append(button('Zurückziehen', 'small secondary', () => release(s, v, false)));
            }
            if (mayRelease && v.id && !v.released) acts.append(' ', button('Löschen', 'small danger-outline', () => remove(s, v)));
            body.append(el('tr', null, el('td', null, el('strong', null, v.version)), el('td', null, el('span', 'badge ' + state[0], state[1])), el('td', null, From[v.source] || v.source, v.addedUtc && el('div', 'muted fine', [when(v.addedUtc), v.addedBy].filter(Boolean).join(' · '))), el('td', null, s.server ? v.active ? 'Im Server' : '–' : devices(v.installed), v.waiting > 0 && el('div', 'muted fine', v.waiting === 1 ? '1 Gerät wartet' : `${v.waiting} Geräte warten`)), el('td', null, size(v.size)), el('td', null, v.minAgent), mayRelease && acts));
        }
        const t = el('table', 'devices acts-fixed', el('thead', null, el('tr', null, ...['Version', 'Status', 'Herkunft', 'Installiert', 'Größe', 'Agent ab', mayRelease && ''].filter(h => h !== false).map(h => el('th', h ? null : 'ck-acts', h)))), body);
        t.dataset.cols = 'off';
        d.append(el('div', 'modal-body', el('div', 'modal-head', el('div', null, el('h2', null, s.name), el('p', 'muted fine mono', s.id)), iconButton(Icons.close, 'Schließen', () => d.close())), el('p', null, s.description),
            el('div', 'tags', el('span', 'badge brand', s.category), el('span', 'badge ' + tone, text), ...s.tags.map(x => el('span', 'badge outline', x))), s.form && starts(s), el('h3', null, 'Versionen'), el('div', 'table-scroll', t),
            el('p', 'muted fine', s.server ? 'Es gilt die höchste freigegebene Version. Laufende Checks machen damit einfach weiter.' : 'Die Geräte bekommen die höchste freigegebene Version, sobald sie verbunden sind. Laufende Checks machen damit einfach weiter.')));
        d.addEventListener('close', () => { d.remove(); if (open === d) open = null; });
        document.body.append(d); d.showModal();
    }
    // ---------------- Standardwerte für neue Checks ----------------
    /** „Anpassen“ in der Liste und im Fenster des Sensors. after läuft nach dem Speichern und Zurücksetzen. */
    function adjust(s, after) {
        const f = s.form, b = button('Anpassen', 'small secondary', () => window.bastionChecks.form({
            sensor: f, check: null, defaults: true, title: `Standardwerte: ${s.name}`, ok: 'Speichern', save: v => post('Start', { sensor: s.id, values: JSON.stringify(v) }), done: after,
            note: el('p', 'muted', 'Damit beginnt jeder neue Check dieses Sensors, am Gerät, am Netzwerkgerät und im Check-Paket. Vorhandene Checks bleiben, wie sie sind.'),
            reset: f.own && (async () => {
                if (!await bastionConfirm('Neue Checks beginnen dann wieder mit den Werten, die der Sensor mitbringt.', { title: 'Auf Vorgabe zurücksetzen?', ok: 'Zurücksetzen' })) return false;
                const r = await post('StartReset', { sensor: s.id }); say(r);
                if (r.ok) await after();
                return r.ok;
            }),
        }));
        window.bastionNeed('settings.sensors', b);
        b.dataset.tip = b.dataset.menu = 'Standardwerte für neue Checks anpassen';
        return b;
    }
    function starts(s) {
        const f = s.form, from = f.start, unit = l => { const u = f.values.find(v => v.key === l.value)?.unit; return u ? ` ${u}` : ''; }, num = n => Number(n).toLocaleString(bastionLang.numbers);
        const shown = (x, v) => x.type === 'switch' ? v === 'true' ? 'an' : 'aus' : x.type === 'choice' ? x.choices?.find(c => c.value === v)?.label ?? v : v ? `${x.type === 'number' ? num(v) : v}${x.unit ? ` ${x.unit}` : ''}` : '–';
        const list = el('dl', 'sn-starts'), add = (name, value) => list.append(el('div', null, el('dt', null, name), el('dd', null, value)));
        add('Ausführungs-Takt', s.every);
        for (const x of f.fields) if (x.key !== f.subject && !x.secret) add(x.label, shown(x, from.settings[x.key]));
        for (const l of f.limits) add(l.label, from.limits[l.key] != null ? num(from.limits[l.key]) + unit(l) : 'aus');
        add('Erst melden', from.confirm === 1 ? 'Sofort, nach der ersten Messung' : `Nach ${from.confirm} Messungen in Folge`);
        if (from.silent) add('Alarm auslösen', 'aus');
        return el('section', 'sn-start', el('div', 'sn-start-head', el('h3', null, 'Standardwerte für neue Checks'), el('span', 'badge ' + (f.own ? 'brand' : ''), f.own ? 'Eigene' : 'Vorgabe des Sensors'), el('span', 'remote-spacer'), adjust(s, async () => { await load(); show(s.id); })), list,
            f.own && s.ownUtc && el('p', 'muted fine', `Geändert ${when(s.ownUtc)}${s.ownBy ? ` von ${s.ownBy}` : ''}. Ein Update des Sensors überschreibt sie nicht.`));
    }
    async function release(s, v, on) {
        const text = on ? s.server ? 'Bastion misst ab der nächsten Messung damit. Der Server startet dafür nicht neu, und die Geräte brauchen nichts.' : ordered ? 'Die Geräte bekommen sie in der eingestellten Reihenfolge.' : `Alle Geräte mit einem Check dieser Art messen dann mit ${s.name} ${v.version}${s.checks ? '' : '. Zurzeit gibt es noch keinen'}.` : `Danach gilt wieder die Version davor. Gibt es keine, laufen die Checks dieser Art nicht mehr.`;
        if (!await bastionConfirm(text, { title: on ? `${s.name} ${v.version} freigeben?` : `${s.name} ${v.version} zurückziehen?`, ok: on ? s.server || ordered ? 'Freigeben' : 'Für alle freigeben' : 'Zurückziehen', danger: !on })) return;
        const r = await post('Release', { version: v.id, release: on });
        say(r); await load(); show(s.id);
    }
    async function remove(s, v) {
        if (!await bastionConfirm('Die Datei wird vom Server gelöscht. Auch die Suche auf GitHub holt diese Version dann nicht mehr.', { title: `${s.name} ${v.version} löschen?`, ok: 'Löschen', danger: true })) return;
        const r = await post('Delete', { version: v.id });
        say(r); await load(); show(s.id);
    }
    async function now(s, v) {
        if (!await bastionConfirm('Die wartenden Geräte bekommen die Version ohne Rücksicht auf Reihenfolge, Uhrzeit und Fehler. Geräte mit „Nur von Hand“ bleiben außen vor.', { title: `${s.name} ${v.version} jetzt an alle?`, ok: 'Jetzt an alle' })) return;
        const form = el('form');
        form.method = 'post'; form.action = '?handler=Now';
        for (const [name, value] of [['version', v.id], ['__RequestVerificationToken', token()]]) { const i = el('input'); i.type = 'hidden'; i.name = name; i.value = value; form.append(i); }
        document.body.append(form); form.submit();
    }
    /** Geräte auswählen, die eine Version schon vor der Freigabe bekommen. */
    async function testers(s, v) {
        const list = await fetch('?handler=Devices', { cache: 'no-store' }).then(r => r.ok && !r.redirected ? r.json() : null, () => null);
        if (!list) { window.bastionToast('Die Geräte lassen sich gerade nicht laden.', 'error'); return; }
        const chosen = new Set(v.test), q = el('input'), rows = el('div', 'sn-devices'), d = el('dialog', 'modal'), left = el('span', 'muted fine');
        q.type = 'search'; q.placeholder = 'Gerät oder Kunde suchen …';
        const drawList = () => {
            const words = q.value.trim().toLowerCase().split(/\s+/).filter(Boolean), hits = list.filter(x => words.every(w => `${x.name} ${x.customer || ''}`.toLowerCase().includes(w))).sort((a, b) => chosen.has(b.id) - chosen.has(a.id));
            rows.replaceChildren(...hits.slice(0, 200).map(x => { const c = tick(x.name, chosen.has(x.id), on => { if (on) chosen.add(x.id); else chosen.delete(x.id); left.textContent = `${chosen.size} ausgewählt`; }, [x.customer, x.online ? 'Online' : 'Offline'].filter(Boolean).join(' · ')); return c; }));
            if (!hits.length) rows.append(el('p', 'muted', list.length ? 'Kein Gerät passt zur Suche.' : 'Kein Gerät hat schon einen Agent, der Checks kann.'));
            left.textContent = `${chosen.size} ausgewählt`;
        };
        q.addEventListener('input', drawList); drawList();
        const ok = button('Übernehmen', '', async () => {
            ok.disabled = true;
            const body = new URLSearchParams({ version: v.id }); for (const x of chosen) body.append('device', x);
            const r = await post('Test', body); say(r); ok.disabled = false;
            if (r.ok) { d.close(); await load(); show(s.id); }
        });
        d.append(el('div', 'modal-body', el('div', 'modal-head', el('h2', null, `${s.name} ${v.version} testen`), iconButton(Icons.close, 'Schließen', () => d.close())), el('p', 'muted', 'Diese Geräte messen schon vor der Freigabe mit der neuen Version. Alle anderen bleiben bei der bisherigen.'),
            el('label', 'tokens-search', icon(Icons.search), q), rows, el('div', 'modal-actions', left, el('span', 'remote-spacer'), button('Abbrechen', 'secondary', () => d.close()), ok)));
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal(); q.focus();
    }

    // ---------------- Hochladen ----------------
    const upload = document.querySelector('[data-sn-upload]'), file = document.querySelector('[data-sn-file]');
    upload?.addEventListener('click', () => file.click());
    file?.addEventListener('change', async () => {
        const f = file.files[0]; file.value = '';
        if (!f) return;
        upload.disabled = true; const r = await post('Upload', f, true); upload.disabled = false;
        say(r); if (r.ok) load();
    });

    async function load() {
        const r = await fetch('?handler=List', { cache: 'no-store' }).then(x => x.ok && !x.redirected ? x.json() : null, () => null);
        if (!r) { window.bastionToast('Die Sensoren lassen sich gerade nicht laden.', 'error'); return; }
        all = r.sensors.sort((a, b) => a.name.localeCompare(b.name, bastionLang.numbers));
        card.querySelector('[data-sn-plans]').textContent = `Vorschau-Liste ${r.plans.version} mit ${r.plans.count} Einträgen, ${bastionSay(r.plans.fetched ? 'von GitHub' : 'mitgeliefert')}`;
        ordered = r.ordered;
        draw();
    }
    load();
})();
