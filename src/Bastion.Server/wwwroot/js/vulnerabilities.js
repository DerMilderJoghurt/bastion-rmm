// Schwachstellen (ab 0.69.0): „Sicherheit“, Reiter am Kunden und Reiter am Gerät.
(() => {
    'use strict';
    const root = document.querySelector('[data-vuln]');
    if (!root) return;
    const $ = name => root.querySelector(`[data-v-${name}]`);
    const { device, customer } = root.dataset, manage = !!root.dataset.manage;
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const icon = d => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), p = document.createElementNS('http://www.w3.org/2000/svg', 'path'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('aria-hidden', 'true'); p.setAttribute('d', d); s.append(p); return s; };
    const I = {
        flame: 'M12 3c1 4 5 5 5 10a5 5 0 0 1-10 0c0-2 1-3 2-4 0 2 1 3 2 3 1-3-1-5 1-9z', down: 'M6 9l6 6 6-6', up: 'M6 15l6-6 6 6', ext: 'M14 4h6v6M20 4l-9 9M18 14v5H5V6h5', x: 'M6 6l12 12M18 6L6 18',
        update: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', shield: 'M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7z', eye: 'M3 3l18 18M10 6a9 9 0 0 1 11 6 12 12 0 0 1-2 3M6 7a12 12 0 0 0-3 5 9 9 0 0 0 12 6',
    };
    const N = n => Number(n || 0).toLocaleString('de-DE'), many = (n, one, more) => `${N(n)} ${n === 1 ? one : more}`;
    const date = d => d ? new Date(d).toLocaleDateString('de-DE', { day: '2-digit', month: '2-digit', year: 'numeric' }) : '–';
    const stamp = d => d ? new Date(d).toLocaleString('de-DE', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : '–';
    const score = s => s == null ? '–' : s.toLocaleString('de-DE', { minimumFractionDigits: 1, maximumFractionDigits: 1 });
    const Levels = [[4, 'critical', 'Kritisch', 'k'], [3, 'high', 'Hoch', 'h'], [2, 'medium', 'Mittel', 'm'], [1, 'low', 'Niedrig', 'n'], [0, 'none', 'Ohne Bewertung', 'o']];
    const level = s => Levels.find(l => l[0] === s) || Levels[4];
    const Kinds = { installed: 'Installiert', portable: 'Ohne Installation', setup: 'Setup-Datei' };
    const badge = (s, n) => el('span', 'badge sv ' + level(s)[3], (n ? N(n) + ' ' : '') + level(s)[2]);
    const flame = n => el('span', 'badge sv x', icon(I.flame), (n ? N(n) + ' ' : '') + 'Ausgenutzt');
    const badges = c => [c.exploited > 0 && flame(c.exploited), ...Levels.filter(l => c[l[1]] > 0).map(l => badge(l[0], c[l[1]]))].filter(Boolean);
    /** Zahl zum Sortieren: ausgenutzt vor kritisch vor hoch. */
    const weight = c => [c.exploited, c.critical, c.high, c.medium, c.low, c.none];
    const heavier = (a, b) => { const x = weight(a), y = weight(b); for (let i = 0; i < x.length; i++) if (x[i] !== y[i]) return y[i] - x[i]; return 0; };
    const button = (text, cls, i, click) => { const b = el('button', 'button small ' + cls, i ? icon(i) : null, text); b.type = 'button'; b.addEventListener('click', e => { e.stopPropagation(); click(b); }); return b; };
    const nvd = id => { const a = el('a', 'vuln-cve', id, icon(I.ext)); a.href = 'https://nvd.nist.gov/vuln/detail/' + encodeURIComponent(id); a.target = '_blank'; a.rel = 'noopener noreferrer'; a.addEventListener('click', e => e.stopPropagation()); return a; };
    const link = (href, text) => { const a = el('a', null, text); a.href = href; return a; };

    async function get(handler, args = {}) {
        const q = new URLSearchParams({ handler });
        for (const [k, v] of Object.entries(args)) for (const x of Array.isArray(v) ? v : [v]) if (x !== '' && x != null && x !== false) q.append(k, x);
        const r = await fetch('/security?' + q, { cache: 'no-store', headers: { Accept: 'application/json' } });
        if (!r.ok) throw new Error(r.status === 403 ? 'Keine Berechtigung.' : `Fehler ${r.status}`);
        return r.json();
    }
    async function post(handler, args) {
        const body = new URLSearchParams();
        for (const [k, v] of Object.entries(args)) for (const x of Array.isArray(v) ? v : [v]) if (x != null) body.append(k, x);
        const r = await fetch('/security?handler=' + handler, { method: 'POST', headers: { RequestVerificationToken: token() }, body });
        if (!r.ok) throw new Error(r.status === 403 ? 'Keine Berechtigung.' : `Fehler ${r.status}`);
        return r.json();
    }
    const failed = e => window.bastionToast(e.message || 'Das hat nicht geklappt.', 'error');

    // ---- Tabelle mit Filter im Spaltenkopf und Blättern ----
    function table(key, heads, items, row, empty) {
        const t = el('table', 'devices live-table'), body = el('tbody'), wrap = el('div', 'table-scroll', t);
        t.append(el('thead', null, el('tr', null, ...heads.map(h => { const th = el('th', null, h); if (!h) th.dataset.filter = 'off'; return th; }))), body);
        const box = el('div', null, wrap);
        const foot = window.bastionPaging.footerAfter(wrap, key, () => render());
        let list = items;
        const cf = window.bastionFilter.attach(t, { items: () => list, row, change: () => { foot.reset(); render(); } });
        function render() {
            const rows = foot.slice(cf.apply(list)).map(row);
            if (!rows.length) { const td = el('td', 'muted', list.length ? 'Nichts passt zum Filter.' : empty); td.colSpan = heads.length; rows.push(el('tr', null, td)); }
            body.replaceChildren(...rows);
        }
        render();
        return { box, set(next) { list = next; render(); } };
    }

    // ---- Tabelle der Lücken ----
    function cves(list, context) {
        const picked = new Set();
        const bar = el('div', 'vuln-pick'); bar.hidden = true;
        const sync = () => {
            bar.hidden = !picked.size;
            bar.replaceChildren(el('span', null, many(picked.size, 'Lücke gewählt', 'Lücken gewählt')), button('Ignorieren oder Fehlalarm …', 'secondary', I.eye, () => hideDialog([...picked], context)), button('Auswahl aufheben', 'ghost', null, () => { picked.clear(); view.set(list); sync(); }));
        };
        const view = table('vuln-cves', [...(manage ? [''] : []), 'Schweregrad', 'Score', 'CVE', 'Ausgenutzt', ...(context.program ? [] : ['Geräte']), 'Behoben ab', 'Veröffentlicht', 'Beschreibung'], list, c => {
            const tr = el('tr', 'vuln-row');
            if (manage) {
                const box = el('input'); box.type = 'checkbox'; box.checked = picked.has(c.id); box.setAttribute('aria-label', c.id + ' auswählen');
                box.addEventListener('change', () => { box.checked ? picked.add(c.id) : picked.delete(c.id); sync(); });
                const td = el('td', 'sel', box); td.addEventListener('click', e => e.stopPropagation()); tr.append(td);
            }
            tr.append(el('td', null, badge(c.severity)), el('td', 'num', score(c.score)), el('td', null, nvd(c.id)), el('td', null, c.exploited ? flame() : null), ...(context.program ? [] : [el('td', 'num', N(c.devices))]),
                el('td', 'mono fine', c.fixed || (c.last ? 'nach ' + c.last : 'noch offen')), el('td', 'nowrap', date(c.published)), el('td', 'vuln-text', c.text || '–'));
            tr.addEventListener('click', () => drawer(c, context));
            return tr;
        }, 'Keine Lücken.');
        const all = manage && list.length > 1 ? button('Alle auswählen', 'ghost', null, () => { list.forEach(c => picked.add(c.id)); view.set(list); sync(); }) : null;
        return el('div', null, all && el('div', 'vuln-all', all), bar, view.box);
    }

    /** Ergebnis der zweiten Prüfung, die der Agent am Gerät macht. */
    const checkOf = p => ({
        confirmed: ['Am Gerät bestätigt', 'ok', 'Das Programm ist da, die Version stimmt.'],
        differs: ['Andere Version', 'warn', 'Am Gerät liegt inzwischen eine andere Version. „Jetzt scannen“ vergleicht neu.'],
        missing: ['Nicht am Gerät gefunden', 'warn', 'Vermutlich nur ein alter Eintrag. Wenn das Programm weg ist, kannst du die Lücke als Fehlalarm setzen.'],
        unknown: ['Nur Version', 'outline', 'Am Gerät ließ sich nichts Eindeutiges feststellen.'],
    })[p.check] || ['Nur Version', 'outline', 'Bisher nur über die Version erkannt.'];

    // ---- Leiste rechts mit den Einzelheiten ----
    function side(title, ...marks) {
        const d = el('dialog', 'vuln-drawer'), close = el('button', 'icon-button', icon(I.x)), body = el('div', 'vuln-drawer-body'), foot = el('footer');
        close.type = 'button'; close.setAttribute('aria-label', 'Schließen'); close.addEventListener('click', () => d.close());
        d.append(el('header', null, el('strong', null, title), ...marks, close), body, foot);
        d.addEventListener('click', e => { if (e.target === d) d.close(); });
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal(); close.blur();
        return { d, body, foot };
    }
    function drawer(c, context) {
        const { body, foot, d } = side(c.id, badge(c.severity), c.score != null && el('span', 'badge', score(c.score)), c.exploited && flame());
        const part = (title, ...kids) => body.append(el('h3', null, title), ...kids);
        const p = context.program;
        part('Beschreibung', el('div', 'vuln-box', c.text || 'Die Quelle nennt keine Beschreibung.'));
        if (c.exploited) part('Wird bereits ausgenutzt', el('div', 'vuln-box bad', `Seit ${date(c.exploited.added)} auf der Liste der US-Behörde CISA.` + (c.exploited.due ? ` Deren Frist zum Schließen: ${date(c.exploited.due)}${c.exploited.overdue ? ', überfällig' : ''}.` : '') + (c.exploited.ransomware ? ' Wird auch für Erpressungssoftware benutzt.' : '')));
        if (p) {
            const why = el('div', 'vuln-box mono'), line = (text, ...sub) => why.append(el('div', null, text), ...sub.filter(Boolean).map(s => el('div', 'muted', '│ ' + s)));
            line(p.kind === 'os' ? 'System des Geräts' : p.kind === 'package' ? 'Paket ist installiert' : p.kind === 'portable' ? 'Programm ohne Installation gefunden' : p.kind === 'setup' ? 'Setup-Datei gefunden' : 'Programm ist installiert',
                p.place, `Name: „${p.name}“`, `Version: ${p.version}`, p.path && `Pfad: ${p.path}`, p.packages && p.packages !== p.name && 'Installiert daraus: ' + p.packages, p.copies && `Noch ${p.copies} weitere Kopien`);
            line('Version liegt im betroffenen Bereich', `Verglichen mit: ${c.source}`, c.fixed ? `${p.version} ist kleiner als ${c.fixed}` : c.last ? `Betroffen bis einschließlich ${c.last}` : 'Die Distribution hat noch keine Korrektur');
            line('Zuordnung', p.match + (p.certain ? ' (fest hinterlegt)' : ' (nur am Namen erkannt, bitte prüfen)'));
            part('Nachweis 1: Versionsvergleich', why);
            const check = checkOf(p), box = el('div', 'vuln-box mono', ...(p.steps ? p.steps.split('\n').map(s => el('div', null, s)) : [el('div', 'muted', p.check ? 'Keine Einzelheiten.' : 'Noch nicht geprüft. Der Agent prüft beim nächsten Scan nach, sobald das Gerät online ist.')]));
            if (p.checkedUtc) box.append(el('div', 'muted', '│ geprüft am ' + stamp(p.checkedUtc)));
            part('Nachweis 2: Prüfung am Gerät', el('p', 'vuln-check', el('span', 'badge ' + check[1], check[0]), ' ', el('span', 'muted fine', check[2])), box);
        }
        part('Behebung', el('div', 'vuln-box', c.fixed ? `Behoben ab ${c.fixed}${/^KB/.test(c.note || '') ? ` (${c.note})` : ''}.` + (c.note === 'esm' ? ' Diese Korrektur gibt es nur mit Ubuntu Pro.' : '') + (p?.fix ? ` ${p.fix.source} bietet ${p.fix.version} an.` : '') : c.last ? `Eine neuere Version als ${c.last} installieren.` : 'Es gibt noch keine Korrektur.'));
        if (c.vector) part('Bewertung (CVSS-Vektor)', el('div', 'vuln-box mono fine', c.vector));
        const more = el('div', 'vuln-box vuln-links');
        for (const [text, href] of [['NVD', 'https://nvd.nist.gov/vuln/detail/'], ['CVE.org', 'https://www.cve.org/CVERecord?id='], ...(c.exploited ? [['CISA', 'https://www.cisa.gov/known-exploited-vulnerabilities-catalog?search_api_fulltext=']] : [])]) {
            const a = el('a', null, text, icon(I.ext)); a.href = href + encodeURIComponent(c.id); a.target = '_blank'; a.rel = 'noopener noreferrer'; more.append(a);
        }
        part('Mehr dazu', more);
        part('Veröffentlichung', el('div', 'vuln-box', `Veröffentlicht am ${date(c.published)}` + (c.modified ? ` · zuletzt geändert am ${date(c.modified)}` : '') + ` · Version laut ${c.source}` + (p ? ` · auf dem Gerät gefunden am ${date(c.since)}` : '')));
        if (p?.fix?.can) foot.append(button(`Auf ${p.fix.version} aktualisieren`, '', I.update, () => { d.close(); fixDialog(p.group, p.name); }));
        if (manage) foot.append(button('Ignorieren oder Fehlalarm …', 'secondary', I.eye, () => { d.close(); hideDialog([c.id], context); }));
        foot.hidden = !foot.childElementCount;
    }

    // ---- Dialoge ----
    function dialog(title, cls = '') {
        const d = el('dialog', 'modal ' + cls), form = el('form', 'modal-body'), actions = el('div', 'modal-actions'), content = el('div', 'vuln-form');
        form.append(el('div', 'modal-head', el('h2', null, title)), content, actions);
        form.addEventListener('submit', e => e.preventDefault());
        const cancel = el('button', 'button secondary', 'Abbrechen'); cancel.type = 'button'; cancel.addEventListener('click', () => d.close());
        const ok = el('button', 'button'); ok.type = 'button';
        actions.append(cancel, ok); d.append(form);
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal();
        return { d, content, actions, cancel, ok };
    }
    const option = (value, text) => new Option(text, value);
    let targets = null;
    const loadTargets = async () => targets ??= await get('Targets', { customer });
    function targetSelect(data, all) {
        const s = el('select', 'select');
        if (all) s.append(option(all[0], all[1]));
        for (const c of data.customers) {
            const g = el('optgroup'); g.label = c.name;
            g.append(option('customer:' + c.id, `${c.name}, alle Standorte (${many(c.devices, 'Gerät', 'Geräte')})`), ...c.sites.map(x => option('site:' + x.id, `${x.name} (${many(x.devices, 'Gerät', 'Geräte')})`)));
            s.append(g);
        }
        return s;
    }
    const field = (label, control) => el('label', 'field', el('span', null, label), control);

    async function hideDialog(ids, context) {
        const { d, content, ok } = dialog(ids.length === 1 ? ids[0] + ' ausblenden' : `${N(ids.length)} Schwachstellen ausblenden`);
        content.append(el('p', null, `Gilt für ${context.label}. Ausgeblendetes zählt nirgends mehr mit und lässt sich jederzeit zurückholen.`));
        const kinds = el('div', 'vuln-choice');
        for (const [value, title, text] of [['false', 'Ignorieren', 'Die Lücke ist da, wird aber bewusst hingenommen.'], ['true', 'Fehlalarm', 'Das Programm ist gar nicht betroffen.']]) {
            const r = el('input'); r.type = 'radio'; r.name = 'vuln-kind'; r.value = value; r.checked = value === 'false';
            kinds.append(el('label', null, r, el('span', null, el('strong', null, title), el('span', 'muted fine', text))));
        }
        let scope;
        if (device) {
            const x = root.dataset;
            scope = el('select', 'select');
            scope.append(option('device:' + device, `Nur dieses Gerät (${x.name})`));
            if (x.site) scope.append(option('site:' + x.site, `Ganzer Standort ${x.siteName}`), option('customer:' + x.of, `Ganzer Kunde ${x.ofName}`));
            if (x.global) scope.append(option('all:', 'Alle Kunden'));
        } else {
            try { const t = await loadTargets(); scope = targetSelect(t, !customer && t.all ? ['all:', 'Alle Kunden'] : null); if (customer) scope.value = 'customer:' + customer; }
            catch (e) { d.close(); failed(e); return; }
        }
        const reason = el('textarea'); reason.rows = 3; reason.maxLength = 500; reason.placeholder = 'Zum Beispiel: Programm hat keinen Zugang zum Netz';
        content.append(kinds, field('Gilt für', scope), field('Begründung', reason));
        ok.textContent = 'Ausblenden';
        ok.addEventListener('click', async () => {
            if (!reason.value.trim()) { reason.focus(); window.bastionToast('Bitte eine Begründung angeben.', 'warn'); return; }
            const [lv, target] = scope.value.split(':');
            ok.disabled = true;
            try {
                const r = await post('Hide', { group: context.group, cves: ids.join(','), level: lv, target: target || null, falsePositive: d.querySelector('[name="vuln-kind"]:checked').value, reason: reason.value.trim() });
                window.bastionToast(r.message, r.ok ? 'ok' : 'warn');
                if (r.ok) { d.close(); load(); }
            } catch (e) { failed(e); }
            ok.disabled = false;
        });
        reason.focus();
    }

    async function scanDialog() {
        let data;
        try { targets = null; data = await loadTargets(); } catch (e) { failed(e); return; }
        const { d, content, ok } = dialog('Nach Schwachstellen scannen');
        content.append(el('p', null, 'Jedes Gerät listet seine Programme neu auf und sucht nach Programmen ohne Installation und Setup-Dateien. Offline-Geräte kommen dran, sobald sie sich melden.'));
        const s = targetSelect(data, customer ? null : ['all:', `Alle Geräte (${N(data.devices)})`]);
        if (customer) s.value = 'customer:' + customer;
        if (data.rules.length) { const g = el('optgroup'); g.label = 'Zuweisungen'; g.append(...data.rules.map(r => option('rule:' + r.id, r.name))); s.append(g); }
        content.append(field('Welche Geräte?', s));
        ok.textContent = 'Scan starten';
        ok.addEventListener('click', async () => {
            const [lv, target] = s.value.split(':');
            ok.disabled = true;
            if (await window.bastionVulnScan(lv, target, customer)) { d.close(); load(); }
            ok.disabled = false;
        });
    }

    async function fixDialog(group, name) {
        let plan;
        try { plan = await get('Fix', { group, customer: customer || state.customer, tags: device ? [] : state.tags, device }); } catch (e) { failed(e); return; }
        if (!plan.length) { window.bastionToast('Dafür gibt es gerade kein passendes Update über Bastion.', 'warn'); return; }
        const versions = [...new Set(plan.map(p => p.to))], sources = [...new Set(plan.map(p => p.source))];
        const { d, content, actions, cancel, ok } = dialog(device ? `${name} aktualisieren?` : `${name} überall beheben?`, 'wide vuln-fix');
        content.append(el('p', null, `Installiert ${versions.length === 1 ? versions[0] : 'das passende Update'} über ${sources.join(', ')} auf den gewählten Geräten. Danach prüft Bastion neu.`));
        const picked = new Set(plan.filter(p => p.can && !p.waiting).map(p => p.id));
        const sync = () => { const n = picked.size; ok.disabled = !n; ok.replaceChildren(icon(I.shield), n ? `Auf ${many(n, 'Gerät', 'Geräten')} installieren` : 'Geräte auswählen'); };
        const view = table('vuln-fix', ['', 'Gerät', ...(customer || device ? [] : ['Kunde']), 'Version', 'Schließt', 'Ablauf'], plan, p => {
            const box = el('input'); box.type = 'checkbox'; box.checked = picked.has(p.id); box.disabled = !p.can; box.setAttribute('aria-label', p.name + ' auswählen');
            box.addEventListener('change', () => { box.checked ? picked.add(p.id) : picked.delete(p.id); sync(); });
            return el('tr', null, el('td', 'sel', box), el('td', null, el('strong', null, p.name)), ...(customer || device ? [] : [el('td', null, p.customer || 'Nicht zugeordnet')]), el('td', 'mono fine', `${p.version} → ${p.to}`), el('td', null, many(p.closes, 'Lücke', 'Lücken')),
                el('td', 'muted', !p.can ? 'Dir fehlt das Recht dazu' : p.waiting ? 'Schon vorgemerkt' : p.online ? 'Sofort' : 'Offline, startet beim nächsten Verbinden'));
        }, 'Keine Geräte.');
        content.append(view.box);
        ok.addEventListener('click', async () => {
            ok.disabled = true;
            try {
                const r = await post('Fix', { group, ids: [...picked] });
                if (!r.ok) { window.bastionToast(r.message, 'warn'); d.close(); return; }
                const Text = { started: ['Gestartet', 'ok'], waiting: ['Vorgemerkt', 'info'], failed: ['Nicht gestartet', 'bad'] };
                view.box.replaceWith(table('vuln-fix', ['Gerät', 'Ergebnis', 'Meldung'], r.results, x => el('tr', null, el('td', null, link('/devices/' + x.id + '?tab=updates', x.name)), el('td', null, el('span', 'badge ' + Text[x.state][1], Text[x.state][0])), el('td', 'muted', x.state === 'waiting' ? 'Startet beim nächsten Verbinden.' : x.message || '')), '').box);
                ok.remove(); cancel.textContent = 'Schließen'; actions.append(cancel);
                load();
            } catch (e) { failed(e); sync(); }
        });
        sync();
    }

    function hiddenTable(rows, after) {
        return table('vuln-hidden', ['CVE', 'Programm', 'Art', 'Gilt für', 'Begründung', 'Von', 'Am', ''], rows, h => {
            const back = h.can && button('Wieder mitzählen', 'ghost', null, async b => { b.disabled = true; try { window.bastionToast((await post('Show', { ids: [h.id] })).message, 'ok'); after(); } catch (e) { failed(e); b.disabled = false; } });
            return el('tr', null, el('td', null, nvd(h.cve)), el('td', null, h.group), el('td', null, el('span', 'badge ' + (h.falsePositive ? 'info' : 'warn'), h.falsePositive ? 'Fehlalarm' : 'Ignoriert')), el('td', null, h.scope), el('td', 'vuln-reason', h.reason), el('td', null, h.by), el('td', 'nowrap', date(h.at)), el('td', 'right', back));
        }, 'Nichts ausgeblendet.').box;
    }
    async function hiddenDialog() {
        const { d, content, cancel, ok } = dialog('Ignoriert und Fehlalarme', 'wide vuln-wide');
        ok.remove(); cancel.textContent = 'Schließen';
        const show = async () => { try { content.replaceChildren(hiddenTable(await get('Hidden', { customer }), () => { show(); load(); })); } catch (e) { d.close(); failed(e); } };
        show();
    }

    // ---- Gemeinsame Hinweise ----
    function notice(feeds, extra = []) {
        const texts = [...extra];
        if (!feeds.enabled) texts.push('Die Schwachstellen-Daten werden nicht mehr aktualisiert, das ist in den Einstellungen unter „Daten & Aufbewahrung“ ausgeschaltet.');
        else if (!feeds.complete) texts.push(`Bastion lädt gerade zum ersten Mal die Liste der Schwachstellen${feeds.running ? ` (${feeds.running})` : ''}. Die Ergebnisse füllen sich nach und nach.`);
        else if (feeds.waiting > 0) texts.push(`${many(feeds.waiting, 'Gerät wird', 'Geräte werden')} gerade mit den neuen Daten verglichen.`);
        $('notice').hidden = !texts.length;
        $('notice').textContent = texts.join(' ');
        return !feeds.complete && feeds.enabled || feeds.waiting > 0;
    }
    let timer = 0;
    const again = (ms) => { clearTimeout(timer); timer = setTimeout(() => document.hidden || document.querySelector('dialog[open]') ? again(ms) : load(true), ms); };

    const Key = 'bastion.vuln.' + (device ? 'device' : customer ? 'customer' : 'all');
    const state = { view: '', q: '', customer: '', tags: [], severity: '', kind: '', unfixed: false, sort: 'severity' };
    try { Object.assign(state, JSON.parse(sessionStorage.getItem(Key) || '{}')); } catch { }
    const save = () => { try { sessionStorage.setItem(Key, JSON.stringify(state)); } catch { } };
    const views = [...root.querySelectorAll('[data-view]')];
    if (!views.some(v => v.dataset.view === state.view)) state.view = views[0].dataset.view;
    const Hash = Object.fromEntries(views.map(v => [v.getAttribute('href'), v.dataset.view]));
    if (Hash[location.hash]) state.view = Hash[location.hash];
    const mark = () => views.forEach(v => v.classList.toggle('active', v.dataset.view === state.view));
    views.forEach(v => v.addEventListener('click', e => { e.preventDefault(); state.view = v.dataset.view; history.replaceState(null, '', v.getAttribute('href')); save(); mark(); render(); }));
    mark();

    let data = null;
    const load = device ? loadDevice : loadAll;
    const render = device ? renderDevice : renderAll;

    // ---- Übersicht: „Sicherheit“ und Kunde ----
    let round = 0;
    async function loadAll(quiet) {
        const mine = ++round;
        try {
            const next = await get('Data', { customer: customer || state.customer, tags: state.tags, severity: state.severity, kind: state.kind, unfixed: state.unfixed, q: state.q.trim() });
            if (mine !== round) return;
            data = next;
            const busy = notice(data.feeds);
            $('summary').textContent = `${many(data.total.total, 'Treffer', 'Treffer')} · ${N(data.rows.length)} von ${many(data.devices, 'Gerät', 'Geräten')} betroffen` + (data.feeds.updated ? ` · Datenstand ${stamp(data.feeds.updated)}` : '')
                + (data.scanning ? ` · ${many(data.scanning, 'Scan läuft', 'Scans laufen')}` : '') + (data.pending ? ` · ${many(data.pending, 'Gerät wartet', 'Geräte warten')} auf Verbindung` : '');
            render();
            if (busy || data.scanning) again(8000); else clearTimeout(timer);
        } catch (e) { if (mine === round && !quiet) { $('summary').textContent = e.message; } }
    }
    function tiles() {
        const t = data.total;
        const tile = (mark, n, text, cls) => { const b = el('button', 'stat ' + (cls || ''), mark, el('div', 'stat-value', N(n)), el('small', cls === 'hot' && n ? 'bad' : '', text)); b.type = 'button'; return b; };
        const pick = (b, value) => { b.addEventListener('click', () => { state.severity = state.severity === value ? '' : value; $('severity').value = state.severity; $('severity').dispatchEvent(new Event('change', { bubbles: true })); }); b.setAttribute('aria-pressed', state.severity === value); return b; };
        $('tiles').replaceChildren(...Levels.slice(0, 4).map(l => pick(tile(badge(l[0]), t[l[1]], 'Treffer'), String(l[0]))), pick(tile(flame(), t.exploited, t.overdue ? `${N(t.overdue)} überfällig` : 'keine überfällig', 'hot'), '9'));
    }
    function renderAll() {
        if (!data) return;
        tiles();
        const body = $('body');
        if (state.view === 'devices') body.replaceChildren(devicesView());
        else if (state.view === 'software') body.replaceChildren(softwareView());
        else body.replaceChildren(statsView());
    }
    const card = (title, right, ...kids) => el('section', 'card', el('div', 'card-head', el('h2', null, title), right && el('span', 'muted fine', right)), ...kids);
    const worst = c => badge(Levels.find(l => c[l[1]] > 0)?.[0] ?? 0);
    const target = f => f.versions.length === 1 ? f.versions[0] : 'je nach Gerät';

    function statsView() {
        const t = data.total, used = Levels.filter(l => t[l[1]] > 0);
        const bar = el('div', 'sevbar', ...used.map(l => { const i = el('i', l[3]); i.style.flex = t[l[1]]; i.title = `${l[2]}: ${N(t[l[1]])}`; return i; }));
        const legend = el('div', 'vuln-legend', ...Levels.map(l => el('span', null, el('i', l[3]), l[2], el('b', null, N(t[l[1]])))));
        const item = (title, sub, ...right) => el('div', 'vuln-item', el('div', null, title, el('small', null, sub)), ...right);
        const none = text => el('p', 'empty flat', text);
        const devices = [...data.rows].sort((a, b) => heavier(a.counts, b.counts)).slice(0, 8);
        const programs = [...data.software].sort((a, b) => b.counts.total - a.counts.total).slice(0, 8);
        // Hebel: wie viel ein Update bringt, gewichtet nach Schweregrad und Zahl der Geräte.
        const force = s => (s.counts.exploited * 25 + s.counts.critical * 10 + s.counts.high * 4 + s.counts.medium) * s.devices;
        const levers = data.software.filter(s => s.kind === 'installed').sort((a, b) => !!b.fix - !!a.fix || force(b) - force(a)).slice(0, 10);
        return el('div', 'vuln-stats',
            el('div', null, card('Schweregrade', null, t.total ? bar : none('Keine Schwachstellen gefunden.'), legend),
                card('Top-Geräte nach CVEs', null, ...(devices.length ? devices.map(r => item(link(`/devices/${r.id}?tab=vulnerabilities`, r.name), [r.customer || 'Nicht zugeordnet', r.os].join(' · '), r.counts.exploited > 0 && flame(r.counts.exploited), el('span', 'num', N(r.counts.total)), worst(r.counts))) : [none('Kein Gerät betroffen.')]))),
            el('div', null, card('Größte Hebel', 'Ein Update, viele Lücken weniger', ...(levers.length ? levers.map(s => item(el('b', null, s.group), s.fix ? `→ ${target(s.fix)} · ${N(s.fix.devices)} von ${many(s.devices, 'Gerät', 'Geräten')} patchbar` : many(s.devices, 'Gerät', 'Geräte'), s.counts.exploited > 0 && flame(),
                el('span', 'badge sv ' + level(Levels.find(l => s.counts[l[1]] > 0)?.[0] ?? 0)[3], s.fix ? `Behebt bis zu ${N(s.fix.closes)}` : many(s.counts.total, 'Lücke', 'Lücken')),
                ...(s.fix ? [button('Patchen', 'ghost', null, () => softwareSide(s)), button('Überall beheben', '', I.shield, () => fixDialog(s.group, s.group))] : [el('span', 'muted fine', 'Kein Update über Bastion')]))) : [none('Nichts zu tun.')])),
                card('Top-Software nach CVEs', null, ...(programs.length ? programs.map(s => { const a = el('button', 'link-button', s.group); a.type = 'button'; a.addEventListener('click', () => softwareSide(s)); return item(a, many(s.devices, 'Gerät', 'Geräte') + (s.kind === 'installed' ? '' : ' · ' + Kinds[s.kind]), el('span', 'num', N(s.counts.total)), worst(s.counts)); }) : [none('Keine Software betroffen.')]))));
    }
    function sorter(options, apply) {
        const s = el('select', 'select'); s.append(...options.map(o => option(o[0], o[1]))); s.value = options.some(o => o[0] === state.sort) ? state.sort : options[0][0];
        s.addEventListener('change', () => { state.sort = s.value; save(); apply(); });
        return el('label', 'vuln-sort', 'Sortieren nach', s);
    }
    const Sorts = { severity: (a, b) => heavier(a.counts, b.counts), cves: (a, b) => b.counts.total - a.counts.total, devices: (a, b) => b.devices - a.devices || heavier(a.counts, b.counts), name: (a, b) => (a.name || a.group).localeCompare(b.name || b.group, 'de', { numeric: true }) };
    /** In Tabellen nur die Zahl in der Farbe des Schweregrads, sonst passt es nicht in die Zeile. */
    const small = (b, text, n) => { b.dataset.tip = text; b.setAttribute('aria-label', `${N(n)} ${text}`); return b; };
    const marks = c => { const td = el('td', 'vuln-badges', ...[c.exploited > 0 && small(el('span', 'badge sv x', icon(I.flame), N(c.exploited)), 'Ausgenutzt', c.exploited), ...Levels.filter(l => c[l[1]] > 0).map(l => small(el('span', 'badge sv ' + l[3], N(c[l[1]])), l[2], c[l[1]]))]); td.dataset.filter = [c.exploited > 0 && 'Ausgenutzt', ...Levels.filter(l => c[l[1]] > 0).map(l => l[2])].filter(Boolean).join('\n'); return td; };
    function devicesView() {
        const sorted = () => [...data.rows].sort(Sorts[state.sort] && state.sort !== 'devices' ? Sorts[state.sort] : Sorts.severity);
        const t = table('vuln-devices', ['Gerät', ...(customer ? [] : ['Kunde']), 'Standort', 'System', 'CVEs', 'Schweregrade', 'Letzter Scan', 'Status'], sorted(), r => {
            const tr = el('tr'); tr.dataset.href = `/devices/${r.id}?tab=vulnerabilities`;
            tr.append(el('td', 'host', link(tr.dataset.href, r.name)), ...(customer ? [] : [el('td', null, r.customer || 'Nicht zugeordnet')]), el('td', 'muted', r.site || '–'), el('td', null, r.os.replace(/^Microsoft /, '')), el('td', 'num', N(r.counts.total)), marks(r.counts),
                el('td', 'nowrap', r.scanned ? stamp(r.scanned) : '–'), el('td', null, el('span', 'status ' + (r.online ? 'online' : 'offline'), r.online ? 'Online' : 'Offline')));
            return tr;
        }, 'Kein Gerät mit Schwachstellen.');
        return el('section', 'card', el('div', 'card-head', el('h2', null, `Geräte (${N(data.rows.length)})`), sorter([['severity', 'Schweregrad'], ['cves', 'Anzahl CVEs'], ['name', 'Name']], () => t.set(sorted()))), t.box);
    }
    function softwareView() {
        const sorted = () => [...data.software].sort(Sorts[state.sort] || Sorts.severity);
        const t = table('vuln-software', ['Software', 'Versionen', 'Geräte', 'CVEs', 'Schweregrade', ''], sorted(), s => {
            const tr = el('tr', 'vuln-row', el('td', null, el('div', 'sw-name', s.group), el('div', 'muted fine', [s.publisher, s.kind !== 'installed' && Kinds[s.kind]].filter(Boolean).join(' · '))), el('td', 'mono fine vuln-versions', s.versions.slice(0, 3).join(', ') + (s.versions.length > 3 ? ' …' : '')), el('td', 'num', N(s.devices)), el('td', 'num', N(s.counts.total)), marks(s.counts),
                el('td', 'right', s.fix ? button('Beheben', '', I.shield, () => fixDialog(s.group, s.group)) : el('span', 'muted fine', s.kind === 'installed' ? 'Kein Update über Bastion' : '')));
            tr.addEventListener('click', () => softwareSide(s));
            return tr;
        }, 'Keine Software mit Schwachstellen.');
        return el('section', 'card', el('div', 'card-head', el('h2', null, `Software (${N(data.software.length)})`), sorter([['severity', 'Schweregrad'], ['devices', 'Anzahl Geräte'], ['cves', 'Anzahl CVEs'], ['name', 'Name']], () => t.set(sorted()))), t.box);
    }
    async function softwareSide(s) {
        const { d, body, foot } = side(s.group, ...badges(s.counts));
        d.classList.add('wide');
        body.append(el('p', 'muted', 'Lade …'));
        foot.hidden = !s.fix;
        if (s.fix) foot.append(button('Überall beheben', '', I.shield, () => { d.close(); fixDialog(s.group, s.group); }));
        try {
            const r = await get('Software', { group: s.group, kind: s.kind, customer: customer || state.customer, tags: state.tags, severity: state.severity, unfixed: state.unfixed });
            body.replaceChildren(el('h3', null, `Geräte (${N(r.devices.length)})`), table('vuln-side', ['Gerät', ...(customer ? [] : ['Kunde']), 'Version', 'CVEs', 'Schweregrade'], r.devices, x => {
                const name = el('td', 'host', link(`/devices/${x.id}?tab=vulnerabilities`, x.name)); if (x.path) name.append(el('div', 'muted fine vuln-path', x.path));
                return el('tr', null, name, ...(customer ? [] : [el('td', null, x.customer || 'Nicht zugeordnet')]), el('td', 'mono fine', x.version), el('td', 'num', N(x.counts.total)), marks(x.counts));
            }, 'Keine Geräte.').box, el('h3', null, `Lücken (${N(r.cves.length)})`), cves(r.cves, { group: s.group, label: s.group }));
        } catch (e) { body.replaceChildren(el('p', 'muted', e.message)); }
    }

    // ---- Gerät ----
    const open = new Set();
    async function loadDevice(quiet) {
        try {
            data = await get('Device', { id: device, unfixed: state.unfixed });
            const s = data.state, waiting = s?.requestedUtc;
            const busy = notice(data.feeds, [s?.unsupported, s?.error].filter(Boolean));
            $('state').textContent = data.running ? `Scan läuft … ${data.files ? N(data.files) + ' Dateien geprüft' : ''}` : waiting ? data.online ? 'Scan startet gleich …' : 'Scan vorgemerkt, startet beim nächsten Verbinden'
                : s?.scannedUtc ? `Letzter Scan: ${stamp(s.scannedUtc)}` : s?.checkedUtc ? `Verglichen: ${stamp(s.checkedUtc)}, noch kein Scan` : 'Noch nicht geprüft';
            const scan = $('scan'); if (scan) scan.disabled = !!waiting;
            views.find(v => v.dataset.view === 'history').textContent = `Verlauf (${N(data.history)})`;
            views.find(v => v.dataset.view === 'hidden').textContent = `Ausgeblendet (${N(data.hidden)})`;
            if (!quiet || state.view === 'now') render();
            if (waiting && data.online || busy) again(waiting ? 3000 : 8000); else clearTimeout(timer);
        } catch (e) { if (!quiet) $('state').textContent = e.message; }
    }
    async function renderDevice() {
        if (!data) return;
        const body = $('body');
        $('line').hidden = state.view !== 'now';
        if (state.view === 'hidden') { try { body.replaceChildren(el('section', 'card', hiddenTable(await get('Hidden', { agent: device }), () => load()))); } catch (e) { failed(e); } return; }
        if (state.view === 'history') { try { historyView(await get('History', { id: device })); } catch (e) { failed(e); } return; }
        const total = { critical: 0, high: 0, medium: 0, low: 0, none: 0, exploited: 0 };
        for (const p of data.programs) for (const k in total) total[k] += p.counts[k];
        const sum = data.programs.reduce((n, p) => n + p.counts.total, 0);
        const check = el('input'); check.type = 'checkbox'; check.checked = state.unfixed; check.addEventListener('change', () => { state.unfixed = check.checked; save(); load(); });
        const kind = el('select', 'select'); kind.append(option('', 'Alle Arten'), option('installed', 'Installiert'), option('portable', 'Ohne Installation'), option('setup', 'Setup-Datei')); kind.value = state.kind; kind.setAttribute('aria-label', 'Art');
        kind.addEventListener('change', () => { state.kind = kind.value; save(); render(); });
        $('line').replaceChildren(el('span', null, `${many(data.programs.length, 'Programm', 'Programme')} · ${many(sum, 'CVE', 'CVEs')}`), ...badges(total), el('span', 'remote-spacer'),
            data.open > 0 || state.unfixed ? el('label', 'check', check, state.unfixed ? 'Auch ohne Korrektur der Distribution' : `Auch ohne Korrektur der Distribution (${N(data.open)})`) : '', kind);
        const of = p => p.kind === 'portable' || p.kind === 'setup' ? p.kind : 'installed';
        const list = data.programs.filter(p => !state.kind || of(p) === state.kind);
        if (!list.length) { body.replaceChildren(el('section', 'card', el('p', 'empty flat', data.programs.length ? 'Nichts passt zum Filter.' : data.state?.checkedUtc ? 'Keine bekannten Schwachstellen gefunden.' : 'Noch keine Ergebnisse. Bastion vergleicht das Gerät, sobald seine Software-Liste und die Daten da sind.'))); return; }
        body.replaceChildren(...list.map(program));
    }
    function program(p) {
        const c = el('section', 'card vuln-card'), caret = el('span', 'vuln-caret', icon(I.down));
        const of = p.kind === 'os' ? 'Betriebssystem' : p.kind === 'package' ? 'Paket' : p.kind === 'portable' ? 'Ohne Installation' : p.kind === 'setup' ? 'Setup-Datei' : null;
        const sub = el('small', null, [p.kind === 'os' ? 'Version ' + p.version : p.version, p.publisher].filter(Boolean).join(' · '));
        if (p.path && (p.kind === 'portable' || p.kind === 'setup')) sub.append(el('span', 'vuln-path', p.path));
        const right = p.fix ? p.fix.can ? button(p.kind === 'os' ? 'Update installieren' : `Auf ${p.fix.version} aktualisieren`, '', I.update, () => fixDialog(p.group, p.name)) : el('span', 'muted fine', `${p.fix.version} verfügbar`)
            : el('span', 'muted fine', p.kind === 'setup' ? 'Alte Datei löschen, wenn sie niemand mehr braucht' : 'Kein Update über Bastion');
        const head = el('header', null, el('div', null, el('b', null, p.name), of && el('span', 'badge outline', of), ' ', (() => { const k = checkOf(p), b = el('span', 'badge ' + k[1], k[0]); b.dataset.tip = k[2]; return b; })(), sub), el('span', 'remote-spacer'), ...badges(p.counts), right, caret);
        head.tabIndex = 0; head.setAttribute('role', 'button');
        c.append(head);
        const id = p.kind + p.group + p.version + p.path;
        const toggle = async () => {
            if (c.classList.toggle('open')) {
                open.add(id); head.setAttribute('aria-expanded', 'true'); caret.replaceChildren(icon(I.up));
                const box = el('div', 'vuln-list', el('p', 'muted empty flat', 'Lade …')); c.append(box);
                try { box.replaceChildren(cves(await get('Program', { program: p.id, unfixed: state.unfixed }), { program: p, group: p.group, label: p.name })); } catch (e) { box.replaceChildren(el('p', 'muted empty flat', e.message)); }
            } else { open.delete(id); head.setAttribute('aria-expanded', 'false'); caret.replaceChildren(icon(I.down)); c.querySelector('.vuln-list')?.remove(); }
        };
        head.addEventListener('click', toggle);
        head.addEventListener('keydown', e => { if (e.target === head && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); toggle(); } });
        if (open.has(id)) toggle();
        return c;
    }
    function historyView(rows) {
        const t = table('vuln-history', ['Schweregrad', 'Score', 'CVE', 'Programm', 'Version', 'Behoben durch', 'Gefunden am', 'Behoben am'], rows, h => el('tr', null, el('td', null, badge(h.severity)), el('td', 'num', score(h.score)), el('td', null, nvd(h.id)), el('td', 'sw-name', h.name), el('td', 'mono fine', h.version),
            el('td', null, h.outcome === 'updated' ? `Update auf ${h.newVersion}` : 'Programm nicht mehr da'), el('td', 'nowrap', stamp(h.since)), el('td', 'nowrap', stamp(h.gone))), 'Noch nichts behoben. Hier steht künftig jede Lücke, die das Gerät einmal hatte.');
        $('body').replaceChildren(el('section', 'card', t.box));
    }

    // ---- Bedienung ----
    $('scan')?.addEventListener('click', async () => { if (!device) scanDialog(); else if (await window.bastionVulnScan('device', device)) load(); });
    if (!device) {
        $('hidden').addEventListener('click', hiddenDialog);
        let typing = 0;
        const bind = (name, prop, event = 'change') => { const c = $(name); if (!c) return; c[prop === 'unfixed' ? 'checked' : 'value'] = state[prop]; c.addEventListener(event, () => { state[prop] = prop === 'unfixed' ? c.checked : c.value; save(); clearTimeout(typing); typing = setTimeout(load, event === 'input' ? 300 : 0); }); };
        bind('q', 'q', 'input'); bind('customer', 'customer'); bind('severity', 'severity'); bind('kind', 'kind'); bind('unfixed', 'unfixed');
        const tags = $('tags'), title = tags.querySelector('summary'), boxes = [...tags.querySelectorAll('input')];
        state.tags = state.tags.filter(t => boxes.some(b => b.value === t));
        const named = () => { title.textContent = state.tags.length ? state.tags.join(', ') : 'Beliebig'; };
        boxes.forEach(b => { b.checked = state.tags.includes(b.value); b.addEventListener('change', () => { state.tags = boxes.filter(x => x.checked).map(x => x.value); named(); save(); load(); }); });
        named();
    }
    document.addEventListener('bastion:inventory', e => { if (device && e.detail?.done) { e.preventDefault(); load(true); } });
    load();
})();
