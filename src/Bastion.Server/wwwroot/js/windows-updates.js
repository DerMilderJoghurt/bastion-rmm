// Kundenseite, Reiter „Updates“ > „Windows Updates“ (ab 0.44.0): Filter, Sortierung, Auswahl und Installation.
(() => {
    const root = document.querySelector('[data-wu]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const Severity = { Critical: ['Kritisch', 4, 'bad'], Important: ['Wichtig', 3, 'warn'], Moderate: ['Mittel', 2, ''], Low: ['Niedrig', 1, ''] };
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const canInstall = root.dataset.canInstall === '1';
    // Normal steht das Wichtigste vorn. Alles andere sortiert der Spaltenkopf, siehe sort.js.
    const read = list => (list || []).map(u => ({ ...u, key: u.deviceId + '|' + u.id, rank: Severity[u.severity]?.[1] ?? 0 }))
        .sort((a, b) => b.rank - a.rank || a.device.localeCompare(b.device, bastionLang.numbers, { numeric: true }) || a.title.localeCompare(b.title, bastionLang.numbers));
    let rows = read(JSON.parse(document.getElementById('wu-data').textContent || '[]'));
    bastionFresh.data('#wu-data', list => { rows = read(list); cf.refresh?.(); render(); });
    const checked = new Set();
    let shown = [], page = [];
    const el = (tag, cls, txt) => { const e = document.createElement(tag); if (cls) e.className = cls; if (txt != null) e.textContent = txt; return e; };
    const bytes = n => {
        if (!(n > 0)) return '–';
        const units = ['B', 'KB', 'MB', 'GB'];
        let i = 0;
        while (n >= 1024 && i < 3) { n /= 1024; i++; }
        return n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: n < 10 && i > 1 ? 1 : 0 }) + ' ' + units[i];
    };
    /** Windows nennt nur, was höchstens geladen wird. Unbrauchbare Angaben lässt der Server weg (UpdateSizes.cs). */
    function size(u) {
        const td = el('td', null, u.size > 0 ? `max. ${bytes(u.size)}` : '–');
        td.dataset.tip = u.size > 0 ? 'So viel lädt Windows höchstens. Oft ist es weniger.' : 'Windows nennt für dieses Update keine brauchbare Größe.';
        return td;
    }
    window.bastionSort.values(root.querySelector('table'), (u, key) => u[key] ?? '', { rank: 'rank' });

    const foot = window.bastionPaging.footerAfter(root.querySelector('.table-scroll'), 'windows-updates', () => render());
    const restart = () => { foot.reset(); render(); };

    function sync() {
        const count = shown.filter(u => checked.has(u.key)).length;
        const picked = page.filter(u => checked.has(u.key)).length, free = page.length;
        const all = $('[data-wu-all]'), run = $('[data-wu-install]');
        if (all) { all.checked = picked > 0 && picked === free; all.indeterminate = picked > 0 && picked < free; all.disabled = free === 0; }
        if (run) { run.textContent = `Ausgewählte installieren (${count})`; run.disabled = count === 0; }
    }
    const cf = window.bastionFilter.attach(root.querySelector('table'), { items: matches, row, change: restart });
    function matches() {
        const q = $('[data-wu-search]').value.trim().toLowerCase(), cls = $('[data-wu-class]').value, dev = $('[data-wu-device]').value, cat = $('[data-wu-category]').value;
        const has = window.bastionPick.has;
        return rows.filter(u => has(cls, u.class) && has(dev, u.deviceId) && has(cat, u.category)
            && (!q || [u.title, u.kb, u.device].some(v => (v || '').toLowerCase().includes(q))));
    }
    function row(u) {
        const tr = el('tr'), sel = el('td', 'sel');
        tr.sortItem = u;
        const href = '/devices/' + encodeURIComponent(u.deviceId) + '?tab=updates';
        tr.dataset.href = href;
        if (canInstall) {
            const cb = el('input');
            cb.type = 'checkbox'; cb.checked = checked.has(u.key);
            cb.setAttribute('aria-label', `${u.title} auf ${u.device} auswählen`);
            if (!u.online) cb.title = 'Gerät ist offline, die Installation wird vorgemerkt';
            cb.addEventListener('change', () => { cb.checked ? checked.add(u.key) : checked.delete(u.key); sync(); });
            sel.append(cb);
        }
        const host = el('td', 'host'), link = el('a', null, u.device);
        link.href = href; host.append(link);
        const title = el('td', 'wu-title', u.title); title.title = u.title;
        const sev = el('td'), s = Severity[u.severity];
        sev.append(s ? el('span', 'badge ' + s[2], s[0]) : '–');
        const reboot = el('td');
        reboot.append(u.reboot ? el('span', 'badge warn', 'Möglich') : '–');
        tr.append(sel, host, el('td', null, u.class), title, el('td', 'mono', u.kb || '–'), sev, el('td', null, u.category || '–'), size(u), reboot);
        return tr;
    }
    function render() {
        shown = cf.apply(matches());
        page = foot.slice(shown);
        // Weggefiltertes wird abgewählt. Auswahl auf anderen Seiten bleibt und zählt am Knopf mit.
        const keys = new Set(shown.map(u => u.key));
        for (const k of [...checked]) if (!keys.has(k)) checked.delete(k);
        const body = $('[data-wu-rows]');
        body.replaceChildren(...page.map(row));
        if (!shown.length) {
            const tr = el('tr'), td = el('td', 'empty-row', rows.length ? 'Keine Treffer für diese Filter.' : 'Keine ausstehenden Windows-Updates gemeldet.');
            td.colSpan = 9; tr.append(td); body.append(tr);
        }
        $('[data-wu-count]').textContent = `${shown.length} ${shown.length === 1 ? 'ausstehendes Update' : 'ausstehende Updates'}`;
        sync();
    }

    $('[data-wu-search]').addEventListener('input', restart);
    for (const s of ['class', 'device', 'category']) $(`[data-wu-${s}]`).addEventListener('change', restart);
    $('[data-wu-all]')?.addEventListener('change', e => {
        for (const u of page) e.target.checked ? checked.add(u.key) : checked.delete(u.key);
        render();
    });
    $('[data-wu-install]')?.addEventListener('click', async () => {
        const items = shown.filter(u => checked.has(u.key));
        const devices = new Set(items.map(u => u.deviceId)).size;
        if (!items.length || !await window.bastionConfirm(`${items.length} ${items.length === 1 ? 'Update' : 'Updates'} auf ${devices} ${devices === 1 ? 'Gerät' : 'Geräten'} jetzt installieren? Die Geräte starten danach nicht von selbst neu.`, { ok: 'Installieren' })) return;
        const run = $('[data-wu-install]');
        run.disabled = true;
        try {
            const r = await fetch(root.dataset.url + '?handler=InstallUpdates', {
                method: 'POST', headers: { RequestVerificationToken: token }, body: new URLSearchParams({ items: items.map(u => u.key).join('\n') })
            });
            if (!r.ok) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
            const res = await r.json();
            if (res.started) window.bastionToast(`Installation auf ${res.started} ${res.started === 1 ? 'Gerät' : 'Geräten'} gestartet. Den Fortschritt siehst du im Reiter „Updates“ des Geräts.`, 'ok', 7000);
            if (res.waiting) window.bastionToast(`${res.waiting} ${res.waiting === 1 ? 'Gerät ist' : 'Geräte sind'} offline, die Installation ist dort vorgemerkt.`, 'info', 7000);
            for (const f of res.failed) window.bastionToast(`${f.name}: ${f.message}`, 'error', 8000);
            checked.clear();
        } catch (e) {
            window.bastionToast(e.message || 'Installation fehlgeschlagen.', 'error');
        }
        render();
    });
    render();
})();
