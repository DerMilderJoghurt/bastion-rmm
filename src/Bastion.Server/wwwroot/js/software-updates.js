// Ausstehende Software-Updates (ab 0.42.0): links Programme, rechts betroffene Geräte mit „Aktualisieren“.
(() => {
    const root = document.querySelector('[data-swu]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const programs = JSON.parse(document.getElementById('swu-data').textContent || '[]');
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const single = root.dataset.state === 'customer';
    const StateKey = 'bastion.swu.state' + (single ? '.' + location.pathname : '');
    let state = { customer: '', q: '', source: '', online: false, selected: '' };
    try { Object.assign(state, JSON.parse(sessionStorage.getItem(StateKey) || '{}')); } catch { }
    const checked = new Set();
    const el = (tag, cls, txt) => { const e = document.createElement(tag); if (cls) e.className = cls; if (txt != null) e.textContent = txt; return e; };
    const save = () => { try { sessionStorage.setItem(StateKey, JSON.stringify(state)); } catch { } };

    const visibleDevices = p => p.devices.filter(d => (!state.customer || d.customerId === state.customer) && (!state.online || d.online));
    const customersOf = list => new Set(list.map(d => d.customerId).filter(Boolean)).size;

    function renderList() {
        const list = $('[data-swu-list]');
        list.textContent = '';
        const q = state.q.trim().toLowerCase();
        const rows = programs
            .filter(p => (!state.source || p.kind === state.source) && (!q || p.name.toLowerCase().includes(q) || p.id.toLowerCase().includes(q)))
            .map(p => ({ p, devs: visibleDevices(p) }))
            .filter(x => x.devs.length > 0)
            .sort((a, b) => b.devs.length - a.devs.length || a.p.name.localeCompare(b.p.name, 'de'));
        for (const { p, devs } of rows) {
            const b = el('button', 'swu-item' + (p.package === state.selected ? ' active' : ''));
            b.type = 'button'; b.setAttribute('role', 'option'); b.setAttribute('aria-selected', p.package === state.selected);
            b.append(el('span', 'swu-name', p.name), el('span', 'swu-id mono', p.id));
            const meta = el('span', 'swu-meta');
            meta.append(el('span', 'badge swu-src', p.source.toUpperCase()),
                el('span', 'muted', `${devs.length} ${devs.length === 1 ? 'Gerät' : 'Geräte'}` + (single ? '' : ` · ${customersOf(devs)} ${customersOf(devs) === 1 ? 'Kunde' : 'Kunden'}`)));
            b.append(meta);
            b.addEventListener('click', () => { state.selected = p.package; checked.clear(); save(); renderList(); renderMain(); });
            list.append(b);
        }
        if (!rows.length) list.append(el('p', 'muted swu-none', programs.length ? 'Keine Treffer für diese Filter.' : 'Keine ausstehenden Software-Updates. Die Geräte suchen alle 12 Stunden und melden das Ergebnis gleich danach.'));
    }

    function renderMain() {
        const main = $('[data-swu-main]');
        main.textContent = '';
        const p = programs.find(x => x.package === state.selected);
        const devs = p ? visibleDevices(p) : [];
        if (!p || !devs.length) { main.append(el('p', 'muted swu-empty', 'Software links auswählen, um die betroffenen Geräte zu sehen.')); return; }
        const head = el('div', 'swu-head');
        const title = el('div');
        title.append(el('h2', null, p.name));
        const sub = el('div', 'muted fine');
        sub.append(el('span', 'mono', p.id), document.createTextNode(` · ${p.source} · ${devs.length} ${devs.length === 1 ? 'Gerät' : 'Geräte'}`));
        title.append(sub);
        const run = el('button', 'button'); run.type = 'button';
        head.append(title, run);
        main.append(head);

        const installable = devs.filter(d => d.online && d.canInstall);
        const wrap = el('div', 'table-scroll');
        const table = el('table', 'devices live-table');
        const thead = el('thead'); const hr = el('tr');
        const all = el('input'); all.type = 'checkbox'; all.setAttribute('aria-label', 'Alle auswählbaren Geräte wählen');
        const th0 = el('th', 'sel'); th0.append(all); hr.append(th0);
        for (const t of ['Gerät', ...(single ? [] : ['Kunde']), 'Standort', 'Installiert', 'Verfügbar', 'Status']) hr.append(el('th', null, t));
        thead.append(hr); table.append(thead);
        const tbody = el('tbody');
        const boxes = [];
        for (const d of devs) {
            const tr = el('tr'); tr.dataset.href = '/devices/' + d.id + '?tab=software';
            const td0 = el('td', 'sel');
            const cb = el('input'); cb.type = 'checkbox'; cb.disabled = !(d.online && d.canInstall); cb.checked = checked.has(d.id);
            cb.setAttribute('aria-label', d.name + ' auswählen');
            if (!d.online) cb.title = 'Gerät ist offline'; else if (!d.canInstall) cb.title = 'Keine Berechtigung zum Installieren';
            cb.addEventListener('change', () => { cb.checked ? checked.add(d.id) : checked.delete(d.id); sync(); });
            td0.append(cb); boxes.push([cb, d]);
            const host = el('td', 'host'); const a = el('a', null, d.name); a.href = '/devices/' + d.id; host.append(a);
            const status = el('td'); status.append(el('span', 'status ' + (d.online ? 'online' : 'offline'), d.online ? 'Online' : 'Offline'));
            tr.append(td0, host, ...(single ? [] : [el('td', null, d.customer || 'Nicht zugeordnet')]), el('td', 'muted', d.site || '–'),
                el('td', 'mono fine', d.version || '–'), el('td', 'mono fine swu-new', d.available), status);
            tbody.append(tr);
        }
        table.append(tbody); wrap.append(table); main.append(wrap);
        if (!installable.length) main.append(el('p', 'muted fine swu-note', 'Aktualisieren geht nur auf Geräten, die online sind und für die du „Software installieren“ darfst.'));

        function sync() {
            const n = installable.filter(d => checked.has(d.id)).length;
            run.textContent = n ? `${n} ${n === 1 ? 'Gerät' : 'Geräte'} aktualisieren` : 'Geräte auswählen';
            run.disabled = n === 0;
            all.checked = n > 0 && n === installable.length; all.indeterminate = n > 0 && n < installable.length;
            all.disabled = installable.length === 0;
        }
        all.addEventListener('change', () => {
            for (const d of installable) all.checked ? checked.add(d.id) : checked.delete(d.id);
            for (const [cb, d] of boxes) cb.checked = checked.has(d.id);
            sync();
        });
        run.addEventListener('click', async () => {
            const ids = installable.filter(d => checked.has(d.id)).map(d => d.id);
            if (!ids.length) return;
            if (!await window.bastionConfirm(`„${p.name}“ auf ${ids.length} ${ids.length === 1 ? 'Gerät' : 'Geräten'} auf die neueste Version aktualisieren?`, { ok: 'Aktualisieren' })) return;
            run.disabled = true;
            try {
                const r = await fetch('/software-updates?handler=Upgrade', {
                    method: 'POST', headers: { RequestVerificationToken: token },
                    body: new URLSearchParams({ package: p.package, name: p.name, ids: ids.join(',') })
                });
                if (!r.ok) throw new Error(r.status === 403 ? 'Keine Berechtigung.' : `Fehler ${r.status}`);
                const res = await r.json();
                if (res.started) window.bastionToast(`Aktualisierung auf ${res.started} ${res.started === 1 ? 'Gerät' : 'Geräten'} gestartet. Den Fortschritt siehst du im Reiter „Software“ des Geräts.`, 'ok', 7000);
                for (const f of res.failed) window.bastionToast(`${f.name}: ${f.message}`, 'error', 8000);
                if (res.denied) window.bastionToast(`${res.denied} ${res.denied === 1 ? 'Gerät' : 'Geräte'} übersprungen (keine Berechtigung).`, 'warn');
                checked.clear();
                for (const [cb] of boxes) cb.checked = false;
            } catch (e) {
                window.bastionToast(e.message || 'Aktualisierung fehlgeschlagen.', 'error');
            }
            sync();
        });
        sync();
    }

    const cust = $('[data-swu-customer]'), search = $('[data-swu-search]'), source = $('[data-swu-source]'), online = $('[data-swu-online]');
    if (!cust || ![...cust.options].some(o => o.value === state.customer)) state.customer = '';
    if (![...source.options].some(o => o.value === state.source)) state.source = '';
    if (cust) cust.value = state.customer;
    search.value = state.q; source.value = state.source; online.checked = state.online;
    cust?.addEventListener('change', () => { state.customer = cust.value; save(); renderList(); renderMain(); });
    source.addEventListener('change', () => { state.source = source.value; save(); renderList(); });
    search.addEventListener('input', () => { state.q = search.value; save(); renderList(); });
    online.addEventListener('change', () => { state.online = online.checked; save(); renderList(); renderMain(); });
    renderList(); renderMain();
})();
