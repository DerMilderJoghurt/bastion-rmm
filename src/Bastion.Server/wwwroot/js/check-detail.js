// Einzelansicht eines Checks (ab 0.76.0): Kennzahlen, Diagramm, Verlauf und alle Messungen, dazu das Fenster „Meldung“.
(() => {
    'use strict';
    const { el, icon, button, iconButton, input, copy } = window.bastionDom;
    const C = window.bastionChecks, { Icons, badge, number, when } = C;
    const Ranges = [[3, 'Letzte 3 h'], [6, '6 h'], [12, '12 h'], [24, '24 h'], [72, '3 Tage']];
    const Colors = ['var(--ok)', 'var(--warn)', 'var(--brand-hi)', '#60a5fa'], Tone = { ok: 'var(--ok)', warn: 'var(--warn)', bad: 'var(--bad)', unknown: 'var(--off)', na: 'var(--off)' };
    const Weight = { bad: 3, warn: 2, unknown: 1, ok: 0 };
    const svg = (tag, attrs, ...kids) => { const e = document.createElementNS('http://www.w3.org/2000/svg', tag); for (const [k, v] of Object.entries(attrs || {})) e.setAttribute(k, v); e.append(...kids.filter(k => k != null)); return e; };
    let range = 24, picked = null;

    // ---------- Einzelheiten einer Messung ----------
    const Marks = { ok: 'ok', warn: 'warn', bad: 'bad' }, Loud = { bad: 0, warn: 1 };
    const folded = new Set(JSON.parse(localStorage.getItem('bastion.check.parts') || '[]'));
    /** Eine Zeile je Bauteil: links sein Zustand, rechts der Wert (ab 0.92.0). parts kommt aus Checks/CheckParts.cs. */
    function list(parts) {
        const line = r => el('div', `ckl-row ${r.status}`, Marks[r.status] ? badge(Marks[r.status]) : r.status === 'skip' ? el('span', 'badge outline ck-status', 'Ausgelassen') : el('span'),
            el('span', 'ckl-name', el('strong', null, r.label), r.state && el('small', 'ckl-state', r.state), r.hint && el('small', 'muted', r.hint)), el('span', 'ckl-value', r.text || ''));
        // Was auffällt, steht oben: die Bereiche und darin die Zeilen. Der Rest bleibt in seiner Reihenfolge.
        const rank = r => Loud[r.status] ?? 2, worst = g => Math.min(...g.rows.map(rank));
        const groups = [...parts.groups].sort((a, b) => worst(a) - worst(b)).map(g => {
            const rows = [...g.rows].sort((a, b) => rank(a) - rank(b)), off = rows.filter(r => r.status in Loud).length;
            const box = el('details', 'ckl-group', el('summary', null, icon('M9 6l6 6-6 6'), el('span', null, g.title), off > 0 && el('span', `badge ${rows[0].status}`, `${number(off)} auffällig`), el('span', 'muted fine ckl-count', number(rows.length))), ...rows.map(line));
            box.open = !folded.has(g.title);
            box.addEventListener('toggle', () => { if (box.open) folded.delete(g.title); else folded.add(g.title); try { localStorage.setItem('bastion.check.parts', JSON.stringify([...folded])); } catch { /* dann eben nur für diese Seite */ } });
            return box;
        });
        return el('div', 'ckl', ...groups, parts.cut && el('p', 'muted fine ckl-cut', 'Hier fehlt etwas: Der Agent auf dem messenden Gerät ist noch zu alt für die ganze Liste. Nach seinem Update ist sie vollständig.'));
    }
    const Words = { ok: 'OK', warn: 'Warnung', bad: 'Kritisch', skip: 'Ausgelassen', info: '' };
    /** Lauf eines Skripts (ab 0.111.0): Rückgabewert, gestaltetes Ergebnis, übergebene Werte und die Ausgabe im Original. */
    const played = run => { const box = el('div', 'lb lb-run'); window.bastionScripts.paint(box, run); return box; };
    const plain = d => !d ? '' : d.run ? [d.run.output, d.run.errors].filter(Boolean).join('\n\n') : d.parts ? d.parts.groups.map(g => [g.title, ...g.rows.map(r => '  ' + [Words[r.status] && `[${bastionSay(Words[r.status])}]`, r.text ? `${r.label}: ${r.text}` : r.label, r.state && `(${r.state})`, r.hint && `· ${r.hint}`].filter(Boolean).join(' '))].join('\n')).join('\n\n') : d.detail || '';
    const whole = d => d.run ? played(d.run) : d.parts ? list(d.parts) : el('pre', 'ck-message-text', d.detail);
    const any = d => d?.ok && (d.run || d.parts || d.detail);
    /** Fenster mit dem ganzen Text einer Messung. details(at) holt ihre Einzelheiten, wenn m.more sagt, dass es welche gibt. */
    function message(m, details) {
        let more = null;
        const place = el('div', 'ck-message-more', el('span', 'muted', 'Lade …')); place.hidden = !m.more || !details;
        const d = C.dialog('ck-message', C.head('Meldung', () => d.close()), el('div', 'ck-message-top', badge(m.status), el('span', 'muted', when(m.at)), ...tags(m)), el('p', 'ck-message-main', m.message || '–'), place,
            el('div', 'modal-actions', button('Kopieren', 'secondary', () => copy([m.message, plain(more)].filter(Boolean).join('\n\n'))), button('Schließen', '', () => d.close())));
        if (!place.hidden) details(m.at).then(r => { more = r; if (any(r)) place.replaceChildren(whole(r)); else place.hidden = true; d.classList.toggle('wide', !!(r.parts || r.run)); });
        return d;
    }

    function tags(m) {
        const late = m.late && el('span', 'badge outline', 'Spät geliefert');
        if (late) late.dataset.tip = 'Kam erst lange nach der Messung bei Bastion an, zum Beispiel weil das Gerät keine Verbindung hatte. Solche Ergebnisse öffnen keinen Alarm.';
        return [m.manual && el('span', 'badge outline', 'Von Hand'), late, m.heal && el('span', 'badge info', 'Selbstheilung gestartet'), m.healed && el('span', 'badge ok', 'Selbst geheilt')];
    }

    /** Runde Zahl für die Achse, die mindestens max erreicht. */
    function top(max) {
        if (!(max > 0)) return 1;
        const p = 10 ** Math.floor(Math.log10(max));
        return [1, 2, 2.5, 4, 5, 8, 10].map(f => f * p).find(n => n >= max * 1.05) ?? 20 * p;
    }

    /** o = { points, from, to, lines: [{ value, label }], limits: [{ at, level, label }], unit, digits, interval } */
    function chart(host, o) {
        const W = Math.max(320, host.clientWidth), H = 250, L = 46, R = 12, T = 12, B = 26, w = W - L - R, h = H - T - B;
        const values = o.points.flatMap(p => o.lines.map(l => p.values[l.value]).filter(v => v != null)), peak = Math.max(0, ...values);
        // Ein Grenzwert weit über allen Messungen würde die Kurve flach drücken.
        const limits = o.limits.filter(l => l.at <= peak * 1.8), high = top(Math.max(peak, ...limits.map(l => l.at)));
        const X = at => L + (at - o.from) / (o.to - o.from) * w, Y = v => T + (1 - v / high) * h;
        const root = svg('svg', { viewBox: `0 0 ${W} ${H}`, width: W, height: H, class: 'cd-chart', role: 'img', 'aria-label': o.title });
        for (let i = 0; i <= 4; i++) {
            const v = high * i / 4;
            root.append(svg('path', { d: `M${L} ${Y(v)}H${W - R}`, class: 'grid' }), svg('text', { x: L - 8, y: Y(v) + 4, 'text-anchor': 'end' }, number(v, high < 4 ? 1 : high < 10 && v % 1 ? 1 : 0)));
        }
        const long = o.to - o.from > 36 * 36e5, ticks = Math.max(2, Math.min(8, Math.floor(w / 130)));
        for (let i = 0; i <= ticks; i++) {
            const at = o.from + (o.to - o.from) * i / ticks;
            root.append(svg('text', { x: X(at), y: H - 6, 'text-anchor': i === 0 ? 'start' : i === ticks ? 'end' : 'middle' }, new Date(at).toLocaleString(bastionLang.dates, long ? { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' } : { hour: '2-digit', minute: '2-digit' })));
        }
        // Wo nichts gemessen wurde, bricht die Linie ab.
        const gap = Math.max(o.interval * 3000, (o.to - o.from) / Math.max(1, o.points.length) * 3), main = o.lines[0].value;
        const runs = (key) => { const out = []; let run = null, last = 0; for (const p of o.points) { const v = p.values[key]; if (v == null || last && p.at - last > gap) run = null; if (v != null) { if (!run) out.push(run = []); run.push([X(p.at), Y(v)]); } last = p.at; } return out; };
        let dead = null;
        const zones = [];
        o.points.forEach((p, i) => {
            if (p.values[main] != null || p.status === 'unknown') { dead = null; return; }
            const a = X(i ? Math.max(o.points[i - 1].at, p.at - o.interval * 1000) : p.at - o.interval * 1000), b = X(p.at);
            if (dead && a - dead[1] < 1.5) dead[1] = b; else zones.push(dead = [a, b]);
        });
        for (const [a, b] of zones) root.append(svg('rect', { x: Math.max(L, a), y: T, width: Math.max(2, b - Math.max(L, a)), height: h, fill: 'var(--bad)', opacity: .16 }));
        const drawn = o.lines.map((l, i) => ({ ...l, color: Colors[i % Colors.length], runs: runs(l.value) }));
        const line = r => 'M' + r.map(p => p.map(n => n.toFixed(1)).join(' ')).join('L');
        for (const l of [...drawn].reverse()) for (const r of l.runs) if (r.length > 1) root.append(svg('path', { d: `${line(r)}L${r.at(-1)[0].toFixed(1)} ${Y(0)}L${r[0][0].toFixed(1)} ${Y(0)}Z`, fill: l.color, opacity: .15 }));
        for (const l of limits) root.append(svg('path', { d: `M${L} ${Y(l.at)}H${W - R}`, stroke: l.level === 'error' ? 'var(--bad)' : 'var(--warn)', 'stroke-dasharray': '5 4', fill: 'none' }), svg('text', { x: W - R - 2, y: Y(l.at) - 5, 'text-anchor': 'end', style: `fill:${l.level === 'error' ? 'var(--bad)' : 'var(--warn)'}` }, l.label));
        for (const l of [...drawn].reverse()) for (const r of l.runs) root.append(r.length > 1 ? svg('path', { d: line(r), stroke: l.color, 'stroke-width': 1.8, fill: 'none', 'stroke-linejoin': 'round' }) : svg('circle', { cx: r[0][0], cy: r[0][1], r: 2.5, fill: l.color }));
        if (!o.points.length) root.append(svg('text', { x: L + w / 2, y: T + h / 2, 'text-anchor': 'middle', class: 'none' }, 'In diesem Zeitraum gibt es keine Messungen.'));

        // Unter der Maus: Zeitpunkt und Werte der nächsten Messung.
        const cross = svg('path', { class: 'cross', visibility: 'hidden' }), dots = drawn.map(l => svg('circle', { r: 3.5, fill: l.color, visibility: 'hidden' })), tip = el('div', 'cd-tip');
        tip.hidden = true;
        root.append(cross, ...dots);
        const leave = () => { tip.hidden = true; cross.setAttribute('visibility', 'hidden'); dots.forEach(d => d.setAttribute('visibility', 'hidden')); };
        root.addEventListener('pointermove', e => {
            if (!o.points.length) return;
            const box = root.getBoundingClientRect(), x = (e.clientX - box.left) * W / box.width, at = o.from + (x - L) / w * (o.to - o.from);
            let lo = 0, hi = o.points.length - 1;
            while (hi - lo > 1) { const mid = lo + hi >> 1; if (o.points[mid].at < at) lo = mid; else hi = mid; }
            const p = Math.abs(o.points[lo].at - at) < Math.abs(o.points[hi].at - at) ? o.points[lo] : o.points[hi], px = X(p.at);
            cross.setAttribute('d', `M${px} ${T}V${T + h}`); cross.setAttribute('visibility', 'visible');
            drawn.forEach((l, i) => { const v = p.values[l.value]; dots[i].setAttribute('visibility', v == null ? 'hidden' : 'visible'); if (v != null) { dots[i].setAttribute('cx', px); dots[i].setAttribute('cy', Y(v)); } });
            tip.replaceChildren(el('strong', null, when(p.at)), ...(p.values[main] == null ? [el('span', null, 'Keine Antwort')] : drawn.map(l => { const s = el('span', null, el('i'), `${l.label} ${number(p.values[l.value], o.digits)} ${o.unit}`); s.firstChild.style.background = l.color; return s; })));
            tip.hidden = false;
            tip.style.left = `${Math.min(host.clientWidth - tip.offsetWidth - 4, Math.max(4, px * box.width / W + 12 > host.clientWidth - tip.offsetWidth ? px * box.width / W - tip.offsetWidth - 12 : px * box.width / W + 12))}px`;
        });
        root.addEventListener('pointerleave', leave);
        host.replaceChildren(root, tip);
    }

    /** Ein Balken je Messung. Sind es zu viele, steht jeder für mehrere und zeigt die schlechteste. */
    function strip(host, points, open) {
        const most = Math.max(60, Math.floor(host.clientWidth / 5)), size = Math.ceil(points.length / most), bars = [];
        for (let i = 0; i < points.length; i += size || 1) {
            const part = points.slice(i, i + size), worst = part.reduce((a, b) => Weight[b.status] > Weight[a.status] ? b : a), b = el('button');
            b.type = 'button'; b.style.background = Tone[worst.status]; b.dataset.tip = `${when(worst.at)}\n${bastionSay(C.badge(worst.status).textContent)}${worst.message ? `: ${worst.message}` : ''}`; b.setAttribute('aria-label', b.dataset.tip);
            if (worst.message !== undefined) b.addEventListener('click', () => open(worst));
            bars.push(b);
        }
        host.replaceChildren(...bars);
    }

    /**
     * o = { row, sensor, agent: Id des Geräts, device, href: Seite des Geräts (nur, wo man nicht schon dort ist), url(from, to, hours), canEdit, run(), edit(), remove(), toggle(on), certify(fingerprint), closed() }. Liefert { update(row) } für neue Ergebnisse aus der Liste.
     */
    function open(o) {
        const may = what => window.bastionMay('checks.edit.' + what);
        let row = o.row, data = null, shown = 0, newest = null, asked = null;
        const details = at => C.get(`${o.url(null, null, 24)}&at=${+new Date(at)}`);
        const s = o.sensor, view = s.view, main = s.values.find(v => v.key === view.main) || { unit: '', decimals: 0, label: 'Wert' }, unit = main.unit || '';
        const run = button('', '', async () => { run.disabled = true; await o.run(); run.disabled = !row.enabled; load(); });
        run.append(icon(Icons.play), ' Jetzt ausführen');
        const on = C.switcher(row.enabled, 'Check ein- oder ausschalten'), box = on.querySelector('input');
        box.addEventListener('click', e => { e.preventDefault(); o.toggle(!row.enabled); });
        const pinned = el('p', 'muted fine cd-cert');
        const title = el('h2'), sub = el('small', 'muted'), now = el('section', 'card cd-now'), notes = el('div', 'cd-notes'), inside = el('section', 'card cd-box cd-inside'), tiles = el('div', 'cd-tiles');
        const chips = el('div', 'ck-chips'), from = input('', { type: 'datetime-local', label: 'von' }), to = input('', { type: 'datetime-local', label: 'bis' }), custom = el('span', 'cd-custom', from, el('span', 'muted', 'bis'), to, button('Anzeigen', 'small secondary', () => { if (from.value && to.value) { picked = [new Date(from.value), new Date(to.value)]; range = 0; draw(); load(); } }));
        const legendOf = lines => el('span', 'cd-legend', ...lines.map((l, i) => { const x = el('span', null, el('i'), l.label); x.firstChild.style.background = Colors[i]; return x; }));
        const others = (view.more || []).map(c => ({ ...c, def: s.values.find(v => v.key === c.lines[0].value) || {}, plot: el('div', 'cd-plot') }));
        const plot = el('div', 'cd-plot'), bars = el('div', 'cd-bars'), counted = el('span', 'muted fine'), legend = legendOf(view.lines);
        // SNMP-Vorlagen: Welche Werte es gibt, steht erst im Verlauf. Je Einheit ein Diagramm, höchstens vier Linien darin.
        const seriesBox = el('div', 'cd-series'); seriesBox.hidden = true; let drawn = [], drawnFor = '';
        const script = s.id === 'script', notices = el('section', 'card cd-box cd-alarms'); notices.hidden = true;
        const table = el('table', 'devices cd-table', el('thead', null, el('tr', null, el('th', null, 'Zeitpunkt'), el('th', null, 'Status'), el('th', 'num', script ? 'Exit-Code' : `${main.label}${unit ? ` (${unit})` : ''}`), el('th', null, 'Meldung'), el('th', 'num', script ? 'Dauer (s)' : 'Dauer (ms)')))), body = el('tbody'), scroll = el('div', 'table-scroll', table);
        table.dataset.cols = script ? 'check-results-script' : 'check-results'; table.append(body);
        const tableBox = el('section', 'card', scroll), more = el('p', 'muted fine cd-more');
        const visit = o.href && el('a', 'button secondary small', icon('M3 5h18v11H3zM9 20h6M12 16v4'), ' Zum Gerät');
        if (visit) visit.href = o.href;
        inside.hidden = true;
        const past = window.bastionAlarm.box({ check: row.id, device: o.agent });
        const source = script && window.bastionMay('library.view') && row.edit.settings.script && el('a', 'button secondary small', icon(window.bastionScripts.Icons.code), ' Skript ansehen');
        if (source) source.href = `/library?open=${row.edit.settings.script}`;
        const plotTitle = el('h3', null, view.title), mainBox = el('section', 'card cd-box', el('div', 'cd-box-head', plotTitle, legend), plot), d = C.dialog('cd', el('div', 'modal-head cd-head', C.sensorIcon(s, true), el('div', 'cd-title', title, sub), el('span', 'remote-spacer'), on, visit, o.ask && window.bastionAiAsk?.('check', o.ask), source, o.canEdit && may('run') && run, o.canEdit && may('change') && iconButton(Icons.edit, 'Bearbeiten', () => o.edit()), o.canEdit && may('delete') && iconButton(Icons.trash, 'Löschen', () => o.remove(), 'danger'), iconButton(Icons.close, 'Schließen', () => d.close())),
            el('div', 'cd-body', notes, now, pinned, past.el, inside, el('div', 'cd-range', chips, custom), tiles, mainBox, seriesBox, ...others.map(c => el('section', 'card cd-box', el('div', 'cd-box-head', el('h3', null, c.title), legendOf(c.lines)), c.plot)), el('section', 'card cd-box', el('div', 'cd-box-head', el('h3', null, 'Status-Verlauf'), counted), bars), notices, tableBox, more));
        if (!o.canEdit || !may('switch')) box.disabled = true;

        const line = m => {
            const text = el('button', 'cd-text', m.message || '–'); text.type = 'button'; text.dataset.tip = text.dataset.menu = 'Ganze Meldung anzeigen'; text.addEventListener('click', () => message(m, details));
            const value = script ? data?.script?.codes[m.at] : m.values[main.key];
            return el('tr', null, el('td', 'nowrap', when(m.at)), el('td', null, badge(m.status)), el('td', 'num', value == null ? el('span', 'muted', '–') : number(value, script ? 0 : main.decimals)), el('td', null, text, ...tags(m)), el('td', 'num', script ? number(m.duration / 1000, 1) : number(m.duration)));
        };
        const filter = window.bastionFilter.attach(table, { url: false, items: () => data?.rows || [], row: line, change: () => { foot.reset(); rows(); } });
        const foot = window.bastionPaging.footerAfter(scroll, 'check-results', () => rows());
        const rows = () => {
            const part = foot.slice(filter.apply(data?.rows || []));
            body.replaceChildren(...part.map(line));
            if (!part.length) { const td = el('td', 'empty-row', data ? 'Keine Messungen.' : 'Lade …'); td.colSpan = 5; body.append(el('tr', null, td)); }
        };

        /** Die Fernwartungskarte zeigt ein anderes Zertifikat als bisher (ab 0.92.0). */
        function certificate(c) {
            if (!c?.offered) return null;
            const box = el('div', 'notice warn-box cd-other', el('strong', null, 'Die Karte zeigt ein anderes Zertifikat'),
                el('span', null, 'Nach einem Firmware-Update, einem Zurücksetzen oder einem Tausch der Karte ist das normal. Sonst könnte sich dort ein anderes Gerät als die Karte ausgeben und das Kennwort abfangen. Solange es niemand bestätigt, misst der Check nichts.'),
                el('dl', null, el('dt', null, 'Bisher'), el('dd', null, el('code', null, c.known)), el('dt', null, 'Neu'), el('dd', null, el('code', null, c.offered), el('small', 'muted', `seit ${when(c.offeredAt, false)}`))));
            if (c.fixed) box.append(el('span', null, 'Im Check ist ein Fingerabdruck fest eingetragen. Trage dort den neuen ein oder leere das Feld, dann merkt Bastion ihn sich selbst.'));
            else if (o.canEdit && may('change')) {
                const yes = button('Neues Zertifikat bestätigen', 'small', async () => {
                    if (!await window.bastionConfirm('Bastion meldet sich danach wieder an der Karte an. Bestätige es nur, wenn du weißt, warum es sich geändert hat.', { title: 'Neues Zertifikat bestätigen?', ok: 'Bestätigen' })) return;
                    yes.disabled = true; await o.certify(c.offered); yes.disabled = false;
                });
                box.append(el('div', null, yes));
            }
            return box;
        }
        function known(c) {
            pinned.hidden = !c || c.fixed || !!c.offered && !(o.canEdit && may('change'));
            if (pinned.hidden) return;
            const text = el('span', null, c.by ? `Zertifikat der Karte bestätigt von ${c.by} am ${when(c.since, false)}` : `Zertifikat der Karte gemerkt am ${when(c.since, false)}`), forget = el('button', 'link-button', 'Vergessen');
            forget.type = 'button';
            forget.addEventListener('click', async () => {
                if (await window.bastionConfirm('Bastion nimmt dann bei der nächsten Messung das Zertifikat, das die Karte zeigt, ohne es mit dem bisherigen zu vergleichen.', { title: 'Zertifikat vergessen?', ok: 'Vergessen', danger: true })) await o.certify('');
            });
            text.dataset.tip = c.known;
            pinned.replaceChildren(text, ...(o.canEdit && may('change') ? [forget] : []));
        }

        function draw() {
            title.replaceChildren(o.device.name, o.device.customer ? el('span', 'muted', ` · ${o.device.customer}`) : '', el('span', 'badge brand', s.title));
            sub.textContent = row.address || '';
            box.checked = row.enabled; run.disabled = !row.enabled || !!row.problem;
            box.disabled = !o.canEdit || !may('switch') || row.locked;
            const text = el('button', 'cd-text', row.message || (row.status === 'pending' ? 'Noch nicht gemessen' : '–')); text.type = 'button'; text.disabled = !row.message;
            text.addEventListener('click', () => message({ status: row.measured, at: row.at, message: row.message, more: !!row.at }, async () => newest ?? details(row.at)));
            now.replaceChildren(el('div', null, el('strong', null, row.name), el('span', 'muted fine', s.title, ' · ', row.live ? el('span', 'ck-live', 'Live') : row.every, ...(row.package ? [' · ', el('span', null, `Paket „${row.package.name}“`)] : [])), text), el('div', 'cd-now-right', C.state(row), row.at ? el('span', 'muted fine', when(row.at)) : null, row.since && row.status !== 'ok' && row.status !== 'off' ? el('span', 'muted fine', `seit ${when(row.since, false)}`) : null));
            const hints = [row.problem, row.streak > 0 && row.status === 'ok' && row.enabled ? `Die letzte Messung war nicht in Ordnung. Der Status ändert sich erst nach ${row.edit.confirm} Messungen in Folge, bisher ${row.streak}.` : null, row.stale ? 'Seit mehreren Intervallen ist keine Messung angekommen.' : null].filter(Boolean);
            notes.replaceChildren(...[certificate(row.certificate)].filter(Boolean), ...hints.map(t => el('div', 'notice warn-box', t)));
            known(row.certificate);
            chips.replaceChildren(...[...(row.live ? [[-1, 'Live']] : []), ...Ranges, [0, 'Benutzerdefiniert']].map(([h, t]) => { const b = el('button', h === range ? 'on' : null, t); b.type = 'button'; b.addEventListener('click', () => { if (h) { range = h; picked = null; draw(); load(); } else { range = 0; fill(); draw(); from.focus(); } }); return b; }));
            custom.hidden = range !== 0;
            plotTitle.textContent = `${view.title}${row.address ? ` — ${row.address}` : ''}`;
        }
        /** Einzelheiten der letzten Messung, unabhängig vom Zeitraum darunter. */
        async function look() {
            if (!row.at || asked === row.at) return;
            const at = asked = row.at, r = await details(at);
            if (at !== asked || !d.open) return;
            newest = r.ok ? r : null; inside.hidden = !any(r);
            if (inside.hidden) return;
            const count = r.parts && el('span', 'muted fine', r.parts.total === 1 ? '1 Eintrag' : `${number(r.parts.total)} Einträge`);
            inside.replaceChildren(el('div', 'cd-box-head', el('h3', null, 'Einzelheiten'), el('span', 'cd-inside-acts', count, iconButton(Icons.copy, 'Kopieren', () => copy([row.message, plain(r)].filter(Boolean).join('\n\n'))))), whole(r));
        }
        const local = t => { const x = new Date(t); return new Date(x - x.getTimezoneOffset() * 6e4).toISOString().slice(0, 16); };
        const fill = () => { from.value = local(data?.from ?? Date.now() - 864e5); to.value = local(data?.to ?? Date.now()); };

        function numbers() {
            const all = data.rows, stat = key => {
                if (data.stats) return data.stats[key] || {};
                const v = all.map(m => m.values[key]).filter(x => x != null);
                return v.length ? { last: v[0], avg: v.reduce((a, b) => a + b, 0) / v.length, min: v.reduce((a, b) => Math.min(a, b)), max: v.reduce((a, b) => Math.max(a, b)) } : {};
            };
            tiles.replaceChildren(...view.tiles.map(t => {
                const def = s.values.find(v => v.key === t.value) || { unit: '', decimals: 0 }, n = t.of === 'last' ? all[0]?.values[t.value] : stat(t.value)[t.of];
                return el('div', 'card', el('small', null, t.label), el('b', null, n == null ? '–' : `${number(n, Math.abs(n) >= 100 ? 0 : def.unit === '%' && n % 1 ? 1 : def.decimals)}\u00a0${def.unit || ''}`));
            }));
        }
        function seriesOf(points) {
            const known = (data.series ?? []).filter(x => points.some(p => p.values[x.key] != null)), key = JSON.stringify(known);
            if (key === drawnFor) return drawn;
            drawnFor = key; drawn = [];
            for (const unit of new Set(known.map(x => x.unit))) {
                const lines = known.filter(x => x.unit === unit).map(x => ({ value: x.key, label: x.label }));
                for (let i = 0; i < lines.length; i += Colors.length) { const some = lines.slice(i, i + Colors.length); drawn.push({ unit, lines: some, title: some.length === 1 ? some[0].label : unit ? `${bastionSay('Werte in')} ${unit}` : bastionSay('Werte'), plot: el('div', 'cd-plot') }); }
            }
            seriesBox.hidden = !drawn.length; mainBox.hidden = drawn.length > 0;
            seriesBox.replaceChildren(...drawn.map(c => { const h = el('h3', null, c.title), l = legendOf(c.lines); h.translate = l.translate = false; return el('section', 'card cd-box', el('div', 'cd-box-head', h, l), c.plot); }));
            return drawn;
        }
        function plots() {
            if (!data || !d.open) return;
            const points = data.points || [...data.rows].reverse();
            const limitsOf = (lines, unit) => s.limits.filter(l => lines.some(x => x.value === l.value) && row.edit.limits[l.key] != null).map(l => ({ at: row.edit.limits[l.key], level: l.level, label: `${bastionSay(l.level === 'error' ? 'Kritisch ab' : 'Warnung ab')} ${number(row.edit.limits[l.key])} ${unit}` }));
            chart(plot, { points, from: data.from, to: data.to, lines: view.lines, limits: limitsOf(view.lines, unit), unit, digits: main.decimals, interval: range < 0 ? s.live : row.interval, title: view.title });
            for (const c of others) chart(c.plot, { points, from: data.from, to: data.to, lines: c.lines, limits: limitsOf(c.lines, c.def.unit || ''), unit: c.def.unit || '', digits: c.def.decimals, interval: range < 0 ? s.live : row.interval, title: c.title });
            for (const c of seriesOf(points)) chart(c.plot, { points, from: data.from, to: data.to, lines: c.lines, limits: [], unit: c.unit, digits: 1, interval: range < 0 ? s.live : row.interval, title: c.title });
            strip(bars, points, m => message(m, details));
            counted.textContent = data.total === 1 ? '1 Messung' : `${number(data.total)} Messungen`;
        }
        async function load() {
            const mine = ++shown, r = await C.get(o.url(picked?.[0], picked?.[1], range));
            if (mine !== shown || !d.open) return;
            if (!r.ok) { window.bastionToast(r.message, 'error'); return; }
            data = r; if (script) scripted(); filter.refresh();
            numbers(); plots(); rows();
            more.textContent = data.total > data.rows.length ? `Die Tabelle zeigt die neuesten ${number(data.rows.length)} Messungen, Diagramm und Kennzahlen alle.` : '';
            more.hidden = !more.textContent;
        }
        /** Bei Skripten: welcher Messung eine Selbstheilung folgte, welche danach wieder gut war, und die Vermerke zum Alarm. */
        function scripted() {
            const all = [...data.rows].reverse(), x = data.script ?? { codes: {}, heals: [], alarms: [] };
            for (const m of all) m.more = true;
            for (const h of x.heals) {
                const before = all.findLast(m => m.at <= h.started + 5000), after = all.find(m => m.at > (h.finished ?? h.started));
                if (before && before.status !== 'ok') before.heal = true;
                if (after?.status === 'ok') after.healed = true;
            }
            const lines = [
                ...x.alarms.flatMap(a => [{ at: a.from, badge: C.badge(a.status), text: 'Alarm ausgelöst' }, a.handled && { at: a.handled, badge: el('span', 'badge info', a.snooze ? 'Zurückgestellt' : 'Bestätigt'), text: a.by ? `von ${a.by}` : '', note: a.note }, a.to && { at: a.to, badge: C.badge('ok'), text: 'Alarm vorbei' }]),
                ...x.heals.map(h => ({ at: h.started, badge: el('span', 'badge ' + (h.state === 'ok' ? 'info' : h.state === 'running' ? 'outline' : 'warn'), 'Selbstheilung'), run: h })),
            ].filter(Boolean).sort((a, b) => b.at - a.at).slice(0, 30);
            notices.hidden = !lines.length;
            notices.replaceChildren(el('div', 'cd-box-head', el('h3', null, 'Vermerke')), el('div', 'cd-notices', ...lines.flatMap(l => {
                const open = l.run && button(l.run.name, 'link-button', () => window.bastionScripts.show(l.run.id, l.run.name)); if (open) { open.className = 'link-button'; open.translate = false; }
                const mine = l.note && el('span', 'muted', `„${l.note}“`), said = l.run && (l.run.message || l.run.summary); if (mine) mine.translate = false;
                return [el('span', 'muted nowrap', when(l.at)), l.badge, el('div', null, l.text, open, mine && ' ', mine, said && el('small', 'muted', ` ${said}`))];
            })));
        }
        let width = 0, wait = 0;
        const watch = new ResizeObserver(() => { const now = table.clientWidth; if (Math.abs(now - width) < 2) return; width = now; clearTimeout(wait); wait = setTimeout(plots, 60); });
        watch.observe(plot); watch.observe(table);
        d.addEventListener('close', () => { watch.disconnect(); o.closed(); });
        if (row.live) range = -1; else if (range < 0) range = 24;
        draw(); rows(); load(); look(); past.load();
        return { id: row.id, close: () => d.close(), update(next) { const fresh = next.at !== row.at; row = next; draw(); if (fresh) { look(); past.load(); } if (fresh || JSON.stringify(next.edit.limits) !== JSON.stringify(o.row.edit.limits)) { o.row = next; if (range) load(); } } };
    }

    // ---------- Zeile einer Alarmliste (ab 0.76.1): Seite „Alarme“ und Karte im Cockpit ----------
    const Contact = '00000000-0000-0000-0000-0000000c0de0';
    /** Seite des Geräts, dort liegen auch die Handler für seine Checks. */
    const pageOf = r => (r.cloud ? '/m365/' : r.net ? '/network-devices/' : '/devices/') + r.agent, tabOf = r => pageOf(r) + (r.net ? '' : '?tab=checks');
    const say = r => { if (r.message) window.bastionToast(r.message, r.ok ? { bad: 'error', warn: 'warn', unknown: 'warn' }[r.extra?.status] || 'ok' : 'error'); return r.ok; };
    /** Öffnet den Verlauf. „Letzter Kontakt“ hat keinen, dafür kommt das Gerät. reload() läuft, sobald sich etwas geändert hat. */
    async function show(r, sensor, reload) {
        if (r.contact || r.id === Contact) { location.href = pageOf(r); return; }
        const base = pageOf(r), at = (handler, more) => `${base}?${new URLSearchParams({ handler, ...more })}`;
        if (!sensor) { window.bastionToast('Der Sensor dieses Checks fehlt.', 'error'); return; }
        let zone, current;
        const row = async () => { const answer = await C.get(at('Checks')); zone = answer.zone; return current = answer.checks?.find(x => x.id === r.id); };
        const now = await row();
        if (!now) { window.bastionToast('Diesen Check gibt es am Gerät nicht mehr.', 'error'); reload(); return; }
        let detail = null;
        const change = async (handler, args) => { const answer = await C.post(at(handler), args); if (handler === 'CheckRun') C.ran(answer); else say(answer); reload(); const next = await row(); if (next) detail?.update(next); else detail?.close(); };
        detail = open({
            row: now, sensor, agent: r.agent, device: { name: r.device, customer: r.customer }, href: tabOf(r), ask: /^\/devices\//.test(base) ? `${base.split('/')[2]}.${r.id}` : null, canEdit: r.edit, closed: () => { detail = null; },
            url: (from, to, hours) => at('CheckResults', { check: r.id, hours, ...(hours ? {} : { from: from.toISOString(), to: to.toISOString() }) }),
            run: () => change('CheckRun', { ids: r.id }), toggle: on => change('CheckToggle', { ids: r.id, on }), certify: certificate => change('CheckCertificate', { check: r.id, certificate }), edit: () => C.edit(current ?? now, sensor, {
                zone, url: at, done: async answer => {
                    reload();
                    // Beim Abkoppeln entsteht ein eigener Check am Gerät, die Ansicht wechselt zu ihm.
                    if (answer.extra.id !== r.id) { detail?.close(); show({ ...r, id: answer.extra.id }, sensor, reload); return; }
                    const next = await row(); if (next) detail?.update(next);
                },
            }),
            remove: async () => { if (await window.bastionConfirm([now.package && 'Checks aus einem Paket fallen nur an diesem Gerät weg.', C.Trashed].filter(Boolean).join('\n\n'), { title: `„${r.name}“ löschen?`, ok: 'Löschen', danger: true })) change('CheckDelete', { ids: r.id }); },
        });
    }

    /** Einzelheiten zu einer Zeile aus einer Alarmliste, für message(). */
    const detailsOf = r => at => C.get(`${pageOf(r)}?${new URLSearchParams({ handler: 'CheckResults', check: r.id, hours: 24, at: +new Date(at) })}`);
    /** Adresse, unter der sich der Check mit offener Einzelansicht zeigt. */
    const linkOf = r => r.contact || r.id === Contact ? pageOf(r) : `${tabOf(r)}${r.net ? '?' : '&'}check=${r.id}`;

    Object.assign(window.bastionChecks, { open, detailsOf, linkOf, message, show, pageOf, tabOf, say });
})();
