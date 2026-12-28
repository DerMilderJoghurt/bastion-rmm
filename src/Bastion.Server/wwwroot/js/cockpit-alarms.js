// Karte „Aktuelle Alarme“ im Cockpit (ab 0.76.1): die neuesten offenen Alarme mit eigenem Filter, den sich Bastion je Benutzer merkt.
// bastionCockpitAlarms.load() füllt die Karte nach, wenn sie erst beim Anpassen dazukommt.
(() => {
    'use strict';
    const root = document.querySelector('[data-section="current-alarms"]');
    if (!root) return;
    const { el, icon, button, input } = window.bastionDom, C = window.bastionChecks, F = window.bastionFilter;
    const $ = name => root.querySelector(`[data-cal-${name}]`), start = JSON.parse($('data').textContent), sensors = new Map(start.sensors.map(s => [s.id, s]));
    const Severity = [['bad', 'Kritisch'], ['warn', 'Warnung']], Source = [['check', 'Check'], ['contact', 'Gerät offline']];
    const Kinds = [['server', 'Server'], ['client', 'Workstation'], ['network', 'Netzwerkgerät'], ['netagent', 'Netzwerkgerät mit Agent'], ['linux', 'Linux'], ['mac', 'Mac']], Empty = { kinds: [], customers: [], tags: [], severity: [], source: [], onlineOnly: false, count: 10 };
    let card = start.card;

    function row(r) {
        const title = [r.customer || bastionSay('Ohne Kunde'), r.device, r.contact ? bastionSay(r.name) : r.name].join(' · ');
        const b = el('button', 'cal-row', el('span', `badge ${r.severity}`, r.severity === 'bad' ? 'Kritisch' : 'Warnung'), el('span', 'cal-text', el('strong', null, title), el('span', 'muted', r.message || r.problem || '–')), el('span', 'muted cal-when', C.when(r.since, false)));
        b.type = 'button'; b.dataset.tip = r.contact ? 'Zum Gerät' : 'Verlauf öffnen';
        const open = () => C.show(r, sensors.get(r.sensor), load);
        b.addEventListener('click', open);
        return window.bastionRowMenu(b, () => [!r.contact && { label: 'Check-Ergebnis öffnen', icon: C.Icons.eye, run: open }, { label: 'Gerät öffnen', icon: 'M3 4h18v12H3zM8 20h8M12 16v4', run: () => { location.href = C.pageOf(r); } },
            { label: 'In neuem Tab öffnen', icon: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', run: () => window.open(C.linkOf(r), '_blank', 'noopener') },
            r.message && { label: 'Meldung kopieren', icon: 'M9 9h11v11H9zM5 15H4V4h11v1', run: () => window.bastionDom.copy(r.message) }].filter(Boolean), title);
    }
    function draw() {
        if (!card) return;
        const { total, any, rows, active } = card, badge = $('filter').querySelector('b');
        badge.hidden = !active; badge.textContent = active; $('filter').classList.toggle('on', active > 0);
        $('summary').textContent = [total === 1 ? '1 offener Alarm' : `${C.number(total)} offene Alarme`, rows.length < total && `die neuesten ${rows.length} stehen hier`, total && 'ein Klick auf eine Zeile öffnet den Verlauf'].filter(Boolean).map(t => bastionSay(t)).join(', ');
        $('list').replaceChildren(...(rows.length ? rows.map(row) : [el('p', 'empty muted', any ? 'Kein offener Alarm passt zum Filter.' : 'Gerade ist kein Alarm offen.')]));
    }
    async function load() {
        const r = await C.get('/cockpit?handler=Alarms');
        if (r.rows) { card = r; draw(); }
    }

    // ---------- Filter ----------
    async function filter() {
        const now = structuredClone(card?.filter || Empty), names = {}, fields = [];
        const choices = C.get('/cockpit?handler=AlarmChoices').then(r => { if (!r.customers) throw new Error(); r.customers.forEach(c => { names[c.id] = c.name; }); return r; });
        const field = (key, label, all, list) => {
            const chosen = F.parse(now[key]), f = window.bastionPick.field({ label, all, chosen, load: list, change() { }, names: v => names[v] ?? list().find?.(x => x[0] === v)?.[2] });
            fields.push({ key, chosen, sync: f.sync });
            return el('div', 'dev-field', label, f.knob);
        };
        const fixed = list => () => list.map(([v, t]) => [v, null, bastionSay(t)]);
        let ok = null;
        const online = input('', { type: 'checkbox' }), count = el('select', 'select', ...[5, 10, 20].map(n => { const o = el('option', null, String(n)); o.value = n; return o; }));
        online.setAttribute('role', 'switch'); online.checked = now.onlineOnly; count.value = now.count;
        const d = C.dialog('cal-filter', C.head('Filter für „Aktuelle Alarme“', () => d.close()),
            el('p', 'muted', 'Leer heißt alles. Der Filter gilt nur für diese Karte und nur für dein Konto.'),
            el('div', 'cal-fields',
                field('kinds', 'Geräteklasse', 'Alle Klassen', fixed(Kinds)),
                field('customers', 'Kunde', 'Alle Kunden', () => choices.then(r => r.customers.map(c => [c.id, null, c.name]))),
                field('tags', 'Kunden-Tag', 'Alle Tags', () => choices.then(r => r.tags.map(t => [t, null, t]))),
                field('severity', 'Schwere', 'Alle', fixed(Severity)),
                field('source', 'Quelle', 'Alle', fixed(Source)),
                el('label', 'dev-field', 'Anzahl', count)),
            el('label', 'asg-switch', online, el('span', 'asg-switch-track'), ' Offline-Geräte ausblenden'),
            el('div', 'modal-actions',
                button('Filter zurücksetzen', 'ghost', () => { fields.forEach(f => { f.chosen.in.clear(); f.chosen.out.clear(); f.sync(); }); online.checked = false; count.value = 10; }),
                button('Abbrechen', 'secondary', () => d.close()), ok = button('Speichern', '', save)));
        // Bis die Namen da sind, stünde bei gewählten Kunden nur die Kennung.
        choices.then(() => fields.forEach(f => f.sync()), () => window.bastionToast('Die Kunden konnten nicht geladen werden.', 'error'));
        async function save() {
            ok.disabled = true;
            try {
                const r = await fetch('/cockpit?handler=AlarmFilter', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: window.bastionDom.token() },
                    body: JSON.stringify({ ...Object.fromEntries(fields.map(f => [f.key, F.build(f.chosen)])), onlineOnly: online.checked, count: +count.value }) });
                if (!r.ok) throw new Error(String(r.status));
                card = await r.json(); draw(); d.close();
            } catch { ok.disabled = false; window.bastionToast('Der Filter konnte nicht gespeichert werden.', 'error'); }
        }
    }
    $('filter').addEventListener('click', filter);
    draw();
    // Die Alarme stehen in der Seite, der Filter vielleicht noch nicht: Dann gilt, was zuletzt gespeichert wurde.
    bastionFresh.data('[data-cal-data]', d => { if (d.card) { card = d.card; draw(); } });
    window.bastionCockpitAlarms = { load: () => card || load() };
})();
