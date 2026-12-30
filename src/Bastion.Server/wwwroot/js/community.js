// Seite „Community“ (ab 0.111.0): entdecken, Übernommenes, von hier Geteiltes, Wünsche und Fehler. Die Fenster zum Teilen und Melden stehen in community-kit.js.
//   /community?kind=script     nur diese Art
//   /community?connect=1       öffnet „GitHub verbinden“
// Alles, was jemand anderes geschrieben hat, kommt über raw() auf die Seite.
(() => {
    'use strict';
    const root = document.querySelector('[data-cm]');
    if (!root) return;
    const { el, icon, iconButton, button, field, check, finds, finder, input } = window.bastionDom, K = window.bastionScripts, C = window.bastionCommunity, { raw, badge, when, withIcon, Icons, Dash } = K, { get, post, act, hits, read, quiet, Names, tags } = C;
    const $ = s => root.querySelector(s), tab = root.dataset.cm, asked = new URLSearchParams(location.search), search = $('[data-cm-q]'), filters = Object.fromEntries([...root.querySelectorAll('[data-cm-f]')].map(s => [s.dataset.cmF, s])), chipBox = $('[data-cm-chips]'), order = $('[data-cm-order]'), note = $('[data-cm-note]');
    const may = right => window.bastionMay('community.' + right), has = (value, values) => window.bastionPick.has(value, values), item = (...a) => window.bastionMenu.item(...a);
    const Thumb = 'M7 11v9H4v-9zM7 11l4-8a2.500 2.500 0 0 1 2.500 2.500V9H19a2 2 0 0 1 2 2.300l-1.200 7A2 2 0 0 1 17.800 20H7';
    const mark = (td, filter, sort) => { if (filter !== undefined) td.dataset.filter = filter; if (sort !== undefined) td.dataset.sort = sort; return td; };
    const tip = (n, text) => { if (text) n.dataset.tip = text; return n; };
    const cell = (...kids) => el('td', null, ...kids.some(k => k) ? kids : [el('span', 'muted', Dash)]);
    const Systems = { windows: 'Windows', linux: 'Linux', macos: 'macOS', opnsense: 'OPNsense', mikrotik: 'MikroTik', snmp: 'SNMP-Geräte' };
    const pairs = list => [...new Map(list.filter(([v]) => v)).entries()].sort((a, b) => bastionSay(String(a[1])).localeCompare(bastionSay(String(b[1])), bastionLang.numbers, { numeric: true }));
    function fill(key, entries) {
        const s = filters[key]; if (!s) return; const old = s.value || wanted[key] || ''; delete wanted[key];
        if ([...s.options].slice(1).map(o => o.value + o.text).join('\n') === entries.map(([v, t]) => v + t).join('\n')) return;
        s.replaceChildren(s.options[0], ...entries.map(([v, t]) => new Option(t, v))); s.value = old; s.dispatchEvent(new Event('change'));
    }
    const wanted = { kind: asked.get('kind') ?? '' };
    const menu = (tr, name, items, run) => tr.addEventListener('contextmenu', e => { if (e.shiftKey || e.target.closest('input')) return; e.preventDefault(); window.bastionMenu(e.clientX, e.clientY, name, items().filter(Boolean), run); });
    const dots = (name, items, run) => { const b = iconButton(Icons.dots, 'Weitere Aktionen', () => { const r = b.getBoundingClientRect(); window.bastionMenu(r.left, r.bottom, name, items().filter(Boolean), run); }); return b; };
    function chips(list) {
        const on = new Set(), all = list.map(([key, text, fits]) => {
            const n = el('span'), b = el('button', 'chip', text, ' ', n); b.type = 'button'; n.dataset.count = ''; b.setAttribute('aria-pressed', 'false');
            b.addEventListener('click', () => { if (on.has(key)) on.delete(key); else on.add(key); b.setAttribute('aria-pressed', on.has(key)); b.classList.toggle('active', on.has(key)); page.restart(); }); return { key, b, n, fits };
        });
        chipBox.append(...all.map(c => c.b));
        return { fits: r => all.every(c => !on.has(c.key) || c.fits(r)), count: rows => { for (const c of all) c.n.textContent = rows.filter(c.fits).length; } };
    }
    function table({ match, row, none, load, sorts, bulk, arrange }) {
        const key = 'community-' + tab, t = $('table.pm-table'), body = t.tBodies[0], foot = bastionPaging.footerAfter(t.closest('.table-scroll'), key, () => draw()); let rows = null;
        window.bastionSort.values(t, sorts.value, sorts.kinds);
        const restart = () => { foot.reset(); draw(); }, found = () => { const list = (rows ?? []).filter(match); return arrange ? arrange(list) : list; }, filter = bastionFilter.attach(t, { items: found, row, change: restart });
        function draw() {
            const list = foot.slice(filter.apply(found())); body.replaceChildren(...list.map(row));
            if (!list.length) { const td = el('td', 'empty-row', !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : none); td.colSpan = t.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
            bulk?.()?.sync();
        }
        async function reload(force) { const r = await load(); if (!r || !bastionFresh.same(key, r.all) && !force) return; rows = r.rows; r.after?.(); filter.refresh(); draw(); }
        search.addEventListener('input', restart); for (const s of [...Object.values(filters), order].filter(Boolean)) s.addEventListener('change', restart);
        draw(); return { draw, restart, reload, get rows() { return rows ?? []; } };
    }
    const kindCell = (kind, icons) => mark(el('td', null, badge('outline', Names[kind] ?? kind)), bastionSay(Names[kind] ?? kind));
    const version = n => n > 0 ? String(n) : '';
    const reload = () => page.reload(true);
    let page = null, kinds = [], sorts = [];

    // ---------- Eintrag ansehen und übernehmen ----------
    /** r = Zeile aus der Liste, version = frühere Fassung, file = Inhalt einer Datei statt eines Eintrags. */
    async function open(r, version, file) {
        const d = file ? await post('File', { text: file, check: true }, { json: true }) : await get('Entry', { source: r.source, key: r.key, version }); if (!d) return; if (!d.ok) { bastionToast(d.message, 'error', 9000); return; }
        const e = d.entry, own = d.imported && !d.imported.gone ? d.imported : null, old = version && version !== d.latest, f = quiet(K.dialog(e.name, 'lb-edit cm-entry')); f.head.translate = false;
        const votes = new Set(d.votes ?? []), over = check('Meine Änderungen daran ersetzen', false, () => ready()), text = el('div', 'lb-side', d.imported?.diff ? K.code('', { rows: d.imported.diff }) : K.code(e.text));
        const kv = list => el('dl', 'cm-facts', ...list.filter(([, v]) => v).flatMap(([k, v]) => [el('dt', null, k), el('dd', null, v instanceof Node ? v : raw('span', null, String(v)))]));
        const state = own ? own.same ? el('p', 'notice info-box', el('strong', null, 'Schon übernommen.'), ' ', el('span', null, 'Hier läuft genau dieser Inhalt.')) : el('p', 'notice info-box', el('strong', null, old ? 'Andere Fassung.' : 'Neue Fassung.'), ' ', el('span', null, 'Links siehst du, was sich gegenüber der Fassung bei dir ändert. Bis du sie übernimmst, läuft die alte weiter.'))
            : d.approved ? el('p', 'notice info-box', el('strong', null, 'Geprüft.'), ' ', el('span', null, `Der Betreiber der Community hat diese Fassung am ${when(d.approved, true)} angesehen. Nach dem Übernehmen ist sie trotzdem ausgeschaltet und ohne Ziel, Skripte sind bis zur Freigabe gesperrt.`))
            : el('p', 'notice warn-box', el('strong', null, 'Ungeprüft.'), ' ', el('span', null, 'Lies den ganzen Inhalt, bevor du ihn übernimmst. Danach ist er ausgeschaltet und ohne Ziel, Skripte sind bis zur Freigabe gesperrt.'));
        const works = (d.works ?? []).slice(0, 8), list = el('div', 'cm-versions', ...(d.versions ?? []).map(v => { const b = el('button', 'link-button', `Fassung ${v.number}`); b.type = 'button'; b.disabled = v.number === e.version; b.addEventListener('click', () => { f.d.close(); open(r, v.number); }); return el('div', null, b, ' ', el('small', 'muted', when(v.at, true)), v.news && raw('small', 'block', v.news)); }));
        const side = el('div', 'lb-side', el('div', 'lb-box', el('h3', null, 'Angaben'), kv([['Art', el('span', null, Names[e.kind])], ['Kategorie', d.category && raw('span', null, d.category)], ['Von', d.author], ['Hersteller', e.vendor], ['Systeme', e.systems.map(s => (Systems[s] ?? s)).join(', ')], ['Tags', e.tags.length && tags(e.tags)], ['Fassung', version_(e, d)], ['Für Bastion ab', e.bastion], ['Geändert', when(d.changed, true)]])),
            e.parts.length > 0 && el('div', 'lb-box', el('h3', null, 'Kommt mit'), el('ul', 'cm-parts', ...e.parts.map(p => el('li', null, badge('outline', Names[p.kind]), ' ', part(p, r, f))))),
            el('div', 'lb-box', el('h3', null, 'Darauf achten'), ...hits(e.hints, 'Nichts Auffälliges gefunden.'), el('small', 'muted', 'Das ist nur eine Lesehilfe und kein Schutz.')),
            d.versions?.length > 0 && el('div', 'lb-box', el('h3', null, 'Fassungen'), list),
            works.length > 0 && el('div', 'lb-box', el('h3', null, 'Läuft bei anderen'), ...works.map(w => el('div', null, raw('span', null, [w.system, w.bastion && 'Bastion ' + w.bastion].filter(Boolean).join(', ')), ' ', el('span', 'muted', `${w.count}×`)))));
        f.content.append(state, ...(e.newerBastion ? [el('p', 'notice warn-box', `Erstellt mit Bastion ${e.bastion}. Hier läuft eine ältere Version, manches könnte fehlen.`)] : []), ...(e.description ? [raw('p', 'cm-pre', e.description)] : []), ...(e.news ? [el('p', null, el('strong', null, 'Neu:'), ' ', raw('span', null, e.news))] : []), el('div', 'lb-rev', text, side));
        if (own?.adapted && !own.same) f.content.append(el('p', 'notice warn-box', el('strong', null, 'Du hast diesen Eintrag angepasst.'), ' ', el('span', null, 'Beim Übernehmen gehen deine Änderungen verloren. Zurück zur vorigen Fassung geht danach trotzdem.')), over);
        const vote = (kind, d_, on, off) => { const b = withIcon(d_, votes.has(kind) ? off : on, 'secondary small', async () => { let system; if (kind === 'works' && !votes.has(kind)) { system = await bastionPrompt('Auf welchem System läuft es bei dir? Deine Bastion-Version geht mit. Beides ist öffentlich.', { title: 'Läuft bei mir', ok: 'Absenden' }); if (system === null || system === undefined) return; }
            b.disabled = true; const a = await act('Vote', { issue: d.issue, kind, on: !votes.has(kind), system }); b.disabled = false; if (a.ok) { if (votes.has(kind)) votes.delete(kind); else votes.add(kind); b.lastChild.textContent = bastionSay(votes.has(kind) ? off : on); b.classList.toggle('on', votes.has(kind)); } }); b.classList.toggle('on', votes.has(kind)); return b; };
        if (d.issue > 0) {
            if (may('vote')) f.left(vote('up', Thumb, 'Gefällt mir', 'Gefällt mir nicht mehr'), vote('works', Icons.ok, 'Läuft bei mir', 'Läuft nicht mehr bei mir'), withIcon(Icons.flag, 'Melden', 'secondary small', () => report(d.issue)));
            const a = el('a', 'plain cm-link', 'Auf GitHub ansehen'); a.href = d.link; a.target = '_blank'; a.rel = 'noopener noreferrer'; f.left(a);
        }
        const allowed = !kinds.length || [e.kind, ...e.parts.map(p => p.kind)].every(k => kinds.find(x => x.key === k)?.allowed ?? true), ready = () => { f.ok.disabled = own?.adapted && !own.same && !over.input.checked; };
        f.cancel.textContent = 'Schließen'; f.ok.textContent = own ? old ? 'Diese Fassung übernehmen' : 'Neue Fassung übernehmen' : 'Übernehmen'; f.ok.hidden = !may('import') || !!own?.same || !allowed; ready();
        if (may('import') && !allowed) f.say('Zum Übernehmen fehlt dir das Recht, diese Art hier anzulegen.');
        f.ok.onclick = () => f.busy(async () => {
            const a = file ? await post('File', { text: file, check: false, overwrite: over.input.checked }, { json: true }) : await post('Import', { source: r.source, key: r.key, version, overwrite: over.input.checked }); if (!a.ok) { f.say(a.message); return; }
            f.d.close(); done(a); reload();
        });
    }
    /** Teil eines Pakets. Gibt es ihn auch einzeln, führt der Name dorthin. */
    function part(p, r, f) {
        const single = r && tab === 'find' && page.rows.find(x => x.id === p.id && x.source === r.source && x.kind !== 'bundle'); if (!single) return raw('span', null, p.name);
        const b = el('button', 'link-button', ''); b.type = 'button'; b.append(raw('span', null, p.name)); b.addEventListener('click', () => { f.d.close(); open(single); }); return b;
    }
    const version_ = (e, d) => e.version > 0 ? d.latest > e.version ? el('span', null, `${e.version}, die neueste ist ${d.latest}`) : String(e.version) : '';
    async function report(issue) {
        const text = await bastionPrompt('Was stimmt damit nicht? Die Meldung ist öffentlich auf GitHub. Danach sieht sich jemand den Eintrag an.', { title: 'Eintrag melden', ok: 'Melden' }); if (text) await act('Vote', { issue, kind: 'report', on: true, text });
    }
    /** Was nach dem Übernehmen noch zu tun ist. */
    function done(a) {
        const x = a.extra; if (!x.notes.length) { bastionToast(a.message, 'ok'); if (x.place) window.bastionToast('Du findest es auf seiner Seite.', 'info'); return; }
        const f = quiet(K.dialog('Übernommen', 'lb-m')); f.ok.hidden = !x.place; f.ok.textContent = 'Dort ansehen'; f.ok.onclick = () => { location.href = x.place; }; f.cancel.textContent = 'Schließen'; f.content.append(el('p', null, a.message), el('ul', 'cm-gone', ...x.notes.map(n => el('li', null, n))));
    }
    async function fromFile() {
        const i = el('input'); i.type = 'file'; i.accept = '.json,application/json'; i.addEventListener('change', async () => { const file = i.files[0]; if (!file) return; if (file.size > 3_000_000) { bastionToast('Die Datei ist zu groß.', 'error'); return; } await open(null, null, await file.text()); }); i.click();
    }

    // ---------- Teilen: Art und Eintrag wählen ----------
    async function choose() {
        if (!kinds.length) kinds = (await get('List'))?.kinds ?? [];
        const f = quiet(K.dialog('Was willst du teilen?', 'lb-m')), grid = el('div', 'cm-kinds', ...kinds.filter(k => k.shares).map(k => { const b = el('button', 'lb-pick', icon(k.icon), el('span', null, el('strong', null, k.key === 'bundle' ? 'Paket aus mehreren Teilen' : k.one))); b.type = 'button'; b.addEventListener('click', () => { f.d.close(); if (k.key === 'bundle') bundle(); else one(k); }); return b; }));
        f.content.append(grid, el('p', 'muted fine', 'Eigene Installationspakete, MIB-Dateien, Rollen und Zugangsdaten lassen sich nicht teilen.')); f.ok.hidden = true;
    }
    async function one(k) {
        const r = await get('Items', { kind: k.key }); if (!r) return; const f = quiet(K.dialog(`${bastionSay(k.one)} ${bastionSay('teilen')}`, 'lb-m')); f.ok.hidden = true;
        const grid = el('div', 'lb-picks', ...r.items.map(i => { const b = el('button', 'lb-pick', icon(k.icon), el('span', null, raw('strong', null, i.name), i.description && raw('small', 'muted', i.description))); b.type = 'button'; b.addEventListener('click', () => { f.d.close(); window.bastionShare(k.key, i.local, i.name, { done: reload }); }); return b; }));
        f.content.append(...(r.items.length ? [finder(grid).box, grid] : [el('p', 'muted', 'Davon gibt es hier noch nichts.')]));
    }
    async function bundle(share) {
        const chosen = new Map((share?.form?.items ?? []).map(i => [i, null])), f = quiet(K.dialog('Paket zusammenstellen', 'cm-share')), name = input(share?.name ?? '', { max: 120, placeholder: 'z. B. Grundausstattung für Praxen' }), list = el('div', 'cm-pick'), count = el('p', 'muted');
        const ready = () => { count.textContent = `${chosen.size} Teile gewählt. Was sie brauchen, kommt von selbst mit.`; f.ok.disabled = !chosen.size || !name.value.trim(); };
        f.content.append(field('Name des Pakets', name), list, count); name.addEventListener('input', ready); f.ok.textContent = 'Weiter'; ready();
        f.ok.onclick = () => { f.d.close(); window.bastionShare('bundle', share?.local ?? '', name.value, { form: { ...(share?.form ?? {}), name: name.value.trim(), items: [...chosen.keys()] }, done: reload }); };
        for (const k of kinds.filter(k => k.shares && k.key !== 'bundle')) {
            const r = await get('Items', { kind: k.key }); if (!f.d.isConnected) return; if (!r?.items.length) continue;
            const box = el('details', 'cm-group', el('summary', null, icon(k.icon), ' ', el('span', null, k.many), ' ', el('small', 'muted', String(r.items.length)))); for (const i of r.items) { const key = `${k.key}:${i.local}`, c = check('', chosen.has(key), on => { if (on) chosen.set(key, i.name); else chosen.delete(key); ready(); }); c.lastChild.replaceWith(raw('span', null, i.name)); box.append(c); } box.open = r.items.some(i => chosen.has(`${k.key}:${i.local}`)); list.append(box);
        }
    }

    // ---------- Entdecken ----------
    function find() {
        const sort = r => sorts.find(c => c.key === r.category)?.label ?? bastionSay('Ohne Kategorie'), Month = 30 * 86400000, state = r => r.newer ? 'Neue Fassung verfügbar' : r.imported ? 'Übernommen' : r.mine ? 'Von hier geteilt' : '';
        const chip = chips([['pinned', 'Empfohlen', r => r.pinned], ['approved', 'Geprüft', r => !!r.approved], ['bundle', 'Pakete', r => r.kind === 'bundle'], ['fresh', 'Neu', r => Date.now() - (r.created ?? 0) < Month], ['newer', 'Neue Fassung verfügbar', r => r.newer], ['open', 'Noch nicht übernommen', r => !r.imported], ['own', 'Eigene Sammlungen', r => !!r.from]]);
        const liked = r => r.up + r.works, items = r => [item('view', Icons.eye, r.newer ? 'Neue Fassung vergleichen' : 'Ansehen'), r.issue > 0 && may('vote') ? item('report', Icons.flag, 'Melden') : ''], run = r => k => k === 'report' ? report(r.issue) : open(r);
        page = table({
            match: r => chip.fits(r) && has(filters.kind.value, r.kind) && has(filters.category.value, r.category || 'none') && has(filters.vendor.value, r.vendor) && has(filters.system.value, r.systems) && (!search.value.trim() || finds([r.name, r.description, r.vendor, r.author, r.from, ...r.tags, bastionSay(Names[r.kind]), sort(r), ...r.systems.map(s => (Systems[s] ?? s))].join(' '), search.value)),
            arrange: list => [...list].sort((a, b) => b.pinned - a.pinned || (order.value === 'new' ? (b.changed ?? 0) - (a.changed ?? 0) : order.value === 'liked' ? liked(b) - liked(a) : 0)), none: 'Hier steht noch nichts. Teile selbst etwas, oder hol die Liste mit „Jetzt aktualisieren“.',
            sorts: { value: (r, k) => k === 'liked' ? liked(r) : r[k] ?? 0, kinds: { liked: 'number', version: 'number', changed: 'date' } },
            row(r) {
                const open_ = el('button', 'link-button', ''); open_.type = 'button'; open_.append(raw('span', null, r.name)); open_.addEventListener('click', () => open(r)); const kind = kinds.find(k => k.key === r.kind), s = state(r);
                const tr = el('tr', null, mark(el('td', 'host', el('div', 'lb-n', icon(kind?.icon ?? Icons.file), el('div', null, open_, ' ', r.pinned && badge('brand', 'Empfohlen'), r.approved && tip(badge('ok', 'Geprüft'), `${bastionSay('Geprüft am')} ${when(r.approved, true)}`), r.risky && tip(badge('warn', 'Auffällig'), r.risks.map(x => bastionSay(x)).join('\n')), r.reports > 0 && badge('warn', 'Gemeldet'), r.description && raw('small', null, r.description), r.parts > 0 && el('small', 'muted', `${r.parts} Teile kommen mit`)))), r.name), kindCell(r.kind), mark(cell(raw('span', r.category ? null : 'muted', sort(r))), sort(r)),
                    mark(cell(s && badge(r.newer ? 'info' : r.imported ? 'ok' : 'outline', s)), bastionSay(s)), mark(cell(r.vendor && raw('span', null, r.vendor)), r.vendor), mark(cell(r.systems.length > 0 && tags(r.systems.map(x => bastionSay(Systems[x] ?? x)))), r.systems.map(x => Systems[x] ?? x).join('\n')), mark(cell(r.tags.length > 0 && tags(r.tags)), r.tags.join('\n')),
                    mark(cell(raw('span', null, r.from || r.author)), r.from || r.author), mark(cell(liked(r) > 0 && el('span', 'cm-likes', icon(Thumb), String(r.up), r.works > 0 && el('small', 'muted', `läuft bei ${r.works}`))), String(liked(r)), liked(r)), mark(cell(version(r.version)), version(r.version), r.version), mark(cell(when(r.changed, true)), when(r.changed, true), r.changed ?? 0),
                    el('td', 'asg-actions', withIcon(Icons.eye, r.newer ? 'Vergleichen' : 'Ansehen', 'secondary small', () => open(r)), dots(r.name, () => items(r), run(r))));
                tr.sortItem = r; tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) open(r); }); menu(tr, r.name, () => items(r), run(r)); return tr;
            },
            load: async () => {
                const r = await get('List'); if (!r) return null;
                return { all: r, rows: r.entries.sort((a, b) => a.name.localeCompare(b.name, bastionLang.numbers)), after() {
                    kinds = r.kinds; sorts = r.categories; chip.count(r.entries); fill('category', pairs(r.entries.map(e => [e.category || 'none', sort(e)]))); fill('kind', pairs(r.entries.map(e => [e.kind, r.kinds.find(k => k.key === e.kind).many]).concat(wanted.kind ? [[wanted.kind, r.kinds.find(k => k.key === wanted.kind)?.many ?? wanted.kind]] : []))); fill('vendor', pairs(r.entries.map(e => [e.vendor, e.vendor]))); fill('system', pairs(r.entries.flatMap(e => e.systems.map(s => [s, (Systems[s] ?? s)]))));
                    checked(r.sources); announce(r.notice);
                } };
            },
        });
    }
    /** Nur Text, nie HTML. Weggeklickt bleibt sie weg, bis eine neue kommt. */
    function announce(n) {
        const box = $('[data-cm-notice]'), id = n && `${n.at}|${n.text}`; let seen = ''; try { seen = localStorage.getItem('bastion.community.notice') ?? ''; } catch { /* geht auch ohne */ }
        box.hidden = !n || seen === id; if (box.hidden) return;
        box.replaceChildren(raw('p', 'cm-pre', n.text), iconButton('M6 6l12 12M18 6L6 18', 'Schließen', () => { box.hidden = true; try { localStorage.setItem('bastion.community.notice', id); } catch { /* geht auch ohne */ } }));
    }
    function checked(sources) {
        const bad = sources.find(s => s.error), last = Math.min(...sources.map(s => s.checked ?? 0)); note.hidden = false; note.classList.toggle('av-error', !!bad); note.translate = false;
        note.textContent = bad ? `${bad.name}: ${bastionSay(bad.error)}` : last ? `${bastionSay('Liste geholt am')} ${when(last)}` : bastionSay('Die Liste wurde noch nie geholt.');
        if (!last && !bad && !checked.done) { checked.done = true; refresh(); }
    }
    async function refresh(b) { if (b) b.disabled = true; note.hidden = false; note.textContent = bastionSay('Die Liste wird geholt …'); const r = await post('Refresh'); if (b) b.disabled = false; if (b || !r.ok) bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? undefined : 9000); reload(); }

    // ---------- Übernommen ----------
    function mine() {
        const state = r => r.gone ? 'Hier gelöscht' : r.newer ? 'Neue Fassung verfügbar' : r.adapted ? 'Angepasst' : r.removed ? 'Dort entfernt' : 'Aktuell', tone = { 'Neue Fassung verfügbar': 'info', Aktuell: 'ok', 'Dort entfernt': 'warn' };
        const chip = chips([['newer', 'Neue Fassung verfügbar', r => r.newer], ['adapted', 'Angepasst', r => r.adapted], ['back', 'Zurück möglich', r => r.back]]);
        const bulk = bastionBulk($('table.pm-table'), { need: 'community.import', take: true, one: 'Verbindung', many: 'Verbindungen', text: 'Der Eintrag selbst bleibt hier. Neue Fassungen zeigt Bastion dafür nicht mehr an.', remove: r => post('Forget', { ids: r.id }), done: reload });
        const show = r => open({ source: r.source, key: r.key });
        const items = r => [(r.place && !r.gone ? item('open', Icons.open, 'Öffnen') : '') + (r.source && !r.removed ? item('view', Icons.eye, r.newer ? 'Neue Fassung vergleichen' : 'In der Community ansehen') : ''), may('import') && r.back ? item('back', Icons.hist, r.backTo > 0 ? `Zurück zu Fassung ${r.backTo}` : 'Zurück zur vorigen Fassung') : '', may('import') ? item('forget', Icons.bin, 'Verbindung lösen', '', 'danger') : ''];
        const run = r => async k => {
            if (k === 'open') location.href = r.place; else if (k === 'view') show(r);
            else if (k === 'back' && await bastionConfirm(r.adapted ? 'Der Stand davor kommt zurück. Was du seitdem geändert hast, geht dabei verloren.' : 'Der Stand davor kommt zurück. Mit demselben Menüpunkt kommst du wieder hierher.', { title: `„${r.name}“ zurücksetzen?`, ok: 'Zurück' })) { const a = await act('Back', { id: r.id }); if (a.ok && a.extra.notes.length) done(a); reload(); }
            else if (k === 'forget' && await bastionConfirm('Der Eintrag selbst bleibt hier. Neue Fassungen zeigt Bastion dafür nicht mehr an.', { title: `Verbindung von „${r.name}“ lösen?`, ok: 'Lösen', danger: true })) { await act('Forget', { ids: r.id }); reload(); }
        };
        page = table({
            match: r => chip.fits(r) && has(filters.kind.value, r.kind) && (!search.value.trim() || finds([r.name, r.from, bastionSay(Names[r.kind])].join(' '), search.value)), none: 'Du hast noch nichts übernommen.', bulk: () => bulk, sorts: { value: (r, k) => r[k] ?? 0, kinds: { version: 'number', at: 'date' } },
            row(r) {
                const name = r.place && !r.gone ? raw('a', 'plain', r.name) : raw('strong', null, r.name); if (r.place && !r.gone) name.href = r.place; const s = state(r);
                const tr = el('tr', null, bulk.cell(may('import') ? r.id : null, r.name, r), mark(el('td', 'host', name, ...r.parts.map(p => { const a = raw(p.place ? 'a' : 'span', p.place ? 'plain' : null, p.name); if (p.place) a.href = p.place; return el('small', 'muted block', el('span', null, Names[p.kind]), ' ', a); })), r.name), kindCell(r.kind), mark(cell(badge(tone[s] ?? 'outline', s)), bastionSay(s)),
                    mark(cell(r.from ? raw('span', null, r.from) : el('span', null, r.source ? 'Entfernte Sammlung' : 'Datei')), r.from || bastionSay('Datei')), mark(cell(version(r.version) && el('span', null, version(r.version), r.newer && r.latest > r.version && el('small', 'muted', ` → ${r.latest}`))), version(r.version), r.version), mark(cell(when(r.at), raw('small', 'muted block', r.by)), when(r.at, true), r.at),
                    el('td', 'asg-actions', r.newer && withIcon(Icons.eye, 'Vergleichen', 'secondary small', () => show(r)), dots(r.name, () => items(r), run(r)))); menu(tr, r.name, () => items(r), run(r)); return tr;
            },
            load: async () => { const r = await get('Mine'); return r && { all: r, rows: r.imports, after() { chip.count(r.imports); fill('kind', pairs(r.imports.map(e => [e.kind, Names[e.kind]]))); } }; },
        });
    }

    // ---------- Von hier geteilt ----------
    function shared() {
        const States = { sent: ['info', 'Wird geprüft'], published: ['ok', 'Veröffentlicht'], refused: ['bad', 'Abgelehnt'], withdrawn: ['', 'Zurückgezogen'] };
        const Text = 'Es verschwindet aus der Community und wird auf GitHub gelöscht. Darf dein GitHub-Konto dort nichts löschen, wird es geschlossen. Wer es schon übernommen hat, behält es.', live = r => r.may && r.state !== 'withdrawn';
        // Löschen entfernt nur die Zeile hier. Was noch geprüft wird oder veröffentlicht ist, erst zurückziehen.
        const Forget = 'Der Eintrag verschwindet nur aus dieser Liste. Deine Vorlage in Bastion bleibt, und wer es übernommen hat, behält es.', over = r => r.state === 'withdrawn' || r.state === 'refused';
        const many = (title, ok, text, handler) => async rows => { if (await bastionConfirm(text, { title: `${rows.length === 1 ? `„${rows[0].name}“` : `${rows.length} Einträge`} ${title}?`, ok, danger: true })) { await act(handler, { ids: rows.map(r => r.id).join(',') }); reload(); } };
        const forget = many('aus der Liste löschen', 'Löschen', Forget, 'ForgetShare'), withdraw = many('zurückziehen', 'Zurückziehen', Text, 'Withdraw');
        const chip = chips(Object.entries(States).map(([k, [, text]]) => [k, text, r => r.state === k]));
        const bulk = bastionBulk($('table.pm-table'), { one: 'Eintrag', many: 'Einträge', done: reload, actions: [
            { label: 'Zurückziehen', need: 'community.share', when: rows => rows.every(live), run: withdraw }, { label: 'Löschen', need: 'community.share', when: rows => rows.every(over), run: forget }] });
        const again = r => r.kind === 'bundle' ? (get('List').then(l => { kinds = l?.kinds ?? []; bundle(r); })) : window.bastionShare(r.kind, r.local, r.name, { form: r.form, done: reload });
        const items = r => [(may('share') && r.may && !r.gone ? item('again', Icons.share, r.state === 'withdrawn' ? 'Noch einmal teilen …' : 'Neue Fassung teilen …') : '') + (r.link ? item('github', Icons.open, 'Auf GitHub ansehen') : ''), may('share') ? (live(r) ? item('withdraw', Icons.undo ?? Icons.bin, 'Zurückziehen', '', 'danger') : '') + (over(r) ? item('forget', Icons.bin, 'Löschen', '', 'danger') : '') : ''];
        const run = r => async k => { if (k === 'again') again(r); else if (k === 'github') window.open(r.link, '_blank', 'noopener'); else if (k === 'withdraw') withdraw([r]); else if (k === 'forget') forget([r]); };
        page = table({
            match: r => chip.fits(r) && has(filters.kind.value, r.kind) && (!search.value.trim() || finds([r.name, r.login, bastionSay(Names[r.kind])].join(' '), search.value)), none: 'Du hast noch nichts geteilt.', bulk: () => bulk, sorts: { value: (r, k) => k === 'liked' ? r.up + r.works : r[k] ?? 0, kinds: { version: 'number', liked: 'number', at: 'date' } },
            row(r) {
                const tr = el('tr', null, bulk.cell(may('share') && (live(r) || over(r)) ? r.id : null, r.name, r), mark(el('td', 'host', raw('strong', null, r.name), r.gone && el('small', 'muted block', 'Hier gelöscht')), r.name), kindCell(r.kind), mark(cell(badge(...States[r.state]), r.reports > 0 && badge('warn', `${r.reports}× gemeldet`), r.note && el('small', r.state === 'refused' ? 'av-error block' : 'muted block', r.note)), bastionSay(States[r.state][1])),
                    mark(cell(raw('span', null, r.login), !r.may && el('small', 'muted block', 'Ändern geht nur mit diesem Konto.')), r.login), mark(cell(version(r.version)), version(r.version), r.version), mark(cell(r.up + r.works > 0 && el('span', 'cm-likes', icon(Thumb), String(r.up), r.works > 0 && el('small', 'muted', `läuft bei ${r.works}`))), String(r.up + r.works), r.up + r.works), mark(cell(when(r.at), raw('small', 'muted block', r.by)), when(r.at, true), r.at), el('td', 'asg-actions', dots(r.name, () => items(r), run(r))));
                menu(tr, r.name, () => items(r), run(r)); return tr;
            },
            load: async () => { const r = await get('Shared'); return r && { all: r, rows: r.shares, after() { chip.count(r.shares); fill('kind', pairs(r.shares.map(e => [e.kind, Names[e.kind]]))); } }; },
        });
    }

    // ---------- Wünsche und Fehler ----------
    function wishes() {
        const States = { open: ['outline', 'Offen'], planned: ['info', 'Geplant'], done: ['ok', 'Fertig'], refused: ['bad', 'Abgelehnt'], closed: ['outline', 'Geschlossen'] }, Kinds = { wish: ['outline', 'Wunsch'], bug: ['warn', 'Fehler'] };
        const chip = chips([['wish', 'Wünsche', r => r.kind === 'wish'], ['bug', 'Fehler', r => r.kind === 'bug'], ['open', 'Offen', r => r.state === 'open'], ['planned', 'Geplant', r => r.state === 'planned'], ['done', 'Fertig', r => r.state === 'done'], ['mine', 'Von hier', r => r.mine], ['news', 'Neue Antwort', r => r.unread > 0]]);
        const count = n => { const b = document.querySelector('[data-community-count]'); if (b) { b.hidden = !n; b.textContent = n > 99 ? '99+' : n; } };
        async function up(r) { const a = await act('Vote', { issue: r.issue, kind: 'up', on: !r.voted }); if (a.ok) reload(); }
        const Turns = { open: 'Wieder offen', planned: 'Als geplant markiert', done: 'Als erledigt markiert', refused: 'Abgelehnt', closed: 'Geschlossen' };
        /** Verlauf wie in einem Chat: Beschreibung, Antworten und jede Änderung des Stands. Alles darin ist fremder Text. */
        async function show(r) {
            const f = quiet(K.dialog(r.title, 'cm-talk')), log = el('div', 'cm-talk-log', el('p', 'muted', 'Wird geladen …')), state = el('span'), hint = el('div'); f.head.translate = false; log.setAttribute('role', 'log'); log.tabIndex = 0;
            f.content.append(el('div', 'cm-talk-top', badge(...Kinds[r.kind]), ' ', state, raw('span', 'muted fine', [r.system, r.bastion && 'Bastion ' + r.bastion].filter(Boolean).join(' · '))), log);
            state.append(badge(...States[r.state])); f.cancel.textContent = 'Schließen'; f.ok.textContent = 'Auf GitHub ansehen'; f.ok.classList.add('secondary'); f.ok.onclick = () => window.open(r.link, '_blank', 'noopener');
            if (may('vote') && r.state !== 'refused' && r.state !== 'closed') f.left(withIcon(Thumb, r.voted ? 'Daumen hoch zurücknehmen' : 'Daumen hoch', 'secondary', () => { f.d.close(); up(r); }));
            const said = (l, first) => el('div', 'cm-say' + (l.mine ? ' mine' : l.team ? ' team' : '') + (l.fresh ? ' fresh' : ''), el('div', 'cm-say-head', raw('strong', null, l.author || '?'), l.team ? badge('info', 'Bastion-Team') : null, l.fresh ? badge('ok', 'Neu') : null, raw('span', 'muted fine', when(l.at))), raw('div', 'cm-pre', l.text || (first ? '–' : '')));
            const turn = l => el('div', 'cm-turn' + (l.fresh ? ' fresh' : ''), badge(States[l.state][0], Turns[l.state]), ' ', raw('span', 'muted fine', when(l.at)), l.fresh ? ' ' : null, l.fresh ? badge('ok', 'Neu') : null);
            let seen = '';
            async function load(jump) {
                const t = await fetch(C.url('Talk', { issue: r.issue })).then(x => x.json()).catch(() => ({ ok: false, message: 'Der Server ist nicht erreichbar.' })); if (!f.d.isConnected) return;
                if (!t.ok) { if (!seen) log.replaceChildren(raw('p', 'cm-pre', r.text), el('p', 'muted', t.message)); return; }
                count(t.unread); if (jump) reload();
                const now = JSON.stringify([t.state, t.lines.length, t.lines.at(-1)?.at]); if (now === seen) return; const was = seen; seen = now;
                state.replaceChildren(badge(...States[t.state]));
                log.replaceChildren(...[said({ author: t.author, text: t.text, at: t.created }, true), ...t.lines.map(l => l.state ? turn(l) : said(l)), t.lines.length ? null : el('p', 'muted cm-turn', 'Noch keine Antwort.'), t.problem ? el('p', 'muted cm-turn', t.problem) : null].filter(Boolean));
                if (was || !t.lines.some(l => l.fresh)) log.scrollTop = log.scrollHeight; else log.querySelector('.fresh').scrollIntoView({ block: 'nearest' });
            }
            if (may('wish')) {
                const text = input('', { lines: 3, max: 4000, placeholder: 'Antworten …' }), found = el('div'), who = el('span', 'muted fine'), fine = check('Die gefundenen Stellen dürfen öffentlich werden.', false, () => ready()); let now = null, timer = 0;
                const send = button('Antworten', '', () => f.busy(async () => { const a = await post('Reply', { issue: r.issue, text: text.value, fine: fine.input.checked }); if (!a.ok) { f.say(a.message); return; } f.say(''); text.value = ''; now = null; found.replaceChildren(); ready(); bastionToast(a.message, 'ok'); await load(true); }));
                const ready = () => { send.disabled = text.value.trim().length < 2 || !now?.account || now.account.problem || now.hints.some(h => h.block) || now.hints.length > 0 && !fine.input.checked; };
                const look = async () => {
                    const a = await post('CheckWish', { title: '', text: text.value }); if (!f.d.isConnected) return; if (!a.ok) { f.say(a.message); return; } now = a.extra;
                    found.replaceChildren(...C.hits(now.hints), ...(now.hints.length && !now.hints.some(h => h.block) ? [fine] : []));
                    who.replaceChildren(...(!now.account ? ['Zum Antworten brauchst du ein GitHub-Konto. Verbinden kannst du es unten auf der Seite „Community“.'] : now.account.problem ? ['Die Verbindung zu GitHub ist abgelaufen. Bitte neu verbinden.'] : [el('span', null, 'Das ist öffentlich. Du schreibst als'), ' ', raw('strong', null, now.account.login)])); ready();
                };
                text.setAttribute('aria-label', 'Antwort'); text.addEventListener('input', () => { clearTimeout(timer); now = null; ready(); timer = setTimeout(look, 400); }); ready(); hint.className = 'cm-talk-reply'; hint.append(who, el('div', 'field', text), found, el('div', 'cm-talk-send', send)); f.content.append(hint); look();
            }
            await load(true); const beat = bastionFresh.every(() => f.d.isConnected ? load(false) : beat.stop(), { seconds: 60, always: true });
        }
        const items = r => [item('view', Icons.eye, 'Ansehen und antworten') + (may('vote') ? item('up', Thumb, r.voted ? 'Daumen hoch zurücknehmen' : 'Daumen hoch') : '') + item('github', Icons.open, 'Auf GitHub ansehen')], run = r => k => k === 'view' ? show(r) : k === 'up' ? up(r) : window.open(r.link, '_blank', 'noopener');
        page = table({
            match: r => chip.fits(r) && (!search.value.trim() || finds([r.title, r.text, r.author].join(' '), search.value)), none: 'Noch hat niemand etwas gemeldet.', sorts: { value: (r, k) => k === 'liked' ? r.up : r[k] ?? 0, kinds: { liked: 'number', answers: 'number', created: 'date' } },
            row(r) {
                const b = el('button', 'link-button', ''); b.type = 'button'; b.append(raw('span', null, r.title)); b.addEventListener('click', () => show(r)); const news = r.unread ? badge('ok', 'Neue Antwort') : null; const thumb = el('button', 'cm-thumb' + (r.voted ? ' on' : ''), icon(Thumb), ' ', String(r.up)); thumb.type = 'button'; thumb.disabled = !may('vote'); thumb.dataset.tip = r.voted ? 'Daumen hoch zurücknehmen' : 'Daumen hoch'; thumb.setAttribute('aria-pressed', r.voted); thumb.addEventListener('click', () => up(r));
                const tr = el('tr', null, mark(el('td', 'host', b, news && ' ', news, r.text && raw('small', 'muted block cm-short', r.text)), r.title), mark(cell(badge(...Kinds[r.kind])), bastionSay(Kinds[r.kind][1])), mark(cell(badge(...States[r.state])), bastionSay(States[r.state][1])), mark(cell(r.answers == null ? null : raw('span', r.answers ? null : 'muted', String(r.answers))), String(r.answers ?? ''), r.answers ?? 0), mark(el('td', null, thumb), String(r.up), r.up), mark(cell(raw('span', null, r.author)), r.author), mark(cell(when(r.created, true)), when(r.created, true), r.created ?? 0), el('td', 'asg-actions', dots(r.title, () => items(r), run(r))));
                tr.dataset.rowDetails = ''; tr.addEventListener('click', e => { if (!e.target.closest('a, button, input, label')) show(r); }); menu(tr, r.title, () => items(r), run(r)); return tr;
            },
            load: async () => { const r = await get('Wishes'); return r && { all: r, rows: r.wishes.sort((a, b) => (b.unread > 0) - (a.unread > 0) || b.up - a.up), after() { chip.count(r.wishes); count(r.wishes.reduce((n, w) => n + w.unread, 0)); } }; },
        });
    }

    // ---------- GitHub-Konto ----------
    async function account() {
        const foot = $('[data-cm-account]'), a = await get('Account'); if (!a) return; const parts = [];
        const redo = x => x.problem ? el('span', 'av-error', 'Die Verbindung zu GitHub ist abgelaufen. Bitte neu verbinden.') : null;
        if (a.own) parts.push(el('span', null, el('span', null, 'Dein GitHub-Konto:'), ' ', raw('strong', null, a.own.login)), redo(a.own), button('Trennen', 'link-button', async () => { if (await bastionConfirm('Bastion löscht die gespeicherten Zugangsdaten. Deine geteilten Einträge bleiben in der Community, ändern kannst du sie erst wieder, wenn du dasselbe Konto verbindest.', { title: 'GitHub-Konto trennen?', ok: 'Trennen', danger: true })) { await act('Disconnect'); account(); } }));
        else parts.push(a.global ? el('span', null, el('span', null, 'GitHub-Konto dieses Bastion:'), ' ', raw('strong', null, a.global.login)) : el('span', null, 'Es ist kein GitHub-Konto verbunden. Suchen und übernehmen geht auch ohne.'), a.global && redo(a.global));
        if (a.possible && a.mayOwn && (!a.own || a.own.problem)) parts.push(button('Eigenes GitHub-Konto verbinden', 'link-button', () => C.connect('/community', account)));
        if (a.mayGlobal) { const l = el('a', 'plain', 'Einstellungen'); l.href = '/settings/community'; parts.push(l); }
        foot.replaceChildren(...parts.filter(Boolean).flatMap((p, i) => i ? [' · ', p] : [p]));
        if (asked.get('connect') && a.possible && a.mayOwn && !a.own) { asked.delete('connect'); C.connect('/community', account); }
    }

    ({ find, mine, shared, wishes })[tab](); reload(); account(); bastionFresh.every(() => page.reload(), { seconds: 30 });
    const on = (name, run) => document.querySelector(`[data-cm-act="${name}"]`)?.addEventListener('click', e => run(e.currentTarget));
    on('share', choose); on('file', fromFile); on('refresh', refresh); on('wish', async () => C.wish(tab === 'wishes' ? page.rows : (await get('Wishes'))?.wishes, reload));
})();
