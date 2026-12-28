// Bausteine für „Active Directory“, „Entra Connect“ und die Karte „Gruppenrichtlinien“ (ab 0.103.0).
//   const kit = bastionAdKit('/devices/…')   Zellen, Tabellen, Baum, Auffälligkeiten und Fenster, dazu alles aus bastionPatchKit
(() => {
    'use strict';
    const { el, icon, button, iconButton, call } = window.bastionDom, { item } = window.bastionMenu;
    const I = {
        dom: 'M12 3l9 16H3zM12 9v5M9 19v-3h6v3', ou: 'M3 6h6l2 2h10v11H3zM8 12h8M8 15h5', dir: 'M3 6h6l2 2h10v11H3z', user: 'M12 4a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM4 20c.8-4 4-6 8-6s7.2 2 8 6',
        group: 'M9 5a3.5 3.5 0 1 0 0 7 3.5 3.5 0 0 0 0-7zM2.5 19c.6-3.5 3-5 6.5-5s5.9 1.5 6.5 5M16 5.5a3 3 0 0 1 0 6M18 14.5c2 .6 3.2 2 3.5 4.5', pc: 'M3 5h18v11H3zM9 20h6M12 16v4', mail: 'M3 6h18v12H3zM3 7l9 7 9-7',
        star: 'M12 4l2.5 5 5.5.8-4 3.9.9 5.5-4.9-2.6-4.9 2.6.9-5.5-4-3.9 5.5-.8z', key: 'M15 4a5 5 0 1 0-4.6 7L4 17.5V20h3l1-2h2l1-2 1.5-1.5A5 5 0 0 0 15 4zM16 8h.01', open: 'M8 11V8a4 4 0 0 1 7.5-2M6 11h12v9H6z', lock: 'M8 11V8a4 4 0 0 1 8 0v3M6 11h12v9H6z',
        right: 'M9 6l6 6-6 6', down: 'M6 9l6 6 6-6', move: 'M4 7h7M4 12h7M4 17h7M14 12h7M18 8l4 4-4 4', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', pen: 'M4 20l1-4L16 5l3 3L8 19zM14 7l3 3', off: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM6 6l12 12', on: 'M12 4v8M7 7a7 7 0 1 0 10 0',
        check: 'M5 12l5 5 9-10', sync: 'M4 12a8 8 0 0 1 14-5l2 2M20 4v5h-5M20 12a8 8 0 0 1-14 5l-2-2M4 20v-5h5', again: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', cloud: 'M7 18a4.5 4.5 0 0 1-.5-9A6 6 0 0 1 18 9.5a4.3 4.3 0 0 1-.5 8.5z', srv: 'M4 4h16v6H4zM4 14h16v6H4zM8 7h.01M8 17h.01',
        doc: 'M6 3h9l4 4v14H6zM14 3v5h5M9 13h6M9 17h6', exit: 'M14 4H5v16h9M10 12h11M17 8l4 4-4 4', eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z', info: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 11v5M12 8h.01', warn: 'M12 4l9 16H3zM12 10v4M12 17h.01',
        plus: 'M12 5v14M5 12h14', bin: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', x: 'M6 6l12 12M18 6L6 18', set: 'M4 7h10M18 7h2M4 17h2M10 17h10M14 5v4M6 15v4', dots: 'M5 12h.01M12 12h.01M19 12h.01', back: 'M9 7L4 12l5 5M4 12h11a5 5 0 0 1 0 10h-1', go: 'M5 12h14M13 6l6 6-6 6', tab: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5',
        search: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5', get: 'M12 4v11M7 11l5 5 5-5M5 20h14',
    };
    const Tones = { bad: 'warn', warn: 'warn', info: 'info' }, Dash = '—';

    window.bastionAdKit = Page => {
        const base = window.bastionPatchKit(Page), { raw } = base;
        const badge = m => el('span', 'badge ' + (m.tone || 'outline'), m.text);
        const has = (row, key) => row.marks?.some(m => m.key === key);
        /** Symbol eines Objekts. Der kleine Pfeil heißt deaktiviert, das Schloss gesperrt, beides wie bei Microsoft. */
        const sign = (kind, row = {}) => {
            const s = el('span', 'ad-oi ' + kind, icon(I[{ domain: 'dom', msa: 'key', foreign: 'user' }[kind] ?? kind] ?? I.doc));
            if (has(row, 'locked')) s.append(el('i', 'l', icon(I.lock))); else if (has(row, 'off')) { s.classList.add('dis'); s.append(el('i', null, '↓')); }
            return s;
        };
        const name = (kind, title, sub, { row, href, say } = {}) => el(href ? 'a' : 'span', 'ad-nm', sign(kind, row), el('span', null, say ? el('strong', null, title) : raw('strong', 'sw-name', title), sub && (say ? el('small', 'muted', sub) : raw('small', 'muted', sub))));
        const link = (href, text) => base.link(href, text, 'link');
        const when = iso => iso ? base.when(iso) : '';
        const dash = v => v === null || v === undefined || v === '' ? Dash : v;
        const facts = list => el('dl', 'ad-kv', ...list.filter(f => f && f[1] !== null && f[1] !== undefined && f[1] !== '').map(([k, ...v]) => el('div', null, el('dt', null, k), el('dd', null, ...v))));
        const card = (title, text, body, ...tools) => el('section', 'card ad-card', el('header', null, el('div', null, el('h2', null, title), text && el('p', 'muted', text)), el('span', 'remote-spacer'), ...tools), ...[body].flat());
        const notice = (tone, title, ...text) => el('div', `notice ${tone}-box ad-note`, title && el('strong', null, title), title && text.length ? ' ' : null, ...text);
        const act = (sign, text, cls, click) => { const b = button('', cls, click); b.append(icon(I[sign]), el('span', null, text)); return b; };
        /** Leere Seite mit einem Satz dazu, was los ist. */
        const blank = (sign, title, text, ...kids) => el('section', 'card ad-empty', el('span', null, icon(I[sign])), el('h2', null, title), text && el('p', 'muted', text), ...kids);
        /** Schalter in einer Zeile, in der jeder Klick zählt. */
        const swatch = (title, hint, on, change) => {
            const i = el('input'), l = el('label', 'limit-row ad-sw', el('span', null, el('strong', null, title), hint && el('span', 'muted fine', hint)), el('span', 'asg-switch', i, el('span', 'asg-switch-track')));
            i.type = 'checkbox'; i.checked = !!on; i.setAttribute('role', 'switch'); i.name = title; if (change) i.addEventListener('change', () => change(i.checked));
            l.input = i; l.hint = l.querySelector('.fine'); return l;
        };

        // ---- Auffälligkeiten ----
        /** go(ziel) öffnet, worum es geht. help sind die Schritte einer Anleitung. */
        const issues = (list, go) => el('ul', 'ad-iss', ...list.map(i => {
            const more = i.help?.length ? button('Anleitung', 'secondary small', () => steps(i.title, i.help)) : i.go && go ? button('Ansehen', 'secondary small', () => go(i.go)) : null;
            return el('li', i.tone, el('span', 'ad-i ' + i.tone, icon(I[Tones[i.tone] ?? 'info'])), el('div', null, el('strong', null, i.title), i.text && el('p', 'muted', i.text)), more);
        }));
        function steps(title, list) {
            const w = window.bastionDialog(title, 'wide ad-dialog');
            w.d.dataset.noDirty = '';
            w.content.append(el('ol', 'ad-steps', ...list.map(t => el('li', null, t))));
            w.cancel.remove(); w.ok.textContent = 'Schließen'; w.ok.addEventListener('click', () => w.d.close());
        }

        // ---- Tabellen ----
        /**
         * Tabelle mit allem, was jede Liste können muss: Filter, Sortieren, Spalten, Seiten, Kästchen, Rechtsklick.
         * cols = [{ t: 'Titel', k: 'schlüssel', v: eintrag => wert zum Sortieren, c: eintrag => inhalt, f: eintrag => filterwert, kind, cls, hide }], ohne t ist es die Spalte der Knöpfe.
         * id(eintrag) = Kennung, title(eintrag) = Name, open(eintrag) = Klick auf die Zeile, href(eintrag) = dasselbe im neuen Tab,
         * menu(einträge, x, y) = Rechtsklick, bulk = Knöpfe für mehrere, own = false lässt den Knopf „…“ weg.
         */
        function grid(key, { cols, id, title, open, href, menu, bulk, none = 'Hier ist nichts.', one = 'Eintrag', many = 'Einträge', fit = true, dots = !!menu, small, cls }) {
            const head = el('tr'), body = el('tbody'), table = el('table', 'devices dev-table ad-table', el('thead', null, head), body), wrap = el('div', 'table-scroll', table), box = el('div', 'ad-grid', wrap);
            if (dots) cols = [...cols, { act: true, c: r => iconButton(I.dots, 'Weitere Aktionen', b => { const at = b.getBoundingClientRect(); menu(picked(r), at.left, at.bottom + 4); }) }];
            table.dataset.cols = 'ad-' + key; table.dataset.filterKey = 'ad' + key;
            if (small) wrap.dataset.noFit = '';
            if (!fit) wrap.dataset.noFit = '';
            if (bulk) head.append(el('th', 'sel'));
            for (const c of cols) {
                const th = el('th', c.cls, c.t ?? '');
                if (!c.t) { th.dataset.filter = 'off'; th.dataset.sort = 'off'; } else if (c.v) th.dataset.sort = c.k;
                if (c.hide) th.dataset.colOff = '';
                if (c.only) th.dataset.filter = 'off';
                head.append(th);
            }
            const kinds = Object.fromEntries(cols.filter(c => c.kind).map(c => [c.k, c.kind])), by = new Map(cols.filter(c => c.v).map(c => [c.k, c.v]));
            window.bastionSort.values(table, (r, k) => by.get(k)?.(r), kinds);
            const foot = window.bastionPaging.footerAfter(wrap, 'ad-' + key, () => draw());
            let rows = null, match = null, empty = none, chosen = [];
            const found = () => match ? (rows ?? []).filter(match) : rows ?? [];
            const filter = window.bastionFilter.attach(table, { items: found, row, change: () => { foot.reset(); draw(); } });
            const checks = bulk && window.bastionBulk(table, { one, many, actions: bulk.map(b => ({ ...b, run: b.run })) });
            /** Rechtsklick auf eine markierte Zeile gilt für alle markierten. */
            function picked(r) {
                if (!checks) return [r];
                const on = new Set([...body.querySelectorAll('input[data-bulk-pick]:checked')].map(b => b.dataset.bulkPick));
                return on.size > 1 && on.has(String(id(r))) ? found().filter(x => on.has(String(id(x)))) : [r];
            }
            function row(r) {
                const tr = el('tr', cls?.(r) ?? null);
                tr.sortItem = r;
                if (checks) tr.append(id(r) ? checks.cell(id(r), title(r), r) : checks.cell());
                for (const c of cols) {
                    const v = c.c(r), kids = (Array.isArray(v) ? v : [v]).filter(k => k !== null && k !== undefined && k !== '' && k !== false);
                    const td = el('td', [c.cls, c.act && 'asg-actions'].filter(Boolean).join(' ') || null, ...kids.length ? kids : c.act ? [] : [el('span', 'muted', Dash)]);
                    if (c.f) td.dataset.filter = [c.f(r)].flat().join('\n');
                    tr.append(td);
                }
                if (open) {
                    tr.dataset.rowDetails = '';
                    if (href) { const to = href(r); if (to) tr.dataset.newTab = to; }
                    tr.addEventListener('click', e => {
                        const a = e.target.closest('a, button, input, select, textarea, label, td.sel');
                        if (e.ctrlKey || e.metaKey || e.shiftKey || a && !a.matches('a.ad-nm') || String(getSelection() ?? '')) return;
                        e.preventDefault(); open(r);
                    });
                }
                if (menu) tr.addEventListener('contextmenu', e => { if (e.shiftKey || e.target.closest('input, textarea')) return; e.preventDefault(); menu(picked(r), e.clientX, e.clientY); });
                return tr;
            }
            function draw() {
                const hits = filter.apply(found()), page = foot.slice(hits);
                body.replaceChildren(...page.map(row));
                if (!page.length) { const td = el('td', 'empty-row', !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : empty); td.colSpan = head.cells.length; body.append(el('tr', null, td)); }
                chosen = hits;
            }
            draw();
            return {
                box, table, draw, get hits() { return chosen; },
                set(list, { text, fresh } = {}) { rows = list; empty = text ?? none; filter.refresh(); if (fresh) foot.reset(); draw(); },
                where(fn) { match = fn; foot.reset(); draw(); },
            };
        }
        const finder = (placeholder, change) => {
            const q = window.bastionDom.input('', { type: 'search', placeholder, label: placeholder.replace(' …', '') }), box = el('label', 'dev-search', icon(I.search), q);
            box.dataset.noDraft = box.dataset.noDirty = '';
            q.addEventListener('input', () => change(q.value));
            q.addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); });
            box.input = q; return box;
        };

        // ---- Baum ----
        /**
         * nodes = [{ id, name, sign, count, tone, say, kids, note }]. pick(knoten) = Klick, menu(knoten, x, y) = Rechtsklick, href(knoten) = Adresse für einen neuen Tab.
         * Was offen ist, merkt sich der Browser unter store. start(knoten) = ab Werk offen.
         */
        function tree({ store, pick, menu, href, start = () => false }) {
            const box = el('div', 'ad-nodes');
            box.setAttribute('role', 'tree');
            let roots = [], on = null, state = {};
            try { state = store && JSON.parse(localStorage.getItem(store)) || {}; } catch { }
            const isOpen = n => state[n.id] ?? start(n);
            function turn(n, open) { state[n.id] = open; if (store) try { localStorage.setItem(store, JSON.stringify(state)); } catch { } draw(); }
            function line(n, depth) {
                const kids = n.kids?.length > 0, open = kids && isOpen(n), row = el(href ? 'a' : 'div', 'ad-node' + (n.id === on ? ' on' : '') + (n.faint ? ' faint' : ''));
                const twist = el('span', 'ad-tw' + (open ? ' o' : ''), kids && icon(I.right));
                row.style.setProperty('--d', depth); row.dataset.node = n.id; row.tabIndex = n.id === on ? 0 : -1;
                if (href) row.href = href(n);
                row.setAttribute('role', 'treeitem'); row.setAttribute('aria-level', depth + 1); row.setAttribute('aria-selected', n.id === on);
                if (kids) row.setAttribute('aria-expanded', open);
                const label = n.say ? el('span', 'ad-nn', n.name) : raw('span', 'ad-nn', n.name);
                row.append(twist, sign(n.sign), label, ...(n.count ? [el('b', n.tone || null, n.count.toLocaleString(bastionLang.numbers))] : []));
                if (n.note) row.dataset.tip = n.note;
                row.addEventListener('click', e => {
                    if (e.ctrlKey || e.metaKey || e.shiftKey) return;
                    e.preventDefault();
                    if (kids && e.target.closest('.ad-tw') || n.fold) turn(n, !open); else pick(n);
                });
                if (kids) row.addEventListener('dblclick', e => { if (!e.target.closest('.ad-tw')) turn(n, !open); });
                if (menu) row.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); menu(n, e.clientX, e.clientY); });
                return [row, ...open ? n.kids.flatMap(k => line(k, depth + 1)) : []];
            }
            function draw() {
                const focus = box.contains(document.activeElement) ? document.activeElement.dataset.node : null, top = box.scrollTop;
                box.replaceChildren(...roots.flatMap(n => n === '-' ? [el('hr')] : line(n, 0)));
                if (!box.querySelector('[tabindex="0"]')) box.querySelector('.ad-node')?.setAttribute('tabindex', '0');
                box.scrollTop = top;
                if (focus) [...box.children].find(r => r.dataset.node === focus)?.focus({ preventScroll: true });
            }
            const find = (id, list = roots, above = []) => { for (const n of list) { if (n === '-') continue; if (n.id === id) return { n, above }; const hit = n.kids && find(id, n.kids, [...above, n]); if (hit) return hit; } return null; };
            box.addEventListener('keydown', e => {
                const row = e.target.closest?.('.ad-node'); if (!row) return;
                const rows = [...box.querySelectorAll('.ad-node')], i = rows.indexOf(row), hit = find(row.dataset.node);
                const to = { ArrowDown: rows[i + 1], ArrowUp: rows[i - 1], Home: rows[0], End: rows.at(-1) }[e.key];
                if (to) { e.preventDefault(); to.focus(); } else if (e.key === 'ArrowRight' && hit?.n.kids?.length && !isOpen(hit.n)) { e.preventDefault(); turn(hit.n, true); } else if (e.key === 'ArrowLeft' && hit) {
                    e.preventDefault();
                    if (hit.n.kids?.length && isOpen(hit.n)) turn(hit.n, false); else rows.find(r => r.dataset.node === hit.above.at(-1)?.id)?.focus();
                } else if ((e.key === 'Enter' || e.key === ' ') && !e.ctrlKey) { e.preventDefault(); row.click(); }
            });
            return {
                box, draw, find: id => find(id)?.n ?? null,
                /** Zeigt den Baum und klappt bis zum gewählten Knoten auf. */
                show(list, selected) {
                    const moved = selected !== on; roots = list; on = selected;
                    if (moved) for (const n of find(selected)?.above ?? []) state[n.id] = true;
                    draw();
                    if (moved) box.querySelector('.ad-node.on')?.scrollIntoView({ block: 'nearest' });
                },
                get selected() { return on; },
            };
        }
        /** Aus der flachen Liste des Servers verschachtelte Knoten. */
        function nest(folders, map = n => ({})) {
            const out = folders.map(f => ({ id: f.id, name: f.name, sign: f.kind === 'domain' ? 'domain' : f.kind, count: f.count, kids: [], folder: f, note: f.blocks ? 'Übernimmt keine Gruppenrichtlinien von oben' : null, ...map(f) }));
            folders.forEach((f, i) => { if (f.parent >= 0) out[f.parent].kids.push(out[i]); });
            return out.filter((_, i) => folders[i].parent < 0);
        }

        // ---- Warum kommt eine Richtlinie nicht an? ----
        /** page = Seite des Domänencontrollers. join(gruppe, objekt) nimmt das Objekt in die fehlende Gruppe auf, sonst fehlt der Knopf. */
        async function why(page, policy, objectId, join) {
            const w = window.bastionDialog('Gruppenrichtlinie prüfen', 'wide ad-dialog');
            w.d.dataset.noDirty = '';
            w.ok.remove(); w.cancel.textContent = 'Schließen'; w.content.append(el('p', 'muted', 'Lade …'));
            let r;
            try { r = await call(`${page}?${new URLSearchParams({ handler: 'AdWhy', policy, item: objectId })}`); } catch (e) { r = { ok: false, message: e.message }; }
            if (!r.ok) { w.content.replaceChildren(notice('error', null, r.message)); return; }
            const { why: { steps: list, hint, join: group, joinName }, ...d } = r.data;
            w.head.textContent = d.ok ? `Warum kommt „${d.policy}“ an?` : `Warum kommt „${d.policy}“ nicht an?`;
            const who = raw('strong', null, d.name), intro = el('p', null, 'Bastion hat ', who, ' der Reihe nach geprüft:');
            w.content.replaceChildren(intro, el('ul', 'ad-why', ...list.map(s => el('li', s.ok === false ? 'bad' : s.ok ? 'ok' : 'maybe', icon(I[s.ok === false ? 'x' : s.ok ? 'check' : 'info']), el('div', null, el('strong', null, s.title), s.text && el('small', 'muted', s.text))))));
            if (hint) w.content.append(notice('info', null, hint));
            if (d.at) w.content.append(el('p', 'muted fine', d.device && d.user ? `Zuletzt verarbeitet am ${when(d.at)} an ${d.device.name}.` : `Zuletzt verarbeitet am ${when(d.at)}.`));
            if (group && join) { const b = act('group', 'In die Gruppe aufnehmen …', '', () => { w.d.close(); join({ id: group, name: joinName }, { id: objectId, name: d.name }); }); w.actions.append(b); }
        }

        /** Still nachfragen: Ein Fehler kommt als Antwort zurück statt als Meldung. */
        const ask = async (handler, args) => { try { return await call(base.url(handler, args)); } catch (e) { return { ok: false, message: e.message }; } };
        /** Knopf mit einem Menü darunter. */
        const under = (b, title, groups, run) => { const at = b.getBoundingClientRect(); window.bastionMenu(at.left, at.bottom + 4, title, groups, run); };
        return { ...base, page: null, run: base.act, ask, I, el, icon, button, iconButton, act, badge, has, sign, name, link, when, dash, facts, card, notice, blank, swatch, issues, steps, grid, finder, tree, nest, why, under, item, Dash };
    };
})();
