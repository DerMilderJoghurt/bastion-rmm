// Activity Feed (ab 0.46.0). Die Filter stehen in der Adresse; geladen wird die ganze Seite, getauscht nur die Tabelle.
(() => {
    'use strict';
    const form = document.querySelector('[data-audit-form]');
    if (!form) return;
    const Fields = ['from', 'to', 'customer', 'device', 'class', 'user', 'ctag', 'dtag', 'q'];
    const Multi = ['actor', 'type', 'action', 'result'];
    const list = () => document.querySelector('[data-audit-list]');
    const pop = document.querySelector('[data-col-filter]');
    let params = new URLSearchParams(location.search);
    const combos = [...form.querySelectorAll('select')].map(s => window.bastionCombo(s));

    let running = 0;
    async function load({ push = true, quiet = false } = {}) {
        const mine = ++running;
        const query = params.toString();
        if (push) history.replaceState(null, '', location.pathname + (query ? '?' + query : ''));
        if (!quiet) list().classList.add('loading');
        try {
            const r = await fetch(location.pathname + (query ? '?' + query : ''), { cache: 'no-store' });
            if (!r.ok || r.redirected) { location.reload(); return; }
            const next = new DOMParser().parseFromString(await r.text(), 'text/html').querySelector('[data-audit-list]');
            if (mine === running && next) list().replaceWith(next);
        } catch {
            if (mine === running && !quiet) window.bastionToast('Der Activity Feed konnte nicht geladen werden.', 'error');
        } finally { list().classList.remove('loading'); }
    }
    function set(name, value) {
        params.delete(name);
        for (const v of [value].flat()) if (v) params.append(name, v);
        params.delete('p');
    }
    // Eingabefelder aus der Adresse füllen (nach Vorlage oder Zurücksetzen).
    function fillForm() {
        for (const f of Fields) form.elements[f].value = params.get(f) || '';
        combos.forEach(c => c.sync());
    }

    form.addEventListener('submit', e => { e.preventDefault(); set('q', form.elements.q.value.trim()); load(); });
    form.addEventListener('change', e => { if (Fields.includes(e.target.name) && e.target.name !== 'q') { set(e.target.name, e.target.value); load(); } });
    let timer = 0;
    form.elements.q.addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(() => { set('q', form.elements.q.value.trim()); load(); }, 300); });
    document.querySelector('[data-audit-refresh]').addEventListener('click', () => load());
    document.querySelector('[data-audit-reset]').addEventListener('click', () => { params = new URLSearchParams(); fillForm(); load(); });
    document.querySelector('[data-audit-export]').addEventListener('click', e => {
        e.target.closest('details').open = false;
        const q = new URLSearchParams(params); q.set('handler', 'Export'); q.delete('p'); q.delete('per');
        location.href = location.pathname + '?' + q;
    });

    document.addEventListener('click', e => {
        const t = e.target;
        const sort = t.closest('[data-sort]'), page = t.closest('[data-audit-list] [data-page]'), filter = t.closest('[data-audit-list] [data-filter]');
        if (sort) {
            const th = sort.closest('th');
            // Zeit und neue Spalten beginnen dort, wo man es erwartet: Zeit absteigend, Text aufsteigend.
            const dir = th.classList.contains('sorted') ? (th.dataset.dir === 'desc' ? 'asc' : 'desc') : sort.dataset.sort === 'time' ? 'desc' : 'asc';
            set('sort', sort.dataset.sort); set('dir', dir); load();
        } else if (page) { params.set('p', page.dataset.page); load().then(() => list().scrollIntoView({ block: 'nearest' })); }
        else if (filter) openFilter(filter);
        else if (!pop.hidden && !pop.contains(t)) pop.hidden = true;
    });
    document.addEventListener('keydown', e => { if (e.key === 'Escape') pop.hidden = true; });
    document.addEventListener('change', e => { if (e.target.matches('[data-audit-per]')) { set('per', e.target.value); load(); } });

    function openFilter(button) {
        const name = button.dataset.filter;
        if (!pop.hidden && pop.dataset.col === name) { pop.hidden = true; return; }
        const chosen = new Set(params.getAll(name));
        pop.textContent = ''; pop.dataset.col = name;
        const search = document.createElement('input'); search.type = 'search'; search.placeholder = 'Werte filtern'; search.className = 'col-filter-q';
        const box = document.createElement('div'); box.className = 'col-filter-list';
        for (const [value, text] of JSON.parse(button.dataset.options)) {
            const l = document.createElement('label'); l.className = 'check';
            const cb = document.createElement('input'); cb.type = 'checkbox'; cb.checked = chosen.has(value);
            const span = document.createElement('span'); span.textContent = text;
            cb.addEventListener('change', () => { cb.checked ? chosen.add(value) : chosen.delete(value); set(name, [...chosen]); load(); });
            l.append(cb, span); box.append(l);
        }
        search.addEventListener('input', () => box.querySelectorAll('label').forEach(l => l.hidden = !l.textContent.toLowerCase().includes(search.value.toLowerCase())));
        const foot = document.createElement('div'); foot.className = 'col-filter-foot';
        const clear = document.createElement('button'); clear.type = 'button'; clear.className = 'button ghost small'; clear.textContent = 'Zurücksetzen';
        clear.addEventListener('click', () => { set(name, []); pop.hidden = true; load(); });
        foot.append(clear); pop.append(search, box, foot);
        const rect = button.closest('th').getBoundingClientRect();
        pop.style.left = Math.max(8, Math.min(rect.left + scrollX, scrollX + innerWidth - 270)) + 'px';
        pop.style.top = rect.bottom + scrollY + 4 + 'px';
        pop.hidden = false; search.focus();
    }

    const menu = document.querySelector('[data-audit-views]');
    window.bastionViews({
        menu, listEl: menu.querySelector('[data-audit-views-list]'), list: JSON.parse(document.getElementById('audit-views').textContent || '[]'),
        url: '/api/me/audit-views', token: form.querySelector('input[name="__RequestVerificationToken"]').value,
        state: () => { const q = new URLSearchParams(params); q.delete('p'); return { query: q.toString() }; },
        apply: s => {
            const q = new URLSearchParams(String(s?.query || ''));
            params = new URLSearchParams([...q].filter(([k]) => Fields.includes(k) || Multi.includes(k) || ['sort', 'dir', 'per'].includes(k)));
            fillForm(); load();
        },
    });

    // Laufende Installationen: Ergebnis selbst nachladen.
    setInterval(() => { if (!document.hidden && pop.hidden && list().querySelector('[data-running]')) load({ push: false, quiet: true }); }, 15000);
})();
