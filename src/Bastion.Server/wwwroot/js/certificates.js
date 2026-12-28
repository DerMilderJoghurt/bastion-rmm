// Seite „Zertifikate“ (ab 0.104.0): alle Zertifikate aller Geräte, was abläuft, wer es benutzt und ob es sich selbst erneuert.
(() => {
    'use strict';
    const root = document.querySelector('[data-certs]');
    if (!root) return;
    const { el, icon, button, iconButton, call, copy, field, check, input, finds } = window.bastionDom, { item, off } = window.bastionMenu, Pick = window.bastionPick;
    const $ = s => root.querySelector(s), search = $('[data-cert-search]'), customer = $('[data-cert-customer]'), devices = $('[data-cert-devices]'), use = $('[data-cert-use]'), show = $('[data-cert-show]');
    const tiles = $('[data-cert-tiles]'), note = $('[data-cert-note]'), table = $('.cert-table'), tbody = table.tBodies[0], refreshButton = document.querySelector('[data-cert-refresh]'), stateEl = document.querySelector('[data-cert-state]');
    const I = {
        dots: 'M5 12h.01M12 12h.01M19 12h.01', page: 'M6 3h9l4 4v14H6zM14 3v5h5', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', device: 'M3 4h18v12H3zM8 20h8M12 16v4', bin: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3',
        load: 'M20 12a8 8 0 1 1-2.3-5.6M20 3v5h-5', hide: 'M4 4l16 16M10 6a9 9 0 0 1 11 6 13 13 0 0 1-3 4M6.5 7.5A13 13 0 0 0 3 12a9 9 0 0 0 12 5.5', eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z',
    };
    const Soon = 14, Later = 60, Live = 25;
    let view = JSON.parse(document.getElementById('cert-data').textContent), items = [], range = '', live = false;

    const day = v => new Date(v).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' }), stamp = v => new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' });
    const toast = (text, kind, ms) => text && window.bastionToast(text, kind, ms);
    const rest = d => d < -1 ? `seit ${-d} Tagen` : d < 0 ? 'seit heute' : d === 0 ? 'läuft heute ab' : d === 1 ? 'noch 1 Tag' : `noch ${d} Tage`;
    const place = r => [r.customer || 'Nicht zugeordnet', r.site].filter(Boolean).join(' · ');
    const issuer = r => r.self ? 'Selbst ausgestellt' : r.issuer;
    /** Niemand benutzt es. Weiß das Gerät es nicht, zählt es als benutzt. */
    const idle = r => !!r.uses && !r.uses.length && !r.ca;
    const usedBy = r => r.uses?.length ? r.uses : [r.ca ? 'Eigene Zertifizierungsstelle' : r.uses ? 'Niemand' : 'Nicht bekannt'];
    const program = u => u.split(':')[0];
    /** Wer sich selbst erneuert, steht nur dann in den Kacheln, wenn etwas klemmt. */
    const calm = r => r.renew === 'auto' && view.rules.renewOnly && r.days >= 0;
    const Ranges = { gone: r => r.days < 0, soon: r => r.days >= 0 && r.days < Soon && !calm(r), later: r => r.days >= 0 && r.days < Later && !calm(r) };
    const plainTone = r => r.tone || 'plain';

    // ---- Filter ----
    const base = () => view.rows.filter(r => (show.value === 'hidden' ? r.hidden : !r.hidden && (show.value === 'all' || !idle(r))) && Pick.has(customer.value, r.customerId || '') && Pick.has(use.value, usedBy(r).map(program))
        && (!search.value.trim() || finds([r.subject, r.names, r.device, r.customer, r.site, r.issuer, r.thumbprint, r.key, r.state, bastionSay(r.state), ...usedBy(r)].filter(Boolean).join(' '), search.value.replace(/^((?:[0-9a-f]{2}[ :]){3,}[0-9a-f]{2})$/i, m => m.replace(/[ :]/g, '')))));
    function choices() {
        const put = (s, all, list) => { const now = s.value, want = [['', all], ...list]; if (JSON.stringify(want) === s.dataset.list) return; s.dataset.list = JSON.stringify(want); s.replaceChildren(...want.map(([v, t]) => new Option(t, v))); s.value = now; };
        put(customer, 'Alle Kunden', [...new Map(view.rows.filter(r => r.customerId).map(r => [r.customerId, r.customer]))].sort((a, b) => a[1].localeCompare(b[1])));
        put(use, 'Allem', [...new Set(view.rows.flatMap(usedBy).map(program))].sort((a, b) => a.localeCompare(b)).map(u => [u, u]));
        const hidden = view.rows.filter(r => r.hidden).length, o = show.querySelector('[value=hidden]'), text = `${bastionSay('Ausgeblendete')}${hidden ? ` (${hidden})` : ''}`;
        if (o.textContent !== text) o.textContent = text;
        devices.value = view.all ? 'all' : '';
        for (const c of [devices, show]) if (c.dataset.combo) window.bastionCombo(c).sync();
    }

    function drawTiles(rows) {
        const of = k => rows.filter(Ranges[k]), gone = of('gone'), soon = of('soon'), later = of('later'), failed = soon.filter(r => r.renew === 'failed').length, used = gone.filter(r => r.uses?.length).length, cas = later.filter(r => r.ca).length;
        const auto = rows.filter(r => r.renew === 'auto').length, places = new Set(rows.map(r => r.agent)).size;
        const tile = (key, title, n, text, tone) => {
            const b = el('button', `card sv-tile ${n && tone || ''}`, el('span', 'muted', title), el('strong', null, n.toLocaleString(bastionLang.numbers)), el('small', 'muted', text));
            b.type = 'button'; b.setAttribute('aria-pressed', range === key);
            b.addEventListener('click', () => { range = range === key ? '' : key; foot.reset(); render(); });
            return b;
        };
        tiles.replaceChildren(tile('gone', 'Abgelaufen', gone.length, !gone.length ? 'alles in Ordnung' : used ? used === 1 ? 'eines davon noch in Benutzung' : `${used} davon noch in Benutzung` : 'keines nachweislich in Benutzung', gone.some(r => r.tone) ? 'bad' : ''),
            tile('soon', `In den nächsten ${Soon} Tagen`, soon.length, failed ? `davon ${failed} mit gescheiterter Erneuerung` : soon.length ? 'bitte erneuern' : 'nichts zu tun', soon.some(r => r.tone === 'bad') ? 'bad' : 'warn'),
            tile('later', `In den nächsten ${Later} Tagen`, later.length, cas ? cas === 1 ? 'davon eine eigene Zertifizierungsstelle' : `davon ${cas} eigene Zertifizierungsstellen` : later.length ? 'mit denen aus der Kachel davor' : 'nichts zu tun', 'warn'),
            tile('', 'Alle Zertifikate', rows.length, bastionSay(places === 1 ? 'auf einem Gerät' : `auf ${places} Geräten`) + (auto ? `, ${bastionSay(auto === 1 ? 'eines erneuert sich selbst' : `${auto} erneuern sich selbst`)}` : '')));
    }

    // ---- Tabelle ----
    const under = (b, open) => { const q = b.getBoundingClientRect(); open(q.left, q.bottom + 4); };
    const foot = window.bastionPaging.footerAfter(table.parentElement, 'certificates', () => draw());
    const cf = window.bastionFilter.attach(table, { items: () => items, row: line, change: () => { foot.reset(); draw(); } });
    const picks = window.bastionBulk(table, { one: 'Zertifikat', many: 'Zertifikate', actions: [
        { label: 'Ausblenden …', run: rows => hide(rows.filter(r => r.manage && !r.hidden)), when: rows => rows.some(r => r.manage && !r.hidden) }, { label: 'Wieder einblenden', run: rows => reveal(rows.filter(r => r.manage && r.hidden)), when: rows => rows.some(r => r.manage && r.hidden) },
        { label: 'Vom Gerät löschen …', run: rows => remove(rows.filter(r => r.delete)), when: rows => rows.some(r => r.delete) }] });

    function line(r) {
        const name = el('td', 'sys-first', el('span', 'sw-name', r.subject), el('small', 'muted sv-sub', issuer(r)), el('small', `cert-phone ${r.tone}`, rest(r.days)));
        const link = el('a', 'host-link', r.device), where = el('td', null, link, el('small', 'muted sv-sub', place(r))), who = el('td', usedBy(r) === r.uses ? null : 'muted'), all = usedBy(r);
        link.href = `/devices/${r.agent}?tab=system#certs`;
        name.dataset.filter = r.subject; where.dataset.filter = r.device; who.dataset.filter = all.map(u => bastionSay(u)).join('\n');
        who.append(...all.slice(0, 3).map(u => el('span', 'line-row', bastionSay(u))), ...(all.length > 3 ? [el('span', 'muted fine line-row', `und ${all.length - 3} weitere`)] : []));
        const badge = el('span', `badge ${r.tone}`, r.state), stand = el('td', null, badge);
        if (r.renewNote) badge.dataset.tip = r.renewNote; else if (!r.tone) badge.dataset.tip = 'Zählt nicht mit, weil es niemand benutzt.';
        if (r.hidden) stand.append(el('small', 'muted sv-sub', r.hidden.reason));
        const bar = el('span', 'sv-meter ' + (r.tone === 'ok' ? '' : r.tone || 'off'), el('i')), ends = el('td', 'nowrap', el('span', 'cert-end', day(r.to)), el('span', 'sv-percent', bar, el('span', 'fine', rest(r.days))));
        bar.firstChild.style.width = `${Math.max(2, r.life)}%`; ends.dataset.sort = Number(new Date(r.to)); ends.dataset.filter = day(r.to);
        const act = el('td', 'live-actions', iconButton(I.dots, 'Weitere Aktionen', b => under(b, (x, y) => menu(r, x, y))));
        const tr = el('tr', 'clickable', picks.off ? '' : picks.cell(r.id, r.subject, r), name, where, who, stand, ends, act);
        tr.dataset.rowDetails = '';
        tr.addEventListener('click', e => { if (!String(getSelection()) && !e.target.closest('a, button, input, label')) details(r); });
        tr.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); menu(r, e.clientX, e.clientY); });
        return tr;
    }
    function draw() {
        const list = foot.slice(cf.apply(items));
        tbody.replaceChildren(...list.map(line));
        if (list.length) return;
        const td = el('td', 'empty-row', view.rows.length ? show.value === 'hidden' && !view.rows.some(r => r.hidden) ? 'Es ist nichts ausgeblendet.' : 'Nichts passt zum Filter.' : 'Noch keine Zertifikate. Sie kommen mit der nächsten Inventarisierung der Geräte.');
        td.colSpan = table.tHead.rows[0].children.length; tbody.append(el('tr', null, td));
    }
    function render() {
        choices();
        const rows = base();
        drawTiles(rows);
        items = range ? rows.filter(Ranges[range]) : rows;
        const texts = [view.old && (view.old === 1 ? 'Ein Gerät hat einen älteren Agent. Dort steht nicht, wer ein Zertifikat benutzt.' : `${view.old} Geräte haben einen älteren Agent. Dort steht nicht, wer ein Zertifikat benutzt.`),
            view.total > view.rows.length && `Es sind ${view.total.toLocaleString(bastionLang.numbers)} Zertifikate, gezeigt werden ${view.rows.length.toLocaleString(bastionLang.numbers)}. Unbenutzte fallen zuerst weg.`].filter(Boolean);
        note.textContent = texts.map(bastionSay).join(' '); note.hidden = !texts.length;
        const on = new Set(items.filter(r => r.online).map(r => r.agent)).size;
        refreshButton.disabled = live || !on; refreshButton.dataset.tip = on ? 'Fragt die Geräte aus der Liste jetzt ab und ersetzt den gespeicherten Stand.' : 'Keines der Geräte in der Liste ist online.';
        const last = items.reduce((m, r) => !m || r.at < m ? r.at : m, '');
        if (!live) stateEl.textContent = last ? `${bastionSay('Ältester Stand')}: ${stamp(last)}` : '';
        cf.refresh(); draw();
    }

    // ---- Menü und Fenster ----
    const hash = r => r.thumbprint.match(/../g).join(' ');
    /** Auf demselben Gerät liegt schon das nächste für denselben Namen. */
    const newer = r => view.rows.filter(x => x.agent === r.agent && x.id !== r.id && x.subject === r.subject && x.days >= 0 && new Date(x.to) > new Date(r.to)).sort((a, b) => new Date(b.to) - new Date(a.to))[0];
    function menu(r, x, y) {
        const offline = r.online ? '' : 'Dafür muss das Gerät online sein';
        window.bastionMenu(x, y, r.subject, [
            item('details', I.page, 'Einzelheiten') + item('device', I.device, 'Gerät öffnen') + (window.bastionMay('services.view.certificateslive') ? item('live', I.load, 'Gerät jetzt abfragen', off(offline)) : ''),
            item('name', I.copy, 'Namen kopieren') + item('hash', I.copy, 'Fingerabdruck kopieren'),
            (!r.manage ? '' : r.hidden ? item('show', I.eye, 'Wieder einblenden') : item('hide', I.hide, 'Ausblenden …')) + (r.delete ? item('delete', I.bin, 'Vom Gerät löschen …', off(r.locked), 'danger') : ''),
        ], act => ({ details: () => details(r), device: () => { location.href = `/devices/${r.agent}?tab=system#certs`; }, live: () => refreshLive([r.agent]), name: () => copy(r.subject), hash: () => copy(r.thumbprint), hide: () => hide([r]), show: () => reveal([r]), delete: () => remove([r]) })[act]());
    }
    function details(r) {
        const fact = (name, value, o) => value && { name, value: String(value), ...o }, next = newer(r), same = view.rows.filter(x => x.thumbprint === r.thumbprint && x.id !== r.id);
        const facts = [
            fact('Stand', r.state + (r.days < 0 || r.tone !== 'ok' ? `, ${bastionSay(rest(r.days))}` : ''), { badge: plainTone(r) }), fact('Erneuerung', r.renewNote || (r.renew === 'auto' ? 'Erneuert sich selbst' : '')),
            next && fact('Neueres vorhanden', bastionSay('Auf diesem Gerät liegt schon eines für denselben Namen, gültig bis {0}.').replace('{0}', day(next.to))),
            fact('Gilt für', r.names || r.subject), fact('Benutzt von', usedBy(r).map(u => bastionSay(u)).join('\n')), fact('Liegt auch auf', same.map(x => `${x.device} (${bastionSay(idle(x) ? 'unbenutzt' : usedBy(x).join(', '))})`).join('\n')),
            fact('Ausgestellt von', issuer(r)), fact('Gültig', `${day(r.from)} – ${day(r.to)}`), fact('Schlüssel', [r.key, r.hasKey === true ? bastionSay('der private Schlüssel bleibt auf dem Gerät') : r.hasKey === false ? bastionSay('ohne privaten Schlüssel') : ''].filter(Boolean).join(', ')),
            fact('Fingerabdruck', hash(r), { mono: true }), fact('Speicherort', r.stores.join('\n')), fact('Gelesen', stamp(r.at)),
            r.hidden && fact('Ausgeblendet', `${r.hidden.reason} (${r.hidden.by}, ${stamp(r.hidden.at)})`),
        ].filter(Boolean);
        window.bastionDetails(r.subject, [{ facts }], { device: { id: r.agent, name: r.device, place: place(r) }, actions: r.manage ? [r.hidden ? { label: 'Wieder einblenden', run: () => reveal([r]) } : { label: 'Ausblenden …', run: () => hide([r]) }, ...(r.delete ? [{ label: 'Vom Gerät löschen …', danger: true, run: () => remove([r]) }] : [])] : [] });
    }

    // ---- Aktionen ----
    const what = rows => rows.length === 1 ? `„${rows[0].subject}“ (${rows[0].device})` : `${rows.length} Zertifikate`;
    async function send(handler, values) {
        let r;
        try { r = await call('?handler=' + handler, values); } catch (e) { toast(e.message, 'error'); return null; }
        if (r.ok === false) { toast(r.message, 'error'); return null; }
        return r;
    }
    async function hide(rows) {
        if (!rows.length) return;
        const reason = await window.bastionPrompt(rows.length === 1 ? `${what(rows)} ausblenden?\nEs zählt dann nirgends mehr mit. Ein neues Zertifikat erscheint wieder von selbst. Warum?` : `${what(rows)} ausblenden?\nSie zählen dann nirgends mehr mit. Neue Zertifikate erscheinen wieder von selbst. Warum?`, '', { ok: 'Ausblenden', placeholder: 'Zum Beispiel: wird nicht mehr gebraucht', maxLength: 500 });
        if (!reason) return;
        const r = await send('Hide', { ids: rows.map(x => x.id).join(','), reason });
        if (r) { toast(r.message, 'ok'); picks.clear(); reload(); }
    }
    async function reveal(rows) {
        const r = rows.length && await send('Show', { ids: rows.map(x => x.id).join(',') });
        if (r) { toast(r.message, 'ok'); picks.clear(); reload(); }
    }
    async function remove(rows) {
        if (!rows.length) return;
        const later = rows.filter(r => !r.online).length;
        const text = `${what(rows)} löschen?\n${bastionSay('Der Agent prüft vorher, ob es doch jemand benutzt. Programme, die Bastion nicht kennt, sieht er dabei nicht. Zurückholen lässt es sich nur aus einer Sicherung oder mit der ursprünglichen Datei.')}${later ? ' ' + bastionSay(rows.length === 1 ? 'Das Gerät ist offline, Bastion holt es nach.' : 'Geräte, die offline sind, holen es nach.') : ''}`;
        if (!await window.bastionConfirm(text, { danger: true, ok: 'Löschen', items: rows.length > 1 ? rows.map(r => `${r.subject} (${r.device})`) : null })) return;
        const r = await send('Delete', { ids: rows.map(x => x.id).join(',') });
        if (!r) return;
        const bad = r.results.filter(x => !x.ok), waiting = r.results.filter(x => x.queued).length;
        if (bad.length) toast(bad.slice(0, 3).map(x => `${x.device}: ${bastionSay(x.message)}`).join('\n'), 'error', 9000);
        else toast(waiting ? 'Vorgemerkt. Bastion löscht es, sobald das Gerät online ist.' : rows.length === 1 ? 'Gelöscht.' : `${rows.length} Zertifikate gelöscht.`, 'ok');
        picks.clear(); reload();
    }

    /** Fragt Geräte ab, immer ein paar zugleich, und übernimmt jeden Stand sofort. */
    async function refreshLive(ids) {
        if (live || !ids.length) return;
        live = true; refreshButton.disabled = true;
        const bad = [];
        try {
            for (let i = 0; i < ids.length; i += Live) {
                stateEl.textContent = bastionSay(ids.length === 1 ? 'Gerät wird abgefragt …' : `${i} von ${ids.length} Geräten abgefragt …`);
                const r = await call('?handler=Refresh', { ids: ids.slice(i, i + Live).join(',') });
                bad.push(...r.results.filter(x => !x.ok));
                await reload();
            }
            if (bad.length) toast(bad.slice(0, 3).map(x => `${x.device}: ${bastionSay(x.message)}`).join('\n') + (bad.length > 3 ? `\n${bastionSay(`und ${bad.length - 3} weitere`)}` : ''), 'error', 9000);
            else toast(ids.length === 1 ? 'Der Stand ist aktuell.' : `${ids.length} Geräte abgefragt. Der Stand ist aktuell.`, 'ok');
        } catch (e) { toast(e.message, 'error'); }
        live = false; render();
    }

    function rules() {
        const w = window.bastionDialog('Wann Bastion warnt', 'cert-rules'), r = view.rules, days = (v, min) => { const i = input(String(v), { type: 'number' }); i.min = min; i.max = 365; i.required = true; return i; };
        const warn = days(r.warn, 1), bad = days(r.bad, 0), ca = days(r.caWarn, 0), unit = i => el('span', 'cert-days', i, el('span', 'muted', 'Tage vorher'));
        const renew = check('Bei selbst erneuernden nur, wenn die Erneuerung scheitert', r.renewOnly, null, 'Sonst gäbe es alle paar Wochen falschen Alarm.'), unused = check('Unbenutzte Zertifikate mitzählen', r.unused, null, 'Alte Reste im Speicher lösen sonst nie eine Warnung aus.');
        const alarm = el('p', 'notice info-box', bastionSay('Für einen Alarm legst du den Check „Zertifikate“ in ein Check-Paket. Er richtet sich nach diesen Werten.'));
        if (root.dataset.checks) { const a = el('a', null, 'Zu den Check-Paketen'); a.href = '/check-packages'; alarm.append(' ', a); }
        w.content.append(el('div', 'cert-grid', field('Gelb ab', unit(warn)), field('Rot ab', unit(bad)), field('Eigene Zertifizierungsstellen gelb ab', unit(ca), 'Früher, weil daran viele Geräte hängen.')), renew, unused, alarm);
        if (!view.canRules) {
            for (const i of [warn, bad, ca, renew.input, unused.input]) i.disabled = true;
            w.ok.remove(); w.cancel.textContent = 'Schließen'; return;
        }
        w.ok.type = 'submit'; w.ok.textContent = 'Speichern';
        w.d.querySelector('form').addEventListener('submit', async () => {
            w.ok.disabled = true;
            const done = await send('Rules', { warn: warn.value, bad: bad.value, caWarn: ca.value, renewOnly: renew.input.checked, unused: unused.input.checked });
            w.ok.disabled = false;
            if (!done) return;
            window.bastionDialogSaved?.(w.d); w.d.close(); toast(done.message, 'ok'); reload();
        });
    }

    function csv() {
        const q = v => { let s = String(v ?? '').replace(/\r?\n/g, ', '); if (typeof v !== 'number' && /^[=+\-@\t]/.test(s)) s = "'" + s; return `"${s.replace(/"/g, '""')}"`; };
        const rows = [['Zertifikat', 'Weitere Namen', 'Gerät', 'Kunde', 'Standort', 'Benutzt von', 'Stand', 'Gültig ab', 'Läuft ab', 'Tage', 'Aussteller', 'Schlüssel', 'Speicherort', 'Fingerabdruck'].map(h => bastionSay(h)),
            ...cf.apply(items).map(r => [r.subject, r.names, r.device, r.customer, r.site, usedBy(r).map(u => bastionSay(u)).join(', '), bastionSay(r.state), day(r.from), day(r.to), r.days, r.self ? bastionSay('Selbst ausgestellt') : r.issuer, r.key, r.stores.map(s => bastionSay(s)).join(', '), r.thumbprint])];
        const a = el('a'); a.href = URL.createObjectURL(new Blob(['\ufeff' + rows.map(l => l.map(q).join(';')).join('\r\n')], { type: 'text/csv;charset=utf-8' }));
        a.download = 'zertifikate.csv'; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 1000);
    }

    async function reload(quiet) {
        let next;
        try { next = await call('?handler=Data' + (devices.value ? '&all=true' : '')); } catch (e) { if (!quiet) toast(e.message, 'error'); return; }
        if (quiet && (bastionFresh.busy() || live)) return;
        view = next;
        if (!bastionFresh.same('certificates', next) || !quiet) render();
    }

    const linked = new URLSearchParams(location.search);
    if (linked.get('q')) { search.value = linked.get('q'); show.value = 'all'; }
    choices();
    if (linked.get('customer')) customer.value = linked.get('customer');
    search.addEventListener('input', () => { foot.reset(); render(); });
    for (const s of [customer, use, show]) s.addEventListener('change', () => { foot.reset(); render(); });
    devices.addEventListener('change', () => { foot.reset(); reload(); });
    $('[data-cert-rules]').addEventListener('click', rules);
    $('[data-cert-csv]').addEventListener('click', csv);
    refreshButton.addEventListener('click', () => refreshLive([...new Set(items.filter(r => r.online).map(r => r.agent))]));
    render();
    bastionFresh.every(() => reload(true), { seconds: 30, busy: () => root.querySelector('.th-filter[aria-expanded="true"]') });
})();
