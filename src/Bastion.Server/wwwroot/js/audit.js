// Activity Feed (ab 0.46.0). Die Filter stehen in der Adresse; geladen wird die ganze Seite, getauscht nur, was sich in der Tabelle ändert.
(() => {
    'use strict';
    const form = document.querySelector('[data-audit-form]');
    if (!form) return;
    const list = () => document.querySelector('[data-audit-list]');
    // Der Schweregrad steht oben und im Spaltenkopf, beide setzen denselben Wert.
    const Multi = [...list().querySelectorAll('th[data-col-filter]')].map(th => th.dataset.colFilter);
    const Fields = [...form.elements].map(e => e.name).filter(n => n && !n.startsWith('__'));
    let params = new URLSearchParams(location.search);

    let running = 0, views = null;
    async function load({ push = true, quiet = false } = {}) {
        views?.sync();
        const mine = ++running;
        const query = params.toString();
        if (push) history.replaceState(null, '', location.pathname + (query ? '?' + query : ''));
        if (!quiet) list().classList.add('loading');
        try {
            const r = await fetch(location.pathname + (query ? '?' + query : ''), { cache: 'no-store' });
            if (!r.ok || r.redirected) { if (quiet) return false; location.reload(); return; }
            const page = new DOMParser().parseFromString(await r.text(), 'text/html');
            // Inzwischen hat vielleicht jemand gefiltert oder ein Menü geöffnet.
            if (mine !== running || quiet && bastionFresh.busy()) return;
            // Getauscht wird nur, was anders ist: Die offene Zeile bleibt markiert, und die Liste bleibt an ihrer Stelle.
            bastionFresh.apply(page, '[data-audit-list]'); filters();
        } catch {
            if (quiet) return false;
            if (mine === running) window.bastionToast('Der Activity Feed konnte nicht geladen werden.', 'error');
        } finally { list().classList.remove('loading'); }
    }
    function set(name, value) {
        params.delete(name);
        for (const v of [value].flat()) if (v) params.append(name, v);
        params.delete('p');
    }
    // Normal steht das Neueste oben, dann nennt die Adresse keine Reihenfolge.
    const sortNow = () => params.get('sort') ? { key: params.get('sort'), dir: params.get('dir') === 'desc' ? -1 : 1 } : null;
    function sortBy(key, dir) { set('sort', key); set('dir', key && (dir < 0 ? 'desc' : 'asc')); load(); }
    const SortKinds = { time: 'date', start: 'date', end: 'date', length: 'dur', severity: ['Unkritische zuerst', 'Kritische zuerst'], result: ['Erfolgreiche zuerst', 'Fehlgeschlagene zuerst'], context: ['Ohne Gerät zuerst', 'Mit Gerät zuerst'] };
    const sorting = key => ({ kind: () => SortKinds[key], get: () => { const s = sortNow(); return !s ? 0 : s.key === key ? s.dir : null; }, set: dir => sortBy(dir ? key : '', dir) });
    // Eingabefelder aus der Adresse füllen (nach Vorlage oder Zurücksetzen).
    function fillForm() {
        for (const f of Fields) form.elements[f].value = params.getAll(f).join('\n');
    }

    const search = form.elements.q;
    form.addEventListener('submit', e => { e.preventDefault(); if (search) set('q', search.value.trim()); load(); });
    form.addEventListener('change', e => { if (Fields.includes(e.target.name) && e.target.name !== 'q') { set(e.target.name, e.target.value.split('\n')); load(); } });
    let timer = 0;
    search?.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(() => { set('q', search.value.trim()); load(); }, 300); });
    document.querySelector('[data-audit-refresh]').addEventListener('click', () => load());
    document.querySelector('[data-audit-reset]').addEventListener('click', () => { params = new URLSearchParams(); fillForm(); load(); });
    document.querySelector('[data-audit-export]').addEventListener('click', e => {
        const menu = e.target.closest('details'); if (menu) menu.open = false;
        const q = new URLSearchParams(params); q.set('handler', 'Export'); q.delete('p'); q.delete('per');
        location.href = location.pathname + '?' + q;
    });

    document.addEventListener('click', e => {
        const t = e.target;
        const sort = t.closest('[data-sort]'), page = t.closest('[data-audit-list] [data-page]'), clear = t.closest('[data-audit-clear]');
        if (sort) {
            const n = window.bastionSort.next(sortNow(), sort.dataset.sort);
            sortBy(n?.key, n?.dir);
        } else if (page) { params.set('p', page.dataset.page); load().then(() => list().scrollIntoView({ block: 'nearest' })); }
        else if (clear) { for (const name of Multi) set(name, []); fillForm(); load(); }
        else if (t.closest('[data-audit-row]') && !t.closest('a') && !String(getSelection())) {
            // Mit Auge-Knopf drückt rowclick.js beim Klick auf die Zeile den Knopf, sonst ginge die Leiste doppelt auf.
            const tr = t.closest('tr');
            if (t.closest('[data-audit-open]') || !tr.querySelector('[data-audit-open]')) details(tr);
        }
    });
    document.addEventListener('change', e => { if (e.target.matches('[data-audit-per]')) { set('per', e.target.value); load(); } });

    // Filter im Spaltenkopf. Die Knöpfe ziehen beim Tausch der Tabelle um, damit eine offene Auswahl offen bleibt.
    const buttons = new Map();
    function filters() {
        for (const th of list().querySelectorAll('th[data-col-filter]')) {
            const name = th.dataset.colFilter, label = th.dataset.label, key = th.querySelector('[data-sort]').dataset.sort;
            if (!buttons.has(name)) buttons.set(name, bastionFilter.button(label, b => {
                const chosen = bastionFilter.parse(params.getAll(name));
                bastionFilter.popup(b, {
                    label, chosen, sort: sorting(key), change: () => { set(name, bastionFilter.build(chosen)); if (Fields.includes(name)) fillForm(); load(); },
                    async load() {
                        const q = new URLSearchParams(params); q.delete('p'); q.set('handler', 'Values'); q.set('col', name);
                        const r = await fetch(location.pathname + '?' + q, { cache: 'no-store' });
                        if (!r.ok || r.redirected) throw new Error();
                        return r.json();
                    },
                });
            }));
            th.append(buttons.get(name));
            buttons.get(name).mark(bastionFilter.parse(params.getAll(name)));
        }
    }
    filters();

    const menu = document.querySelector('[data-audit-views]');
    views = window.bastionViews({
        menu, listEl: menu.querySelector('[data-audit-views-list]'), list: JSON.parse(document.getElementById('audit-views').textContent || '[]'),
        url: form.dataset.views, token: form.querySelector('input[name="__RequestVerificationToken"]').value,
        state: () => { const q = new URLSearchParams(params); q.delete('p'); return { query: q.toString() }; },
        // Die Reihenfolge in der Adresse hängt davon ab, was man zuerst eingestellt hat.
        full: s => { const q = new URLSearchParams(String(s?.query || '')); q.delete('p'); q.sort(); return { query: q.toString() }; },
        apply: s => {
            const q = new URLSearchParams(String(s?.query || ''));
            params = new URLSearchParams([...q].filter(([k]) => Fields.includes(k) || Multi.includes(k) || ['sort', 'dir', 'per'].includes(k)));
            fillForm(); load();
        },
    });

    // Alle Angaben eines Eintrags in einer Leiste rechts (ab 0.70.3).
    function details(tr) {
        const more = JSON.parse(tr.dataset.more || '{}'), closed = () => tr.classList.remove('picked'), at = (path, id) => id && `/${path}/${id}`;
        tr.classList.add('picked');
        if (more.start) {
            // Reiter „Zeiten“: alles steht im Paket.
            const live = tr.querySelector('[data-since]');
            window.bastionEntry({
                title: more.title, time: more.start, badges: [tr.querySelector('.act').cloneNode(true)],
                facts: [['Mitarbeiter', more.user, at('users', more.userId)], ['Gerät', more.device, at('devices', more.deviceId)], ['Kunde', more.customer, at('customers', more.customerId)],
                    ['Start', more.start], ['Ende', more.end], ['Dauer', live?.dataset.since ? live.textContent : more.length]],
                links: [more.feed && { href: '/audit' + more.feed, text: 'Im Activity Feed zeigen' }], closed,
            });
            return;
        }
        const cell = name => tr.querySelector(`[data-a="${name}"]`), text = name => cell(name)?.textContent.trim() || '';
        const target = cell('target'), kind = target.dataset.kind || 'Ziel', link = target.querySelector('a')?.getAttribute('href'), context = cell('context').querySelector('a');
        const facts = [['Akteur', `${text('actor')} (${cell('actor').dataset.kind})`, at('users', more.userId)], ['IP-Adresse', text('ip')], [kind, target.firstElementChild.textContent, link]];
        if (target.dataset.type !== 'customer') facts.push(['Kunde', target.dataset.customer, at('customers', more.customerId)]);
        facts.push(['Bereich', text('context'), context?.getAttribute('href')], ['Dauer', more.length]);
        const LengthOnly = 'Dauer ', details = text('details');
        window.bastionEntry({
            title: tr.querySelector('.act').textContent, time: text('time'), badges: [tr.querySelector('.sev'), tr.querySelector('.audit-badge')].map(b => b.cloneNode(true)), facts, changes: more.changes,
            details: details.startsWith(LengthOnly) ? '' : details, error: text('error'), run: more.run, closed,
            links: [more.deviceId && { href: `/devices/${more.deviceId}?tab=changes`, text: 'Alles zu diesem Gerät' }, link && !more.deviceId && { href: link, text: kind + ' öffnen' }],
        });
    }

    // Offene Sitzungen zählen weiter.
    const length = s => s >= 3600 ? `${Math.floor(s / 3600)} h ${Math.floor(s / 60) % 60} min` : s >= 60 ? `${Math.floor(s / 60)} min ${s % 60} s` : `${s} s`;
    setInterval(() => { for (const e of list().querySelectorAll('[data-since]')) if (e.dataset.since) e.textContent = length(Math.max(0, Math.floor(Date.now() / 1000 - e.dataset.since))); }, 1000);

    // Neue Einträge kommen von selbst dazu, ebenso das Ergebnis laufender Installationen.
    bastionFresh.every(() => load({ push: false, quiet: true }));
})();
