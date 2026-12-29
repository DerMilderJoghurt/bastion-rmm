// Bausteine der Seiten im Patchmanagement (ab 0.99.0): Abrufe, Zellen und Tabellen für die Windows-Updates (patching.js) und die Programmpakete (packages.js).
//   const kit = bastionPatchKit('/adresse')   get, post und act für die Handler der Seite, dazu Zellen und Schalter
//   kit.page(element)                          Filterzeile, Suche und table() für einen Reiter
(() => {
    'use strict';
    const { el, call } = window.bastionDom, Offline = 'Der Server ist nicht erreichbar.', Dash = '–';
    window.bastionPatchKit = Page => {
        const url = (handler, args = {}) => `${Page}?${new URLSearchParams({ handler, ...Object.fromEntries(Object.entries(args).filter(([, v]) => v !== undefined && v !== null && v !== '')) })}`;
        /** Im Hintergrund geholt (quietly): keine Meldung bei einem Fehler, und null heißt, dass es nichts Neues gibt. */
        let quiet = false;
        const quietly = load => { quiet = true; try { return load(); } finally { quiet = false; } };
        async function get(handler, args) {
            const silent = quiet;
            try {
                const r = await call(url(handler, args));
                if (silent && bastionFresh.busy()) return null;
                return bastionFresh.same(Page + handler, r) && silent ? null : r;
            } catch (e) { if (silent) throw e; bastionToast(e.message, 'error'); return null; }
        }
        async function post(handler, values) { try { return await call(url(handler), values); } catch (e) { return { ok: false, message: e.message || Offline }; } }
        async function act(handler, values) { const r = await post(handler, values); bastionToast(r.message, r.ok ? 'ok' : 'error'); return r.ok; }
        /** Text eines Benutzers oder eines Geräts, den der Browser nicht übersetzt. */
        const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
        const link = (href, text, cls = 'plain') => { const a = raw('a', cls, text); a.href = href; return a; };
        const cell = (cls, ...kids) => el('td', cls, ...kids.length && kids.some(k => k) ? kids : [el('span', 'muted', Dash)]);
        const note = text => el('small', 'muted pm-under', text);
        /** Zeitpunkt in der Ortszeit des Geräts, ohne Zone in der des Browsers. */
        function when(ms, zone) {
            if (!ms) return '';
            const o = { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' };
            try { return new Date(ms).toLocaleString(bastionLang.dates, zone ? { ...o, timeZone: zone } : o); } catch { return new Date(ms).toLocaleString(bastionLang.dates, o); }
        }
        function bytes(n) {
            if (!(n > 0)) return '';
            const units = ['B', 'KB', 'MB', 'GB'];
            let i = 0;
            while (n >= 1024 && i < 3) { n /= 1024; i++; }
            return n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: n < 10 && i > 1 ? 1 : 0 }) + ' ' + units[i];
        }
        const swatch = (on, change, label) => {
            const i = el('input'), l = el('label', 'asg-switch', i, el('span', 'asg-switch-track'));
            i.type = 'checkbox'; i.checked = on; i.setAttribute('role', 'switch'); i.setAttribute('aria-label', label); i.disabled = !change;
            if (change) i.addEventListener('change', async () => { i.disabled = true; if (!await change(i.checked)) i.checked = !i.checked; i.disabled = false; });
            l.input = i; l.addEventListener('click', e => e.stopPropagation());
            return l;
        };
        /** Rechtsklickmenü an einer Zeile. blocks() liefert Blöcke aus Einträgen [Symbol, Text, Aktion, Grund, warum es gerade nicht geht, gefährlich]. Mit Umschalt und auf Feldern kommt das Menü des Browsers. */
        const menu = (node, title, blocks) => node.addEventListener('contextmenu', e => {
            if (e.shiftKey || e.target.closest('input, textarea, select')) return;
            const shared = node.dataset.share?.match(/^(\w+):(.+)$/), all = [...blocks(), shared && window.bastionMay('community.share') ? [[window.bastionShare.icon, 'Mit der Community teilen', () => window.bastionShare(shared[1], shared[2], title)]] : []].map(b => b.filter(Boolean)).filter(b => b.length), runs = all.flat().map(i => i[2]);
            if (!all.length) return;
            e.preventDefault(); e.stopPropagation();
            let n = 0;
            window.bastionMenu(e.clientX, e.clientY, title, all.map(b => b.map(([icon, text, , why, danger]) => window.bastionMenu.item(String(n++), icon, text, window.bastionMenu.off(why), danger ? 'danger' : '')).join('')), i => runs[i]());
        });
        const errorLine = () => Object.assign(el('p', 'error mt-error'), { hidden: true });
        const say = (line, text) => { line.hidden = !text; line.textContent = text || ''; if (text) line.scrollIntoView({ block: 'nearest' }); };

        function page(root) {
            const $ = s => root.querySelector(s), all = s => [...root.querySelectorAll(s)], manage = root.dataset.manage === '1', asked = new URLSearchParams(location.search);
            const has = (value, values) => window.bastionPick.has(value, values);
            const filters = Object.fromEntries(all('[data-pm-f]').map(s => [s.dataset.pmF, s])), search = $('[data-pm-q]');
            /** Die Auswahlfelder stehen hinter dem Knopf „Filter“. Er zeigt, wie viele davon gerade etwas wegfiltern. */
            const moreFilters = $('[data-pm-filters]'), filterRow = $('[data-pm-more]');
            function countFilters() {
                if (!moreFilters) return;
                const n = Object.values(filters).filter(f => f.value).length;
                moreFilters.querySelector('span').textContent = n ? `Filter (${n})` : 'Filter';
                moreFilters.classList.toggle('on', n > 0);
            }
            function showFilters(open) {
                filterRow.hidden = !open; moreFilters.setAttribute('aria-expanded', open);
                try { sessionStorage.setItem('bastion.pm.filters', open ? '1' : ''); } catch { /* ohne Speicher bleibt die Zeile einfach zu */ }
                dispatchEvent(new Event('resize'));
            }
            if (moreFilters) {
                moreFilters.addEventListener('click', () => showFilters(filterRow.hidden));
                try { if (sessionStorage.getItem('bastion.pm.filters')) showFilters(true); } catch { /* siehe oben */ }
            }
            /** Füllt ein Filterfeld. Was schon gewählt ist, bleibt. */
            function fill(key, entries) {
                const s = filters[key], old = s.value, first = s.options[0];
                if ([...s.options].slice(1).map(o => o.value + o.text).join('\n') === entries.map(([v, t]) => v + t).join('\n')) return;
                s.replaceChildren(first, ...entries.map(([v, t]) => new Option(t, v)));
                s.value = old;
            }
            const names = values => [...new Set(values.filter(Boolean))].sort((a, b) => a.localeCompare(b, bastionLang.numbers, { numeric: true })).map(v => [v, v]);
            const pairs = list => [...new Map(list.filter(([v]) => v)).entries()].sort((a, b) => String(a[1]).localeCompare(String(b[1]), bastionLang.numbers, { numeric: true }));
            const empty = (t, text) => { const td = el('td', 'empty-row', text); td.colSpan = t.tHead.rows[0].cells.length; return el('tr', null, td); };
            /** Seite mit einer Tabelle: rows() liefert alle Zeilen, match filtert, row zeichnet eine. */
            function table(key, { match, row, none, load, sorts, after }) {
                const t = $('table.pm-table'), body = t.tBodies[0];
                let rows = null;
                if (sorts) window.bastionSort.values(t, sorts.value, sorts.kinds);
                const foot = bastionPaging.footerAfter(t.closest('.table-scroll'), key, () => draw()), restart = () => { foot.reset(); draw(); };
                const found = () => (rows ?? []).filter(match), filter = bastionFilter.attach(t, { items: found, row, change: restart });
                function draw() {
                    const hits = filter.apply(found()), page = foot.slice(hits);
                    body.replaceChildren(...page.map(row));
                    if (!page.length) body.append(empty(t, !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : none));
                    countFilters();
                    after?.(hits, page, rows ?? []);
                }
                async function reload() { const r = await load(); if (!r) return; rows = r; filter.refresh(); draw(); }
                search.addEventListener('input', restart);
                for (const s of Object.values(filters)) s.addEventListener('change', restart);
                $('[data-pm-reload]')?.addEventListener('click', reload);
                draw(); reload();
                // Der Stand ändert sich von selbst, sobald ein Gerät fertig ist.
                bastionFresh.every(() => quietly(reload));
                return { draw, reload, restart };
            }
            return { $, all, manage, asked, has, filters, search, countFilters, fill, names, pairs, empty, table };
        }
        return { url, get, post, act, quietly, silent: () => quiet, raw, link, cell, note, when, bytes, swatch, menu, errorLine, say, page };
    };
    // Auf dem Handy passt die Leiste der Quellen nicht ganz ins Bild, die gewählte soll trotzdem zu sehen sein.
    const bar = document.querySelector('.pm-sources'), on = bar?.querySelector('.active');
    if (on) bar.scrollLeft = on.offsetLeft + on.offsetWidth / 2 - bar.clientWidth / 2;
})();
