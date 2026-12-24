// Schwachstellen (ab 0.69.0): „Sicherheit“, Reiter am Kunden und Reiter am Gerät.
(() => {
    'use strict';
    const root = document.querySelector('[data-vuln]');
    if (!root) return;
    const $ = name => root.querySelector(`[data-v-${name}]`);
    const { device, customer } = root.dataset, manage = !!root.dataset.manage;
    /** Gerät, zu dem eine Lücke gehört: am Gerät die Seite selbst, beim Kunden das aufgeklappte. */
    const own = device ? { id: device, name: root.dataset.name, site: root.dataset.site, siteName: root.dataset.siteName, of: root.dataset.of, ofName: root.dataset.ofName, everywhere: !!root.dataset.global } : null;
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const icon = d => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), p = document.createElementNS('http://www.w3.org/2000/svg', 'path'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('aria-hidden', 'true'); p.setAttribute('d', d); s.append(p); return s; };
    const I = {
        folder: 'M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z', drive: 'M3 13h18M5 6h14l2 7v5a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-5zM17 16h.01', right: 'M9 6l6 6-6 6', back: 'M12 19V5M6 11l6-6 6 6',
        flame: 'M12 3c1 4 5 5 5 10a5 5 0 0 1-10 0c0-2 1-3 2-4 0 2 1 3 2 3 1-3-1-5 1-9z', down: 'M6 9l6 6 6-6', up: 'M6 15l6-6 6 6', ext: 'M14 4h6v6M20 4l-9 9M18 14v5H5V6h5', x: 'M6 6l12 12M18 6L6 18',
        open: 'M4 5h16v11H4zM9 20h6M12 16v4', update: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', shield: 'M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7z', eye: 'M3 3l18 18M10 6a9 9 0 0 1 11 6 12 12 0 0 1-2 3M6 7a12 12 0 0 0-3 5 9 9 0 0 0 12 6',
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
    /** Gilt nur, wenn etwas dazu kommt, das Bastion am Gerät nicht feststellen kann. */
    const maybe = (n, why) => { const b = el('span', 'badge sv b', (n ? N(n) + ' ' : '') + 'Bedingt'); b.dataset.tip = why ? `${why}. Ob das hier so ist, kann Bastion nicht feststellen.` : 'Gilt nur zusammen mit etwas, das Bastion am Gerät nicht feststellen kann. Zählt in den anderen Zahlen nicht mit.'; b.tabIndex = 0; return b; };
    const badges = c => [c.conditional > 0 && maybe(c.conditional), c.exploited > 0 && flame(c.exploited), ...Levels.filter(l => c[l[1]] > 0).map(l => badge(l[0], c[l[1]]))].filter(Boolean);
    /** Zahl zum Sortieren: ausgenutzt vor kritisch vor hoch. */
    const weight = c => [c.exploited, c.critical, c.high, c.medium, c.low, c.none, c.conditional];
    const heavier = (a, b) => { const x = weight(a), y = weight(b); for (let i = 0; i < x.length; i++) if (x[i] !== y[i]) return y[i] - x[i]; return 0; };
    const button = (text, cls, i, click) => { const b = el('button', 'button small ' + cls, i ? icon(i) : null, text); b.type = 'button'; b.addEventListener('click', e => { e.stopPropagation(); click(b); }); return b; };
    const nvd = id => { const a = el('a', 'vuln-cve', id, icon(I.ext)); a.href = 'https://nvd.nist.gov/vuln/detail/' + encodeURIComponent(id); a.target = '_blank'; a.rel = 'noopener noreferrer'; a.addEventListener('click', e => e.stopPropagation()); return a; };
    /** Balken eines laufenden Scans. Ohne Prozentzahl (ältere Agents) läuft er nur hin und her. */
    function bar(percent, text, about) {
        const i = el('i'); if (percent != null) i.style.width = percent + '%';
        const track = el('span', 'vuln-bar' + (percent == null ? ' open' : ''), i);
        track.setAttribute('role', 'progressbar'); track.setAttribute('aria-valuemin', 0); track.setAttribute('aria-valuemax', 100); if (percent != null) track.setAttribute('aria-valuenow', percent);
        return [track, percent != null && el('b', null, (about ? 'etwa ' : '') + percent + ' %'), text && el('span', 'muted', text)].filter(Boolean);
    }
    /** Stand in einer Zeile oder Karte der Übersicht. null: Hier läuft und wartet nichts. */
    function scanState(r) {
        if (r.progress) { const b = el('span', 'vuln-mini', ...bar(r.progress.percent, r.progress.percent == null ? 'Scan läuft' : '', r.progress.about)); if (r.progress.step) b.dataset.tip = r.progress.step; return b; }
        return r.requested ? el('span', 'muted fine', r.online ? 'Wartet auf den Scan' : 'Scan vorgemerkt, Gerät ist offline') : null;
    }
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

    /** Zahlen in diesen Spalten stehen mittig unter ihrer Überschrift. */
    const Middle = new Set(['Score', 'CVEs', 'Geräte']);
    // ---- Tabelle mit Filter im Spaltenkopf und Blättern ----
    function table(key, heads, items, row, empty) {
        const t = el('table', 'devices live-table'), body = el('tbody'), wrap = el('div', 'table-scroll', t);
        t.dataset.cols = key;
        t.append(el('thead', null, el('tr', null, ...heads.map(h => { const th = el('th', Middle.has(h) ? 'mid' : null, h); if (!h) th.dataset.filter = 'off'; return th; }))), body);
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
            tr.append(el('td', 'vuln-grade', badge(c.severity), c.condition && maybe(0, c.condition)), el('td', 'mid', score(c.score)), el('td', null, nvd(c.id)), el('td', null, c.exploited ? flame() : null), ...(context.program ? [] : [el('td', 'mid', N(c.devices))]),
                el('td', 'mono fine', c.fixed || (c.last ? 'nach ' + c.last : 'noch offen')), el('td', 'nowrap', date(c.published)), el('td', 'vuln-text', c.text || '–'));
            tr.addEventListener('click', () => drawer(c, context, list));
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
    /** Breite je Art der Leiste, in diesem Browser gemerkt. Schmaler als Min und breiter als das Fenster geht nicht. */
    const Side = { cve: 760, software: 1080 }, SideMin = 420, sideMax = () => Math.max(SideMin, innerWidth - 60);
    function grip(d, kind) {
        const key = 'bastion.vuln.side.' + kind, h = el('div', 'vuln-grip');
        let width = Side[kind];
        try { width = Number(localStorage.getItem(key)) || width; } catch { }
        const set = w => { width = Math.round(Math.min(sideMax(), Math.max(SideMin, w))); d.style.width = `min(${width}px, 100vw)`; h.setAttribute('aria-valuenow', width); };
        const keep = () => { try { width === Side[kind] ? localStorage.removeItem(key) : localStorage.setItem(key, width); } catch { } };
        h.tabIndex = 0; h.setAttribute('role', 'separator'); h.setAttribute('aria-orientation', 'vertical'); h.setAttribute('aria-label', 'Breite ändern'); h.title = 'Ziehen ändert die Breite, Doppelklick stellt sie zurück';
        h.addEventListener('pointerdown', e => { if (e.button) return; e.preventDefault(); h.setPointerCapture(e.pointerId); d.classList.add('sizing'); });
        h.addEventListener('pointermove', e => { if (h.hasPointerCapture(e.pointerId)) set(innerWidth - e.clientX); });
        h.addEventListener('lostpointercapture', () => { d.classList.remove('sizing'); keep(); });
        h.addEventListener('dblclick', () => { set(Side[kind]); keep(); });
        h.addEventListener('keydown', e => { const by = { ArrowLeft: 40, ArrowRight: -40 }[e.key]; if (by) { e.preventDefault(); set(width + by); keep(); } });
        set(width);
        return h;
    }
    function side(kind, title, ...marks) {
        const d = el('dialog', 'vuln-drawer'), close = el('button', 'icon-button', icon(I.x)), body = el('div', 'vuln-drawer-body'), foot = el('footer');
        close.type = 'button'; close.setAttribute('aria-label', 'Schließen'); close.addEventListener('click', () => d.close());
        d.append(grip(d, kind), el('header', null, el('strong', null, title), ...marks, close), body, foot);
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal(); close.blur();
        return { d, body, foot };
    }
    /** Vergleicht Versionen aus Zahlen und Punkten. null: anderes Schema, dann hilft nur Gleichheit. */
    function older(a, b) {
        const x = String(a).split('.').map(Number), y = String(b).split('.').map(Number);
        if ([...x, ...y].some(Number.isNaN)) return null;
        for (let i = 0; i < Math.max(x.length, y.length); i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) - (y[i] || 0);
        return 0;
    }
    /** Was dasselbe Update noch schließt: dieselbe KB-Nummer oder eine Lücke, die schon mit einer früheren Version behoben war. */
    const related = (c, list, p) => !p || !c.fixed ? [] : list.filter(o => o.id !== c.id && o.fixed && (o.fixed === c.fixed || c.note && o.note === c.note || p.kind !== 'package' && older(o.fixed, c.fixed) < 0));
    function drawer(c, context, list = []) {
        const { body, foot, d } = side('cve', c.id, badge(c.severity), c.score != null && el('span', 'badge', score(c.score)), c.condition && maybe(0, c.condition), c.exploited && flame());
        const part = (title, ...kids) => { const s = el('section', null, el('h3', null, title), ...kids); body.append(s); return s; };
        const p = context.program, dev = context.device;
        const kb = /^KB\d+$/.test(c.note || '') ? c.note : null, missing = el('div', 'vuln-box vuln-missing');
        missing.append(el('strong', null, kb ? `${kb} fehlt` : c.fixed ? `Version ${c.fixed} oder neuer fehlt` : c.last ? `Eine neuere Version als ${c.last} fehlt` : 'Es gibt noch kein Update'),
            el('span', 'muted', [p && p.version && (c.fixed || c.last) ? `Installiert ist ${p.version}` : '', kb && c.fixed ? `das Update bringt ${c.fixed}` : '', c.note === 'esm' ? 'gibt es nur mit Ubuntu Pro' : '', p?.fix ? `${p.fix.source} bietet ${p.fix.version} an` : ''].filter(Boolean).join(', ')));
        if (c.link) { const a = el('a', null, 'Seite des Herstellers', icon(I.ext)); a.href = c.link; a.target = '_blank'; a.rel = 'noopener noreferrer'; missing.append(a); }
        part(c.fixed || c.last ? 'Fehlendes Update' : 'Update', missing);
        if (c.condition) part('Gilt nur unter einer Bedingung', el('div', 'vuln-box', el('strong', null, c.condition + '.'), el('div', 'muted', 'Ob das auf diesem Gerät so ist, kann Bastion nicht feststellen. Trifft es nicht zu, kannst du die Lücke als Fehlalarm setzen.')));
        part('Beschreibung', el('div', 'vuln-box', c.text || 'Die Quelle nennt keine Beschreibung.'));
        if (c.exploited) part('Wird bereits ausgenutzt', el('div', 'vuln-box bad', `Seit ${date(c.exploited.added)} auf der Liste der US-Behörde CISA.` + (c.exploited.due ? ` Deren Frist zum Schließen: ${date(c.exploited.due)}${c.exploited.overdue ? ', überfällig' : ''}.` : '') + (c.exploited.ransomware ? ' Wird auch für Erpressungssoftware benutzt.' : '')));
        const same = related(c, list, p);
        if (same.length) {
            const box = el('div', 'vuln-related');
            const chips = items => items.map(o => { const b = el('button', 's' + o.severity, o.id); b.type = 'button'; b.title = level(o.severity)[2] + (o.score != null ? ' ' + score(o.score) : ''); b.addEventListener('click', () => { d.close(); drawer(o, context, list); }); return b; });
            box.append(...chips(same.slice(0, 24)));
            if (same.length > 24) box.append(button(`${N(same.length - 24)} weitere`, 'ghost', null, b => { b.remove(); box.append(...chips(same.slice(24))); }));
            part(`Dasselbe Update schließt auch (${N(same.length)})`, box);
        }
        if (p) {
            const why = el('div', 'vuln-box mono'), step = (text, cls = '') => why.append(el('span', 'step ' + cls, text)), sub = (...texts) => texts.filter(Boolean).forEach(t => step(t, 'sub'));
            step(p.kind === 'os' ? 'System des Geräts' : p.kind === 'package' ? 'Paket ist installiert' : p.kind === 'portable' ? 'Programm ohne Installation gefunden' : p.kind === 'setup' ? 'Setup-Datei gefunden' : 'Programm ist installiert');
            const registry = /^HK/.test(p.place || '');
            sub(p.place, registry ? `DisplayName = „${p.name}“` : `Name: „${p.name}“`, `Version: ${p.version}`, p.path && `Pfad: ${p.path}`, p.packages && p.packages !== p.name && 'Installiert daraus: ' + p.packages, p.copies && `Noch ${p.copies} weitere Kopien`);
            step('Zuordnung');
            sub(p.match + (p.certain ? ' (fest hinterlegt)' : ' (nur am Namen erkannt, bitte prüfen)'));
            step('Regel laut ' + c.source);
            step(c.fixed ? `Betroffen ist jede Version kleiner als ${c.fixed}` : c.last ? `Betroffen ist jede Version bis einschließlich ${c.last}` : 'Betroffen ist jede Version, die Distribution hat noch keine Korrektur', 'rule');
            if (c.fixed || c.last) step(`${p.version} ${c.fixed ? 'ist kleiner als ' + c.fixed : 'liegt nicht über ' + c.last}: betroffen`, 'rule');
            if (c.condition) step(`Bedingung: ${c.condition}, hier nicht feststellbar`, 'rule');
            const proofs = el('div', 'vuln-proofs', part('Nachweis 1: Versionsvergleich', why));
            const check = checkOf(p), box = el('div', 'vuln-box mono', ...(p.steps ? p.steps.split('\n').map(s => el('div', null, s)) : [el('div', 'muted', p.check ? 'Keine Einzelheiten.' : 'Noch nicht geprüft. Der Agent prüft beim nächsten Scan nach, sobald das Gerät online ist.')]));
            if (p.checkedUtc) box.append(el('div', 'muted', '│ geprüft am ' + stamp(p.checkedUtc)));
            proofs.append(part('Nachweis 2: Prüfung am Gerät', el('p', 'vuln-check', el('span', 'badge ' + check[1], check[0]), ' ', el('span', 'muted fine', check[2])), box));
            body.append(proofs);
        }
        if (c.vector) part('Bewertung (CVSS-Vektor)', el('div', 'vuln-box mono fine', c.vector));
        const more = el('div', 'vuln-box vuln-links');
        for (const [text, href] of [['NVD', 'https://nvd.nist.gov/vuln/detail/'], ['CVE.org', 'https://www.cve.org/CVERecord?id='], ...(c.exploited ? [['CISA', 'https://www.cisa.gov/known-exploited-vulnerabilities-catalog?search_api_fulltext=']] : [])]) {
            const a = el('a', null, text, icon(I.ext)); a.href = href + encodeURIComponent(c.id); a.target = '_blank'; a.rel = 'noopener noreferrer'; more.append(a);
        }
        part('Mehr dazu', more);
        part('Veröffentlichung', el('div', 'vuln-box', `Veröffentlicht am ${date(c.published)}` + (c.modified ? ` · zuletzt geändert am ${date(c.modified)}` : '') + ` · Version laut ${c.source}` + (p ? ` · auf dem Gerät gefunden am ${date(c.since)}` : '')));
        if (p?.fix?.can) foot.append(button(`Auf ${p.fix.version} aktualisieren`, '', I.update, () => { d.close(); fixDialog(p.group, p.name, dev); }));
        if (dev && !device) foot.append(button('Gerät öffnen', 'secondary', I.open, () => { location.href = `/devices/${dev.id}?tab=vulnerabilities`; }));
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
        const x = context.device;
        if (x) {
            scope = el('select', 'select');
            scope.append(option('device:' + x.id, `Nur dieses Gerät (${x.name})`));
            if (x.site) scope.append(option('site:' + x.site, `Ganzer Standort ${x.siteName}`), option('customer:' + x.of, `Ganzer Kunde ${x.ofName}`));
            if (x.everywhere) scope.append(option('all:', 'Alle Kunden'));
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

    // ---- Vorgaben: wie oft, wann und welche Ordner nicht ----
    const parent = path => path.replace(/[\\/][^\\/]*$/, '');
    async function rulesDialog(level, target = '', path = '') {
        const { d, content, cancel, ok } = dialog('Häufigkeit und Ordner', 'wide vuln-rules');
        ok.remove(); cancel.textContent = 'Schließen';
        let scope;
        if (own) {
            scope = el('select', 'select');
            scope.append(option('device:' + own.id, `Nur dieses Gerät (${own.name})`));
            if (own.site) scope.append(option('site:' + own.site, `Ganzer Standort ${own.siteName}`), option('customer:' + own.of, `Ganzer Kunde ${own.ofName}`));
            if (own.everywhere) scope.append(option('all:', 'Alle Kunden'));
        } else {
            try { const t = await loadTargets(); scope = targetSelect(t, !customer && t.all ? ['all:', 'Alle Kunden'] : null); if (!customer && t.all && t.parts.length) { const g = el('optgroup'); g.label = 'Zuweisungen'; g.append(...t.parts.map(r => option('rule:' + r.id, r.name))); scope.append(g); } }
            catch (e) { d.close(); failed(e); return; }
        }
        const wanted = level ? `${level}:${target || ''}` : customer ? 'customer:' + customer : '';
        // Ein Gerät, das in der Auswahl der Übersicht nicht vorkommt, lässt sich trotzdem öffnen.
        if (wanted && ![...scope.options].some(o => o.value === wanted)) scope.append(option(wanted, 'Diese Ebene'));
        if (wanted) scope.value = wanted;
        const box = el('div', 'vuln-rules-box'); content.append(field('Gilt für', scope), box);
        const at = () => { const [level, target] = scope.value.split(':'); return { level, target: target || null }; };
        const refresh = () => load(true);
        async function show() {
            let r;
            try { r = await get('Rules', at()); } catch (e) { box.replaceChildren(el('p', 'muted', e.message)); return; }
            // Wie oft
            const often = el('select', 'select'), from = el('select', 'select'), to = el('select', 'select'), hint = el('p', 'muted fine vuln-often');
            if (r.inherited) often.append(option('', `Wie die Ebene darüber (${r.inherited.text}, ${r.inherited.from})`));
            often.append(...r.choices.map(c => option(c.hours, c.text)));
            Object.assign(often.dataset, { duration: 'hours', min: 1, max: r.max, value: r.plan ? r.plan.hours : '' });
            for (let h = 0; h < 24; h++) { from.append(option(h, h + ' Uhr')); to.append(option(h, h + ' Uhr')); }
            from.value = r.plan?.from ?? 0; to.value = r.plan?.to ?? 0; from.setAttribute('aria-label', 'Von'); to.setAttribute('aria-label', 'Bis');
            const when = el('select', 'select'); when.append(option('any', 'Jederzeit'), option('window', 'Nur in diesem Zeitfenster')); when.value = from.value === to.value ? 'any' : 'window'; when.setAttribute('aria-label', 'Uhrzeit');
            const times = el('span', 'scan-window', from, ' bis ', to), windowRow = el('div', 'vuln-when', when, times);
            const sync = () => {
                const hours = often.value === '' ? null : Number(often.value);
                windowRow.hidden = !hours; times.hidden = when.value === 'any';
                hint.textContent = hours && hours < 3 ? 'Jeder Scan durchsucht alle Laufwerke. So oft hintereinander belastet das ein Gerät spürbar.' : hours && when.value === 'window' ? 'Es gilt die Zeitzone für Zeitpläne. War das Gerät im ganzen Zeitfenster aus, holt es den Scan nach, sobald es sich wieder meldet.' : '';
            };
            const savePlan = async () => {
                sync();
                if (often.value === 'custom') return;
                if (when.value === 'window' && from.value === to.value) { from.value = 22; to.value = 6; }
                try { const x = await post('Plan', { ...at(), hours: often.value === '' ? null : often.value, from: when.value === 'any' ? 0 : from.value, to: when.value === 'any' ? 0 : to.value }); window.bastionToast(x.message, 'ok'); refresh(); } catch (e) { failed(e); }
            };
            [often, when, from, to].forEach(c => c.addEventListener('change', savePlan));
            // Welche Ordner nicht
            const input = el('input'), mode = el('select', 'select'); input.type = 'text'; input.maxLength = 300; input.value = path; path = ''; input.placeholder = 'C:\\Daten\\Archiv, C:\\Users\\*\\Downloads oder node_modules'; input.setAttribute('aria-label', 'Ordner'); input.spellcheck = false;
            const modes = [['false', 'Durchsuchen, Funde ausblenden'], ['true', 'Gar nicht durchsuchen']];
            mode.append(...modes.map(m => option(m[0], m[1]))); mode.setAttribute('aria-label', 'Was damit passiert');
            const send = async (args, sure = false) => {
                try {
                    const x = await post('Folder', { ...at(), ...args, sure });
                    if (x.warning) { if (await window.bastionConfirm(x.warning, { title: 'Sehr weiter Eintrag', ok: 'Trotzdem eintragen' })) return send(args, true); return false; }
                    window.bastionToast(x.message, x.ok ? 'ok' : 'warn');
                    if (x.ok) { await show(); refresh(); }
                    return x.ok;
                } catch (e) { failed(e); return false; }
            };
            const add = button('Hinzufügen', '', null, () => input.value.trim() ? send({ path: input.value, skip: mode.value }) : input.focus());
            input.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); add.click(); } });
            const list = table('vuln-folders', ['Ordner', 'Was damit passiert', 'Eingetragen', ''], r.folders, f => {
                const m = el('select', 'select'); m.append(...modes.map(x => option(x[0], x[1]))); m.value = String(f.skip); m.setAttribute('aria-label', 'Was mit ' + f.path + ' passiert');
                m.addEventListener('change', () => send({ old: f.path, path: f.path, skip: m.value }));
                const td = el('td', null, m); td.dataset.filter = modes[f.skip ? 1 : 0][1];
                return el('tr', null, el('td', 'mono fine vuln-folder', f.path), td, el('td', 'muted fine', [f.by, f.at && date(f.at)].filter(Boolean).join(', ')), el('td', 'right', button('Entfernen', 'ghost', null, async () => { if (await window.bastionConfirm(`„${f.path}“ entfernen? Der Ordner wird beim nächsten Scan wieder durchsucht.`)) send({ old: f.path }); })));
            }, 'Auf dieser Ebene ist kein Ordner eingetragen.');
            box.replaceChildren(el('h3', null, 'Wie oft'), often, windowRow, hint, el('h3', null, 'Ordner ignorieren'),
                el('p', 'muted fine', 'Unterordner gehören dazu, * steht für einen beliebigen Ordnernamen. Ohne Pfad gilt ein Name überall. Normalerweise wird der Ordner weiter durchsucht, seine Funde stehen dann unter „Ausgeblendet“. „Gar nicht durchsuchen“ macht den Scan schneller, dafür erfährst du von dort nichts mehr. Installierte Programme prüft Bastion in jedem Fall.'),
                el('div', 'vuln-add', input, button('Durchsuchen', 'secondary', I.folder, () => folderDialog(at(), input.value, p => { input.value = p; input.focus(); })), mode, add), list.box);
            if (r.above.length) box.append(el('h3', null, 'Gilt hier außerdem'), table('vuln-folders-above', ['Ordner', 'Was damit passiert', 'Eingetragen bei'], r.above, f => el('tr', null, el('td', 'mono fine vuln-folder', f.path), el('td', null, modes[f.skip ? 1 : 0][1]), el('td', null, f.scope)), '').box);
            if (r.others.length) box.append(el('h3', null, 'Eigene Vorgaben gibt es bei'), el('div', 'vuln-others', ...r.others.map(o => button(o.name, 'secondary', null, () => { if (![...scope.options].some(x => x.value === o.key)) scope.append(option(o.key, o.name)); scope.value = o.key; show(); }))));
            sync();
            if (input.value) input.focus();
        }
        scope.addEventListener('change', show);
        show();
    }

    /** Ordner live auf einem Gerät auswählen, das gerade online ist. */
    let lastBrowsed = '';
    async function folderDialog(place, start, pick) {
        let devices;
        try { devices = await get('FolderDevices', place); } catch (e) { failed(e); return; }
        const usable = devices.filter(x => x.online && !x.old), one = place.level === 'device';
        if (!usable.length) {
            window.bastionToast(!devices.length ? 'Dafür brauchst du auch das Recht, die Dateien der Geräte anzusehen.' : one && !devices[0].online ? `${devices[0].name} ist offline. Den Ordner kannst du trotzdem von Hand eintragen.`
                : one || devices.some(x => x.online) ? 'Dafür ist ein neuerer Agent nötig (ab 0.77.0). Den Ordner kannst du trotzdem von Hand eintragen.' : 'Hier ist gerade kein Gerät online. Den Ordner kannst du trotzdem von Hand eintragen.', 'info');
            return;
        }
        const { d, content, cancel, ok } = dialog('Ordner auswählen', 'vuln-browse');
        d.dataset.noDraft = ''; d.dataset.noDirty = '';
        const dev = el('select', 'select'), list = el('div', 'browse-list'), crumbs = el('nav', 'browse-path'), search = el('input'), info = el('p', 'muted fine browse-info');
        list.tabIndex = 0; list.setAttribute('role', 'listbox'); list.setAttribute('aria-label', 'Ordner'); crumbs.setAttribute('aria-label', 'Pfad');
        search.type = 'search'; search.placeholder = 'In diesem Ordner suchen'; search.setAttribute('aria-label', 'In diesem Ordner suchen');
        dev.append(...usable.map(x => option(x.id, [x.name, place.level === 'all' || place.level === 'rule' ? x.customer : null, place.level === 'site' ? null : x.site].filter(Boolean).join(' · '))));
        if (usable.some(x => x.id === lastBrowsed)) dev.value = lastBrowsed;
        if (!one) content.append(field('Gerät (nur eingeschaltete)', dev));
        content.append(crumbs, search, list, info);
        ok.textContent = 'Übernehmen';
        let now = null, chosen = '', first = true, asked = 0;
        const choose = (path, row) => { chosen = path; for (const r of list.children) r.setAttribute('aria-selected', r === row); ok.disabled = !chosen; info.textContent = chosen ? 'Ausgewählt: ' + chosen : 'Klick auf einen Ordner wählt ihn aus, Doppelklick oder der Pfeil öffnet ihn.'; };
        const draw = () => {
            const q = search.value.trim().toLocaleLowerCase('de'), rows = now.folders.filter(f => !q || (f.name + ' ' + (f.label || '')).toLocaleLowerCase('de').includes(q));
            list.replaceChildren(...rows.map(f => {
                const into = el('button', 'icon-button', icon(I.right)); into.type = 'button'; into.setAttribute('aria-label', f.name + ' öffnen'); into.dataset.tip = 'Öffnen'; into.addEventListener('click', e => { e.stopPropagation(); open(f.path); });
                const row = el('div', 'browse-row' + (f.hidden ? ' hidden-item' : ''), icon(now.path ? I.folder : I.drive), el('span', null, f.name, f.label && el('span', 'muted', ' ' + f.label)), into);
                row.setAttribute('role', 'option'); row.tabIndex = -1; row.setAttribute('aria-selected', 'false'); row.dataset.path = f.path;
                row.addEventListener('click', () => { choose(f.path, row); row.focus(); }); row.addEventListener('dblclick', () => open(f.path));
                return row;
            }));
            if (!rows.length) list.append(el('p', 'muted browse-empty', q ? 'Kein Ordner passt zur Suche.' : 'Hier gibt es keine Unterordner.'));
            else if (now.more) list.append(el('p', 'muted browse-empty', 'Hier liegen sehr viele Ordner, es sind nicht alle aufgeführt. Den Pfad kannst du auch von Hand eintragen.'));
        };
        const path = () => {
            // Jeder Teil des Pfads führt direkt dorthin.
            const windows = usable.find(x => x.id === dev.value).platform === 'windows', parts = [], sep = windows ? '\\' : '/';
            if (windows) parts.push(['Laufwerke', '']);
            if (now.path) {
                let sum = windows ? '' : '/'; if (!windows) parts.push(['/', '/']);
                for (const p of now.path.split(sep).filter(Boolean)) { sum = windows ? (sum ? sum.replace(/\\$/, '') + sep + p : p + sep) : (sum === '/' ? '/' : sum + '/') + p; parts.push([p, sum]); }
            }
            crumbs.replaceChildren(...parts.flatMap(([name, to], i) => { const last = i === parts.length - 1, b = el(last ? 'strong' : 'button', last ? null : 'link-button', name); if (!last) { b.type = 'button'; b.addEventListener('click', () => open(to)); } return i ? [el('span', 'muted', '›'), b] : [b]; }));
        };
        async function open(to, fallback = false) {
            const mine = ++asked; list.setAttribute('aria-busy', 'true');
            let r;
            try { r = await post('Folders', { id: dev.value, path: to, first }); } catch (e) { r = { ok: false, message: e.message }; }
            if (mine !== asked || !d.isConnected) return;
            list.removeAttribute('aria-busy');
            if (!r.ok && fallback) return open('');
            first = false;
            if (!r.ok) { window.bastionToast(r.message, 'error'); if (!now) { list.replaceChildren(el('p', 'muted browse-empty', r.message)); choose('', null); } return; }
            now = r.list; search.value = ''; path(); draw(); choose(now.path, null); list.scrollTop = 0; lastBrowsed = dev.value;
        }
        search.addEventListener('input', () => now && draw());
        dev.addEventListener('change', () => { now = null; first = true; open(''); });
        list.addEventListener('keydown', e => {
            const rows = [...list.querySelectorAll('.browse-row')], i = rows.indexOf(document.activeElement), go = n => { const r = rows[Math.max(0, Math.min(rows.length - 1, n))]; if (r) { r.focus(); choose(r.dataset.path, r); } };
            if (e.target.closest('button')) return;
            if (e.key === 'ArrowDown') go(i + 1); else if (e.key === 'ArrowUp') go(i - 1); else if ((e.key === 'Enter' || e.key === 'ArrowRight') && i >= 0) open(rows[i].dataset.path); else if ((e.key === 'Backspace' || e.key === 'ArrowLeft') && now?.parent != null) open(now.parent); else return;
            e.preventDefault();
        });
        ok.addEventListener('click', () => { if (chosen) { d.close(); pick(chosen); } });
        ok.disabled = true;
        // Steht schon ein ganzer Pfad im Feld, geht es dort los.
        const from = start.trim(); open(/^([a-z]:[\\/]|\/)[^*?]*$/i.test(from) ? from : '', true);
    }

    async function fixDialog(group, name, dev = own) {
        let plan;
        try { plan = await get('Fix', { group, customer: customer || state.customer, tags: dev ? [] : state.tags, device: dev?.id }); } catch (e) { failed(e); return; }
        if (!plan.length) { window.bastionToast('Dafür gibt es gerade kein passendes Update über Bastion.', 'warn'); return; }
        const versions = [...new Set(plan.map(p => p.to))], sources = [...new Set(plan.map(p => p.source))];
        const { d, content, actions, cancel, ok } = dialog(dev ? `${name} aktualisieren?` : `${name} überall beheben?`, 'wide vuln-fix');
        content.append(el('p', null, `Installiert ${versions.length === 1 ? versions[0] : 'das passende Update'} über ${sources.join(', ')} auf den gewählten Geräten. Danach prüft Bastion neu.`));
        const picked = new Set(plan.filter(p => p.can && !p.waiting).map(p => p.id));
        const sync = () => { const n = picked.size; ok.disabled = !n; ok.replaceChildren(icon(I.shield), n ? `Auf ${many(n, 'Gerät', 'Geräten')} installieren` : 'Geräte auswählen'); };
        const view = table('vuln-fix', ['', 'Gerät', ...(customer || dev ? [] : ['Kunde']), 'Version', 'Schließt', 'Ablauf'], plan, p => {
            const box = el('input'); box.type = 'checkbox'; box.checked = picked.has(p.id); box.disabled = !p.can; box.setAttribute('aria-label', p.name + ' auswählen');
            box.addEventListener('change', () => { box.checked ? picked.add(p.id) : picked.delete(p.id); sync(); });
            return el('tr', null, el('td', 'sel', box), el('td', null, el('strong', null, p.name)), ...(customer || dev ? [] : [el('td', null, p.customer || 'Nicht zugeordnet')]), el('td', 'mono fine', `${p.version} → ${p.to}`), el('td', null, many(p.closes, 'Lücke', 'Lücken')),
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
            const [lv, target] = (h.rule || ':').split(':');
            const back = h.folder ? h.can && button('Ordner …', 'ghost', null, () => rulesDialog(lv, target)) : h.can && button('Wieder mitzählen', 'ghost', null, async b => { b.disabled = true; try { window.bastionToast((await post('Show', { ids: [h.id] })).message, 'ok'); after(); } catch (e) { failed(e); b.disabled = false; } });
            return el('tr', null, el('td', null, nvd(h.cve)), el('td', null, h.group, h.device && el('span', 'muted fine vuln-path', h.device), h.path && el('span', 'muted fine vuln-path', h.path)), el('td', null, el('span', 'badge ' + (h.folder ? 'outline' : h.falsePositive ? 'info' : 'warn'), h.folder ? 'Ordner' : h.falsePositive ? 'Fehlalarm' : 'Ignoriert')), el('td', null, h.scope), el('td', 'vuln-reason', h.reason), el('td', null, h.by), el('td', 'nowrap', date(h.at)), el('td', 'right', back));
        }, 'Nichts ausgeblendet.').box;
    }
    async function hiddenDialog() {
        const { d, content, cancel, ok } = dialog('Ausgeblendet', 'wide vuln-wide');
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
    const state = { view: '', q: '', customer: '', tags: [], severity: '', kind: '', update: '', unfixed: false, sort: 'severity' };
    try { Object.assign(state, JSON.parse(sessionStorage.getItem(Key) || '{}')); } catch { }
    const from = new URLSearchParams(location.search);
    if (from.has('q')) Object.assign(state, { q: from.get('q'), customer: '', tags: [], severity: '', kind: '', update: '', unfixed: from.get('unfixed') === 'true' }); // aus der Suche: nur diese Lücke, ohne alte Filter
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
            $('summary').replaceChildren(`${many(data.total.total, 'verschiedene CVE', 'verschiedene CVEs')}${data.total.findings > data.total.total ? ` (${N(data.total.findings)} Funde)` : ''} · ${N(data.rows.length)} von ${many(data.devices, 'Gerät', 'Geräten')} betroffen` + (data.feeds.updated ? ` · Datenstand ${stamp(data.feeds.updated)}` : '')
                + (data.scanning - data.running > 0 ? ` · ${many(data.scanning - data.running, 'Gerät wartet', 'Geräte warten')} auf den Scan` : '') + (data.pending ? ` · ${many(data.pending, 'Gerät wartet', 'Geräte warten')} auf Verbindung` : ''),
                ...rest(data.missing, 'noch nicht geprüft', 'Noch nicht geprüft'), ...rest(data.failed, 'mit fehlgeschlagenem Scan', 'Letzter Scan fehlgeschlagen'));
            if ($('stop')) $('stop').hidden = !(data.scanning + data.pending);
            const sum = data.done + data.scanning;
            $('progress').hidden = !data.scanning;
            $('progress').replaceChildren(...(data.scanning ? bar(data.running || data.done ? data.percent : null, sum > 1 ? `${N(data.done)} von ${many(sum, 'Gerät', 'Geräten')} fertig` : data.running ? 'Scan läuft' : 'Scan startet gleich') : []));
            $('hidden-text').textContent = `Ausgeblendet (${N(data.hidden)})`;
            render();
            if (busy || data.scanning) again(data.scanning ? 3000 : 8000); else clearTimeout(timer);
        } catch (e) { if (mine === round && !quiet) { $('summary').textContent = e.message; } }
    }
    /** Geräte ohne Schwachstellen stehen nicht in der Liste. Die ohne Ergebnis fallen hier auf. */
    function rest(list, text, title) {
        if (!list.length) return [];
        const b = el('button', 'link-button', `${many(list.length, 'Gerät', 'Geräte')} ${text}`); b.type = 'button';
        b.addEventListener('click', () => {
            const { body, foot } = side('software', title); foot.hidden = true;
            body.append(table('vuln-rest', ['Gerät', ...(customer ? [] : ['Kunde']), 'Standort', ...(list.some(x => x.error) ? ['Grund'] : [])], list, x =>
                el('tr', null, el('td', 'host', link(`/devices/${x.id}?tab=vulnerabilities`, x.name)), ...(customer ? [] : [el('td', null, x.customer || 'Nicht zugeordnet')]), el('td', null, x.site || '–'), ...(list.some(y => y.error) ? [el('td', 'muted', x.error || '–')] : [])), 'Keine Geräte.').box);
        });
        return [' · ', b];
    }
    function tiles() {
        const t = data.total;
        const tile = (mark, n, text, cls) => { const b = el('button', 'stat ' + (cls || ''), mark, el('div', 'stat-value', N(n)), el('small', cls === 'hot' && n ? 'bad' : '', text)); b.type = 'button'; return b; };
        const pick = (b, value) => { b.addEventListener('click', () => { state.severity = state.severity === value ? '' : value; $('severity').value = state.severity; $('severity').dispatchEvent(new Event('change', { bubbles: true })); }); b.setAttribute('aria-pressed', state.severity === value); return b; };
        $('tiles').replaceChildren(...Levels.slice(0, 4).map(l => pick(tile(badge(l[0]), t[l[1]], t[l[1]] === 1 ? 'CVE' : 'CVEs'), String(l[0]))), pick(tile(flame(), t.exploited, t.overdue ? `${N(t.overdue)} überfällig` : 'keine überfällig', 'hot'), '9'),
            ...(t.conditional || state.severity === '8' ? [pick(tile(maybe(0), t.conditional, 'nicht mitgezählt'), '8')] : []));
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

    /** Ring mit der Gesamtzahl in der Mitte. Ein Klick auf einen Abschnitt filtert nach dem Schweregrad. */
    function ring(used, t) {
        const svg = (tag, attrs, text) => { const e = document.createElementNS('http://www.w3.org/2000/svg', tag); for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v); if (text != null) e.textContent = text; return e; };
        const R = 48, C = 2 * Math.PI * R, gap = used.length > 1 ? 1.5 : 0;
        const box = svg('svg', { viewBox: '0 0 120 120', class: 'donut', role: 'img', 'aria-label': `${N(t.total)} Schwachstellen: ` + used.map(l => `${N(t[l[1]])} ${l[2]}`).join(', ') });
        box.append(svg('circle', { cx: 60, cy: 60, r: R, class: 'donut-track' }));
        let at = 0;
        for (const l of used) {
            // Auch ein einzelner Treffer unter Tausenden bleibt sichtbar.
            const len = C * t[l[1]] / t.total, part = svg('circle', { cx: 60, cy: 60, r: R, class: 'donut-seg sev-' + l[3], 'stroke-dasharray': `${Math.max(1, len - gap)} ${C}`, 'stroke-dashoffset': -at, transform: 'rotate(-90 60 60)' });
            part.append(svg('title', {}, `${l[2]}: ${N(t[l[1]])}`));
            box.append(part); at += len;
        }
        box.append(svg('text', { x: 60, y: 62, class: 'donut-num', 'text-anchor': 'middle' }, N(t.total)), svg('text', { x: 60, y: 74, class: 'donut-sub', 'text-anchor': 'middle' }, t.total === 1 ? 'Schwachstelle' : 'Schwachstellen'));
        return box;
    }

    function statsView() {
        const t = data.total, used = Levels.filter(l => t[l[1]] > 0);
        const legend = el('div', 'vuln-legend', ...Levels.map(l => el('span', null, el('i', l[3]), l[2], el('b', null, N(t[l[1]])), el('small', null, t.total ? `${(t[l[1]] / t.total * 100).toLocaleString('de-DE', { maximumFractionDigits: 0 })} %` : ''))),
            el('span', 'sum', 'Gesamt', el('b', null, N(t.total)), el('small')));
        const item = (title, sub, ...right) => el('div', 'vuln-item', el('div', null, title, el('small', null, sub)), ...right);
        const none = text => el('p', 'empty flat', text);
        const devices = [...data.rows].sort((a, b) => heavier(a.counts, b.counts)).slice(0, 8);
        const programs = [...data.software].sort((a, b) => b.counts.total - a.counts.total).slice(0, 8);
        // Hebel: wie viel ein Update bringt, gewichtet nach Schweregrad und Zahl der Geräte.
        const force = s => (s.counts.exploited * 25 + s.counts.critical * 10 + s.counts.high * 4 + s.counts.medium) * s.devices;
        const levers = data.software.filter(s => s.kind === 'installed').sort((a, b) => !!b.fix - !!a.fix || force(b) - force(a)).slice(0, 10);
        return el('div', 'vuln-stats',
            el('div', null, card('Schweregrade', null, t.total ? el('div', 'vuln-ring', ring(used, t), legend) : none('Keine Schwachstellen gefunden.')),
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
    const marks = c => { const td = el('td', 'vuln-badges', ...[c.conditional > 0 && small(el('span', 'badge sv b', N(c.conditional)), 'Bedingt', c.conditional), c.exploited > 0 && small(el('span', 'badge sv x', icon(I.flame), N(c.exploited)), 'Ausgenutzt', c.exploited), ...Levels.filter(l => c[l[1]] > 0).map(l => small(el('span', 'badge sv ' + l[3], N(c[l[1]])), l[2], c[l[1]]))]); td.dataset.filter = [c.conditional > 0 && 'Bedingt', c.exploited > 0 && 'Ausgenutzt', ...Levels.filter(l => c[l[1]] > 0).map(l => l[2])].filter(Boolean).join('\n'); return td; };
    const noDevices = () => !data.devices ? 'Hier gibt es noch keine Geräte.' : state.q.trim() || state.severity || state.kind ? 'Nichts passt zum Filter.' : data.missing.length === data.devices ? 'Noch kein Gerät geprüft.' : 'Auf keinem Gerät sind Schwachstellen bekannt.';
    function devicesView() {
        if (customer) return deviceCards();
        const sorted = () => [...data.rows].sort(Sorts[state.sort] && state.sort !== 'devices' ? Sorts[state.sort] : Sorts.severity);
        const t = table('vuln-devices', ['Gerät', ...(customer ? [] : ['Kunde']), 'Standort', 'System', 'CVEs', 'Schweregrade', 'Letzter Scan', 'Status'], sorted(), r => {
            const tr = el('tr'); tr.dataset.href = `/devices/${r.id}?tab=vulnerabilities`;
            tr.append(el('td', 'host', link(tr.dataset.href, r.name)), ...(customer ? [] : [el('td', null, r.customer || 'Nicht zugeordnet')]), el('td', 'muted', r.site || '–'), el('td', null, r.os.replace(/^Microsoft /, '')), el('td', 'mid', N(r.counts.total)), marks(r.counts),
                el('td', 'nowrap', r.scanned ? stamp(r.scanned) : '–'), el('td', null, el('span', 'status ' + (r.online ? 'online' : 'offline'), r.online ? 'Online' : 'Offline'), scanState(r) || ''));
            return tr;
        }, noDevices());
        return el('section', 'card', el('div', 'card-head', el('h2', null, `Geräte (${N(data.rows.length)})`), sorter([['severity', 'Schweregrad'], ['cves', 'Anzahl CVEs'], ['name', 'Name']], () => t.set(sorted()))), t.box);
    }

    // ---- Kunde: Geräte zum Aufklappen ----
    const openDevices = new Set(), kept = new Map();
    /** Trifft die Suche den Namen des Geräts, zeigt es alles. Am Gerät selbst sucht sie nur in Programmen. */
    const matchesDevice = r => !!state.q.trim() && [r.name, r.customer].some(t => t?.toLowerCase().includes(state.q.trim().toLowerCase()));
    const query = () => ({ severity: state.severity, kind: state.kind, unfixed: state.unfixed, q: state.q.trim() });
    function deviceCards() {
        const list = el('div'), box = el('div', null, list), title = el('h2', null, `Geräte (${N(data.rows.length)} betroffen)`);
        const rows = () => [...[...data.rows].sort(Sorts[state.sort] && state.sort !== 'devices' ? Sorts[state.sort] : Sorts.severity)];
        const foot = window.bastionPaging.footerAfter(list, 'vuln-device-cards', () => draw());
        function draw() {
            const part = foot.slice(rows());
            list.replaceChildren(...part.map(deviceCard));
            if (!part.length) list.append(el('p', 'empty flat', noDevices()));
        }
        box.prepend(el('div', 'vuln-cards-head', title, el('span', 'remote-spacer'), sorter([['severity', 'Schweregrad'], ['cves', 'Anzahl CVEs'], ['name', 'Name']], () => { foot.reset(); draw(); })));
        draw();
        return box;
    }
    /** Eine Karte bleibt dieselbe, solange sich am Gerät nichts ändert. So klappt beim Aktualisieren nichts zu, und die Seite springt nicht. */
    function deviceCard(r) {
        const same = JSON.stringify([r, query()]), old = kept.get(r.id);
        if (old?.same === same) return old.card;
        const c = r.counts, card = el('section', 'card vuln-card vuln-device'), caret = el('span', 'vuln-caret', icon(I.down));
        const name = link(`/devices/${r.id}?tab=vulnerabilities`, r.name); name.addEventListener('click', e => e.stopPropagation());
        const go = el('a', 'icon-button', icon(I.open)); go.href = name.href; go.dataset.tip = 'Gerät öffnen'; go.setAttribute('aria-label', r.name + ' öffnen'); go.addEventListener('click', e => e.stopPropagation());
        const status = el('span', 'status ' + (r.online ? 'online' : 'offline'), r.online ? 'Online' : 'Offline');
        const info = el('div', null, el('b', null, name), status, el('small', null, [r.site, r.os.replace(/^Microsoft /, '')].filter(Boolean).join(' · ')));
        const right = [scanState(r), el('span', 'vuln-count', el('b', null, N(c.total)), c.total === 1 ? ' CVE' : ' CVEs'), c.conditional > 0 && maybe(c.conditional), c.exploited > 0 && flame(c.exploited), c.total > 0 && worst(c), go, caret];
        const head = el('header', null, info, el('span', 'remote-spacer'), ...right.filter(Boolean));
        card.append(head);
        kept.set(r.id, { same, card });
        const dev = { id: r.id, name: r.name, site: r.siteId, siteName: r.site, of: r.customerId, ofName: r.customer, everywhere: data.everywhere };
        folding(card, head, caret, openDevices, r.id, async box => {
            const d = await get('Device', { id: r.id, ...query(), q: matchesDevice(r) ? '' : state.q.trim() });
            const programs = el('div');
            box.replaceChildren(el('p', 'vuln-device-line muted fine', [d.state?.scannedUtc ? `Zuletzt geprüft: ${stamp(d.state.scannedUtc)}` : d.state?.checkedUtc ? `Verglichen: ${stamp(d.state.checkedUtc)}, noch kein Scan am Gerät` : 'Noch nicht geprüft', many(d.programs.length, 'Programm', 'Programme'), many(c.total, 'CVE', 'CVEs')].join(' · ')), programs);
            const foot = window.bastionPaging.footerAfter(programs, 'vuln-programs', () => draw());
            const draw = () => programs.replaceChildren(...foot.slice(d.programs).map(p => program(p, dev)));
            draw();
        });
        return card;
    }
    /** Karte auf- und zuklappen, Inhalt erst beim Öffnen laden. */
    function folding(card, head, caret, set, id, fill) {
        const toggle = async () => {
            const on = card.classList.toggle('open');
            head.setAttribute('aria-expanded', on); caret.replaceChildren(icon(on ? I.up : I.down));
            if (!on) { set.delete(id); card.querySelector(':scope > .vuln-list')?.remove(); return; }
            set.add(id);
            const box = el('div', 'vuln-list', el('p', 'muted empty flat', 'Lade …')); card.append(box);
            try { await fill(box); } catch (e) { box.replaceChildren(el('p', 'muted empty flat', e.message)); }
        };
        head.tabIndex = 0; head.setAttribute('role', 'button'); head.setAttribute('aria-expanded', 'false');
        head.addEventListener('click', toggle);
        head.addEventListener('keydown', e => { if (e.target === head && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); toggle(); } });
        if (set.has(id)) toggle();
    }
    function softwareView() {
        const sorted = () => [...data.software].sort(Sorts[state.sort] || Sorts.severity);
        const t = table('vuln-software', ['Software', 'Versionen', 'Geräte', 'CVEs', 'Schweregrade', ''], sorted(), s => {
            const tr = el('tr', 'vuln-row', el('td', null, el('div', 'sw-name', s.group), el('div', 'muted fine', [s.publisher, s.kind !== 'installed' && Kinds[s.kind]].filter(Boolean).join(' · '))), el('td', 'mono fine vuln-versions', s.versions.slice(0, 3).join(', ') + (s.versions.length > 3 ? ' …' : '')), el('td', 'mid', N(s.devices)), el('td', 'mid', N(s.counts.total)), marks(s.counts),
                el('td', 'right', s.fix ? button('Beheben', '', I.shield, () => fixDialog(s.group, s.group)) : el('span', 'muted fine', s.kind === 'installed' ? 'Kein Update über Bastion' : '')));
            tr.addEventListener('click', () => softwareSide(s));
            return tr;
        }, 'Keine Software mit Schwachstellen.');
        return el('section', 'card', el('div', 'card-head', el('h2', null, `Software (${N(data.software.length)})`), sorter([['severity', 'Schweregrad'], ['devices', 'Anzahl Geräte'], ['cves', 'Anzahl CVEs'], ['name', 'Name']], () => t.set(sorted()))), t.box);
    }
    async function softwareSide(s) {
        const { d, body, foot } = side('software', s.group, ...badges(s.counts));
        body.append(el('p', 'muted', 'Lade …'));
        foot.hidden = !s.fix;
        if (s.fix) foot.append(button('Überall beheben', '', I.shield, () => { d.close(); fixDialog(s.group, s.group); }));
        try {
            const r = await get('Software', { group: s.group, kind: s.kind, customer: customer || state.customer, tags: state.tags, severity: state.severity, unfixed: state.unfixed });
            body.replaceChildren(el('h3', null, `Geräte (${N(r.devices.length)})`), table('vuln-side', ['Gerät', ...(customer ? [] : ['Kunde']), 'Version', 'CVEs', 'Schweregrade'], r.devices, x => {
                const name = el('td', 'host', link(`/devices/${x.id}?tab=vulnerabilities`, x.name)); if (x.path) name.append(el('div', 'muted fine vuln-path', x.path));
                return el('tr', null, name, ...(customer ? [] : [el('td', null, x.customer || 'Nicht zugeordnet')]), el('td', 'mono fine', x.version), el('td', 'mid', N(x.counts.total)), marks(x.counts));
            }, 'Keine Geräte.').box, el('h3', null, `Lücken (${N(r.cves.length)})`), cves(r.cves, { group: s.group, label: s.group }));
        } catch (e) { body.replaceChildren(el('p', 'muted', e.message)); }
    }

    // ---- Gerät ----
    const open = new Set();
    async function loadDevice(quiet) {
        try {
            const mine = ++round;
            const next = await get('Device', { id: device, unfixed: state.unfixed, q: state.q.trim(), severity: state.severity, kind: state.kind, update: state.update });
            if (mine !== round) return;
            data = next;
            const s = data.state, waiting = s?.requestedUtc || data.progress;
            const busy = notice(data.feeds, [s?.unsupported, s?.error].filter(Boolean));
            const p = data.progress;
            $('progress').hidden = !p;
            $('progress').replaceChildren(...(p ? bar(p.percent, p.step || 'Scan läuft', p.about) : []));
            $('state').textContent = p ? 'Scan läuft' : waiting ? data.online ? data.busy ? 'Wartet, bis ein anderer Scan fertig ist' : 'Scan startet gleich' : 'Scan vorgemerkt, startet beim nächsten Verbinden'
                : s?.scannedUtc ? `Letzter Scan: ${stamp(s.scannedUtc)}` : s?.checkedUtc ? `Verglichen: ${stamp(s.checkedUtc)}, noch kein Scan` : 'Noch nicht geprüft';
            planLine(waiting);
            const scan = $('scan'), stop = $('stop'); if (scan) { scan.hidden = !!waiting; stop.hidden = !s?.requestedUtc; }
            views.find(v => v.dataset.view === 'history').textContent = `Verlauf (${N(data.history)})`;
            views.find(v => v.dataset.view === 'hidden').textContent = `Ausgeblendet (${N(data.hidden)})`;
            if (!quiet || state.view === 'now') render();
            if (waiting && data.online || busy) again(waiting ? 2000 : 8000); else clearTimeout(timer);
        } catch (e) { if (!quiet) $('state').textContent = e.message; }
    }
    /** Wann der nächste Scan kommt und was er auslässt. */
    function planLine(waiting) {
        const p = data.plan, parts = [];
        if (!p.hours) parts.push('Kein Scan von selbst');
        else if (p.next && !waiting) parts.push(new Date(p.next) > new Date() ? `Nächster Scan: ${stamp(p.next)}` : data.online ? 'Nächster Scan: gleich' : 'Nächster Scan: sobald sich das Gerät meldet');
        parts.push(`${p.text} (${p.from})`);
        const line = $('plan'); line.hidden = false; line.replaceChildren(parts.join(' · '));
        const skip = data.skipped || [], rules = data.folders || [];
        if (skip.length) { const b = el('span', 'vuln-skipped', `${many(skip.length, 'Ordner', 'Ordner')} nicht durchsucht`); b.dataset.tip = skip.slice(0, 15).join('\n') + (skip.length > 15 ? `\nund ${skip.length - 15} weitere` : ''); b.tabIndex = 0; line.append(' · ', b); }
        const hide = rules.filter(f => !f.skip || !data.skipping);
        if (hide.length) { const b = el('span', 'vuln-skipped', `Funde aus ${many(hide.length, 'Ordner', 'Ordnern')} ausgeblendet`); b.dataset.tip = hide.slice(0, 15).map(f => f.path).join('\n'); b.tabIndex = 0; line.append(' · ', b); }
    }
    const filtered = () => !!(state.q.trim() || state.severity || state.kind || state.update);
    const deviceSort = { severity: (a, b) => heavier(a.counts, b.counts) || a.name.localeCompare(b.name, 'de'), cves: (a, b) => b.counts.total - a.counts.total || heavier(a.counts, b.counts), name: (a, b) => a.name.localeCompare(b.name, 'de', { numeric: true }) };
    async function renderDevice() {
        if (!data) return;
        const body = $('body');
        $('line').hidden = $('filters').hidden = state.view !== 'now';
        if (state.view === 'hidden') { try { body.replaceChildren(el('section', 'card', hiddenTable(await get('Hidden', { agent: device }), () => load()))); } catch (e) { failed(e); } return; }
        if (state.view === 'history') { try { historyView(await get('History', { id: device })); } catch (e) { failed(e); } return; }
        const check = el('input'); check.type = 'checkbox'; check.checked = state.unfixed; check.addEventListener('change', () => { state.unfixed = check.checked; save(); load(); });
        const on = filtered(), t = data.total, n = data.shown, of = (a, b) => on ? `${N(a)} von ${N(b)}` : N(b);
        // Ein Klick auf eine Zahl filtert danach, noch ein Klick hebt es wieder auf.
        const chip = (value, cls, label, count, all, mark) => { const b = el('button', 'badge sv ' + cls, mark, `${of(count, all)} ${label}`); b.type = 'button'; b.setAttribute('aria-pressed', state.severity === value); b.dataset.tip = state.severity === value ? 'Alle Schweregrade zeigen' : value === '9' ? 'Nur ausgenutzte zeigen' : value === '4' ? 'Nur kritische zeigen' : `Ab „${label}“ zeigen`; b.addEventListener('click', () => { state.severity = state.severity === value ? '' : value; $('severity').value = state.severity; save(); load(); }); return b; };
        const kids = [el('span', null, `${of(data.programs.length, data.all)} ${data.all === 1 ? 'Programm' : 'Programme'} · ${of(n.total, t.total)} ${t.total === 1 ? 'verschiedene CVE' : 'verschiedene CVEs'}`)];
        if (t.findings > t.total) { kids[0].dataset.tip = `${of(n.findings, t.findings)} Funde: Dieselbe CVE kann in mehreren Programmen stecken.`; kids[0].tabIndex = 0; }
        if (t.exploited > 0) kids.push(chip('9', 'x', 'Ausgenutzt', n.exploited, t.exploited, icon(I.flame)));
        if (t.conditional > 0) { const b = chip('8', 'b', 'Bedingt', n.conditional, t.conditional); if (state.severity !== '8') b.dataset.tip = 'Nur bedingte zeigen. Sie gelten nur zusammen mit etwas, das Bastion nicht feststellen kann, und zählen sonst nicht mit.'; kids.push(b); }
        for (const l of Levels) if (t[l[1]] > 0) kids.push(l[0] ? chip(String(l[0]), l[3], l[2], n[l[1]], t[l[1]]) : el('span', 'badge sv ' + l[3], `${of(n.none, t.none)} ${l[2]}`));
        kids.push(el('span', 'remote-spacer'));
        if (data.open > 0 || state.unfixed) kids.push(el('label', 'check', check, state.unfixed ? 'Auch ohne Korrektur der Distribution' : `Auch ohne Korrektur der Distribution (${N(data.open)})`));
        $('line').replaceChildren(...kids);
        $('reset').hidden = !on;
        const list = [...data.programs].sort(deviceSort[state.sort] || deviceSort.severity);
        if (!list.length) { body.replaceChildren(el('section', 'card', el('p', 'empty flat', data.all ? 'Nichts passt zum Filter.' : data.state?.checkedUtc ? 'Keine bekannten Schwachstellen gefunden.' : 'Noch keine Ergebnisse. Bastion vergleicht das Gerät, sobald seine Software-Liste und die Daten da sind.'))); return; }
        body.replaceChildren(...list.map(p => program(p, own)));
    }
    function program(p, dev) {
        const c = el('section', 'card vuln-card'), caret = el('span', 'vuln-caret', icon(I.down));
        const of = p.kind === 'os' ? 'Betriebssystem' : p.kind === 'package' ? 'Paket' : p.kind === 'portable' ? 'Ohne Installation' : p.kind === 'setup' ? 'Setup-Datei' : null;
        const sub = el('small', null, [p.kind === 'os' ? 'Version ' + p.version : p.version, p.publisher].filter(Boolean).join(' · '));
        if (p.path && (p.kind === 'portable' || p.kind === 'setup')) sub.append(el('span', 'vuln-path', p.path));
        const right = p.fix ? p.fix.can ? button(p.kind === 'os' ? 'Update installieren' : `Auf ${p.fix.version} aktualisieren`, '', I.update, () => fixDialog(p.group, p.name, dev)) : el('span', 'muted fine', `${p.fix.version} verfügbar`)
            : el('span', 'muted fine', p.kind === 'setup' ? 'Alte Datei löschen, wenn sie niemand mehr braucht' : 'Kein Update über Bastion');
        const head = el('header', null, el('div', null, el('b', null, p.name), of && el('span', 'badge outline', of), ' ', (() => { const k = checkOf(p), b = el('span', 'badge ' + k[1], k[0]); b.dataset.tip = k[2]; return b; })(), sub), el('span', 'remote-spacer'), ...badges(p.counts), right, caret);
        c.append(head);
        folding(c, head, caret, open, dev.id + p.kind + p.group + p.version + p.path, async box => {
            const list = await get('Program', { program: p.id, unfixed: state.unfixed, severity: state.severity, q: state.q.trim() });
            box.replaceChildren(cves(list, { program: p, group: p.group, label: p.name, device: dev }), el('p', 'vuln-hint muted fine', 'Zeile anklicken, um den Nachweis zu sehen.', ...places(p, dev)));
        });
        return c;
    }
    /** Weitere Fundorte und der Weg zum Ignorieren des Ordners. */
    function places(p, dev) {
        if (p.kind !== 'portable' && p.kind !== 'setup') return [];
        const out = [];
        if (p.places?.length) out.push(el('span', 'vuln-places', `Liegt auch in ${many(p.places.length, 'weiterem Ordner', 'weiteren Ordnern')}:`, ...p.places.slice(0, 20).map(x => el('span', 'vuln-path', x)), p.places.length > 20 && el('span', 'vuln-path', `und ${N(p.places.length - 20)} weitere`)));
        if (manage && p.path) out.push(el('span', 'vuln-ignore', button('Diesen Ordner ignorieren …', 'secondary', I.eye, () => rulesDialog('device', dev.id, parent(p.path)))));
        return out;
    }
    function historyView(rows) {
        const t = table('vuln-history', ['Schweregrad', 'Score', 'CVE', 'Programm', 'Version', 'Behoben durch', 'Gefunden am', 'Behoben am'], rows, h => el('tr', null, el('td', null, badge(h.severity)), el('td', 'mid', score(h.score)), el('td', null, nvd(h.id)), el('td', 'sw-name', h.name), el('td', 'mono fine', h.version),
            el('td', null, h.outcome === 'updated' ? `Update auf ${h.newVersion}` : 'Programm nicht mehr da'), el('td', 'nowrap', stamp(h.since)), el('td', 'nowrap', stamp(h.gone))), 'Noch nichts behoben. Hier steht künftig jede Lücke, die das Gerät einmal hatte.');
        $('body').replaceChildren(el('section', 'card', t.box));
    }

    // ---- Bedienung ----
    $('rules')?.addEventListener('click', () => rulesDialog(device ? 'device' : null, device));
    // Aus den Einstellungen: gleich mit dem Fenster öffnen.
    const jump = () => { if (location.hash === '#vorgaben' && $('rules')) { history.replaceState(null, '', location.pathname + location.search); rulesDialog(); } };
    window.addEventListener('hashchange', jump);
    jump();
    $('scan')?.addEventListener('click', async () => { if (!device) scanDialog(); else if (await window.bastionVulnScan('device', device)) load(); });
    $('stop')?.addEventListener('click', async e => {
        const b = e.currentTarget;
        if (!device && !await window.bastionConfirm('Laufende und vorgemerkte Scans in dieser Ansicht abbrechen? Die Ergebnisse der letzten fertigen Scans bleiben erhalten.', { title: 'Scans abbrechen', ok: 'Scans abbrechen', cancel: 'Weiter scannen' })) return;
        b.disabled = true;
        try { const r = await post('Cancel', device ? { device } : { customer: customer || state.customer || null, tags: state.tags }); window.bastionToast(r.message, r.ok ? 'ok' : 'info'); await load(); } catch (x) { failed(x); }
        b.disabled = false;
    });
    let typing = 0;
    if (device) {
        for (const name of ['q', 'severity', 'update', 'kind', 'sort']) {
            const c = $(name); c.value = state[name]; if (c.selectedIndex === -1) { c.selectedIndex = 0; state[name] = c.value; }
            c.addEventListener(name === 'q' ? 'input' : 'change', () => { state[name] = c.value; save(); clearTimeout(typing); if (name === 'sort') render(); else typing = setTimeout(load, name === 'q' ? 300 : 0); });
        }
        $('reset').addEventListener('click', () => { Object.assign(state, { q: '', severity: '', kind: '', update: '' }); for (const n of ['q', 'severity', 'kind', 'update']) $(n).value = ''; save(); load(); });
    }
    if (!device) {
        $('hidden').addEventListener('click', hiddenDialog);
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
