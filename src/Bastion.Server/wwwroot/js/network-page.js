// Seite eines Netzwerkgeräts (ab 0.66.0): Werte nachladen, „Jetzt aktualisieren“, Netzwerkverkehr je Schnittstelle.
(() => {
    'use strict';
    const page = document.querySelector('[data-net-page]');
    if (!page) return;
    const $ = s => page.querySelector(s), base = location.pathname;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

    // ---- Werte alle 30 Sekunden erneuern, ohne die Seite neu zu laden ----
    async function reload() {
        try {
            const r = await fetch(`${base}?live=true`, { cache: 'no-store' });
            if (!r.ok || r.redirected) return;
            const fresh = new DOMParser().parseFromString(await r.text(), 'text/html');
            const parts = [...page.querySelectorAll('[data-live]')], next = name => fresh.querySelector(`[data-live="${name}"]`);
            // Mit den ersten Daten kommen ganze Bereiche dazu, dafür braucht es die Seite neu.
            if (fresh.querySelectorAll('[data-live]').length !== parts.length || (fresh.querySelector('[data-net-traffic]')?.hidden === false && $('[data-net-traffic]')?.hidden)) { location.reload(); return; }
            for (const part of parts) { const n = next(part.dataset.live); if (part.innerHTML !== n.innerHTML) part.innerHTML = n.innerHTML; }
        } catch { /* nächster Versuch in 30 Sekunden */ }
    }
    const busy = () => document.hidden || running || document.querySelector('dialog[open], details.menu[open]') || $('[data-notes-form]')?.hidden === false || document.activeElement?.matches('input, textarea');
    setInterval(() => { if (!busy()) { reload(); traffic(); } }, 30000);

    document.querySelectorAll('[data-open-dialog]').forEach(b => b.addEventListener('click', () => document.getElementById(b.dataset.openDialog)?.showModal()));

    $('[data-net-refresh]').addEventListener('click', async e => {
        const b = e.currentTarget, body = new URLSearchParams({ __RequestVerificationToken: $('input[name="__RequestVerificationToken"]').value });
        b.disabled = true;
        b.classList.add('busy');
        let r;
        try {
            const res = await fetch(`${base}?handler=Refresh`, { method: 'POST', body });
            r = res.ok && !res.redirected ? await res.json() : { ok: false, message: `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
        window.bastionToast(r.message, r.ok ? 'ok' : 'error');
        await reload();
        await traffic();
        b.disabled = false;
        b.classList.remove('busy');
    });

    // ---- Router steuern (ab 0.66.0) ----
    const token = () => $('input[name="__RequestVerificationToken"]').value;
    async function send(handler, values) {
        const body = new URLSearchParams({ __RequestVerificationToken: token() });
        for (const [k, v] of Object.entries(values)) if (v != null) body.set(k, v);
        try {
            const r = await fetch(`${base}?handler=${handler}`, { method: 'POST', body });
            if (!r.ok || r.redirected) return { state: 'failed', message: r.status === 403 ? 'Dafür fehlt dir das Recht.' : `Fehler ${r.status}` };
            if (!r.headers.get('content-type')?.includes('octet-stream')) return await r.json();
            const a = el('a');
            a.href = URL.createObjectURL(await r.blob());
            a.download = /filename="?([^";]+)"?/.exec(r.headers.get('content-disposition') ?? '')?.[1] ?? 'router.export';
            a.click();
            setTimeout(() => URL.revokeObjectURL(a.href), 60000);
            return { state: 'done', message: 'Die Sicherung ist heruntergeladen.' };
        } catch { return { state: 'failed', message: 'Bastion ist nicht erreichbar.' }; }
    }
    /** Wartet, bis jemand am Router bestätigt, abbricht oder die Zeit abläuft. */
    async function confirmed(first) {
        const box = $('[data-router-confirm]'), stop = box.querySelector('[data-router-cancel]');
        box.querySelector('[data-router-methods]').replaceChildren(...(first.methods ?? []).map(m => el('li', null, m.startsWith('dtmf;')
            ? `An einem Telefon am Router ${m.slice(5)} wählen` : 'Eine beliebige Taste am Router drücken')));
        let cancel = false, wake = () => {};
        const abort = e => { e.preventDefault(); cancel = true; stop.disabled = true; wake(); };
        stop.disabled = false;
        stop.addEventListener('click', abort);
        box.addEventListener('cancel', abort);
        box.showModal();
        let r;
        do {
            if (!cancel) await new Promise(done => { wake = done; setTimeout(done, 3000); });
            r = await send('Confirm', { pending: first.pending, cancel });
        } while (r.state === 'waiting');
        stop.removeEventListener('click', abort);
        box.removeEventListener('cancel', abort);
        box.close();
        return r;
    }
    let running = false;
    async function control(values, button) {
        if (running) { window.bastionToast('Es läuft noch eine Aktion.', 'error'); return; }
        running = true;
        button.disabled = true;
        button.classList.add('busy');
        try {
            let r = await send('Control', values);
            if (r.state === 'confirm') r = await confirmed(r);
            window.bastionToast(r.message, r.state === 'done' ? 'ok' : 'error');
            await reload();
        } finally {
            running = false;
            button.disabled = false;
            button.classList.remove('busy');
        }
    }
    page.addEventListener('click', async e => {
        const act = e.target.closest('[data-router-act]'), open = e.target.closest('[data-router-dialog]');
        if (open) { const d = $(`[data-router-form="${open.dataset.routerDialog}"]`); d.querySelector('form').reset(); d.querySelector('[data-router-error]').hidden = true; target(); d.showModal(); }
        if (!act) return;
        const { routerAsk, routerDanger } = act.dataset;
        if (routerAsk && !await window.bastionConfirm(routerAsk, { danger: !!routerDanger, ok: act.textContent })) return;
        await control(JSON.parse(act.dataset.routerAct), act);
    });
    /** Das Feld für die Adresse gibt es nur bei „Andere IP-Adresse …“. */
    function target() {
        const select = $('[data-forward-target]'), box = $('[data-forward-ip]');
        if (!select) return;
        box.hidden = select.value !== 'other';
        box.querySelector('input').disabled = box.hidden;
    }
    $('[data-forward-target]')?.addEventListener('change', () => { target(); if (!$('[data-forward-ip]').hidden) $('[data-forward-ip] input').focus(); });
    page.querySelectorAll('[data-router-form]').forEach(d => {
        d.querySelectorAll('[data-net-close]').forEach(b => b.addEventListener('click', () => d.close()));
        d.querySelector('form').addEventListener('submit', e => {
            e.preventDefault();
            const values = Object.fromEntries(new FormData(e.target)), error = d.querySelector('[data-router-error]');
            if (values.repeat != null && values.repeat !== values.password) { error.textContent = 'Die Kennwörter sind nicht gleich.'; error.hidden = false; return; }
            delete values.repeat;
            if (values.client === 'other') values.client = values.address;
            delete values.address;
            const kind = d.dataset.routerForm;
            e.target.reset();
            d.close();
            control({ action: kind === 'backup' ? 'backup' : 'forward.add', ...values }, $(`[data-router-dialog="${kind}"]`));
        });
    });

    // ---- Notizen und Entfernen ----
    const view = $('[data-notes-view]'), notes = $('[data-notes-form]');
    const editNotes = () => { view.hidden = true; notes.hidden = false; notes.querySelector('textarea').focus(); };
    $('[data-edit-notes]')?.addEventListener('click', editNotes);
    notes.addEventListener('bastion:restored', editNotes);
    $('[data-cancel-notes]').addEventListener('click', () => { notes.reset(); notes.hidden = true; view.hidden = false; });
    const dialog = $('[data-net-remove-dialog]');
    if (dialog) {
        const word = dialog.querySelector('[data-net-word]');
        $('[data-net-remove]').addEventListener('click', () => dialog.showModal());
        dialog.querySelectorAll('[data-net-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
        word.addEventListener('input', () => { dialog.querySelector('[type=submit]').disabled = word.value.trim().toLowerCase() !== word.dataset.netWord.toLowerCase(); });
    }

    // ---- Netzwerkverkehr: zwei Linien auf einer Achse ----
    const chart = $('[data-net-chart]');
    const NS = 'http://www.w3.org/2000/svg';
    const svgEl = (tag, attrs) => { const e = document.createElementNS(NS, tag); for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v); return e; };
    const Units = [[1e9, 'Gbit/s'], [1e6, 'Mbit/s'], [1e3, 'kbit/s'], [1, 'bit/s']];
    const unitOf = max => Units.find(([size]) => max >= size) ?? Units[3];
    const rate = bits => { const [size, unit] = unitOf(bits); return `${(bits / size).toLocaleString(bastionLang.numbers, { maximumFractionDigits: size >= 1e6 ? 1 : 0 })} ${unit}`; };
    let data = null, asked = 0;
    async function traffic() {
        if (!chart || $('[data-net-traffic]').hidden) return;
        const mine = ++asked;
        try {
            const r = await fetch(`${base}?handler=Traffic&index=${$('[data-net-interface]').value}&hours=${$('[data-net-hours]').value}`, { cache: 'no-store' });
            if (!r.ok || r.redirected || mine !== asked) return;
            data = await r.json();
        } catch { return; }
        if (mine === asked) draw();
    }
    function draw() {
        const svg = chart.querySelector('svg'), tip = chart.querySelector('.chart-tip'), empty = $('[data-net-empty]'), points = data.points, long = data.to - data.from > 36 * 3600000;
        const time = t => new Date(t).toLocaleString(bastionLang.dates, long ? { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' } : { hour: '2-digit', minute: '2-digit' });
        const few = !points.length;
        chart.hidden = few; empty.hidden = !few;
        empty.textContent = 'Noch kein Verlauf. Er entsteht aus zwei aufeinanderfolgenden Abfragen.';
        $('[data-net-rows]').replaceChildren(...[...points].reverse().map(([t, i, o]) => { const tr = el('tr'); tr.append(el('td', 'nowrap', time(t)), el('td', null, rate(i)), el('td', null, rate(o))); return tr; }));
        $('[data-net-peak]').textContent = few ? '' : `Höchstwert: ↓ ${rate(Math.max(...points.map(p => p[1])))} · ↑ ${rate(Math.max(...points.map(p => p[2])))}`;
        if (few) return;
        const max = Math.max(1000, ...points.map(p => Math.max(p[1], p[2]))), [size, unit] = unitOf(max);
        const W = chart.clientWidth - 24, H = 220, L = 74, R = 12, T = 12, B = 26;
        // Runde Skala: 1, 2 oder 5 mal Zehnerpotenz, höchstens fünf Linien.
        const raw = max / size / 4, pow = 10 ** Math.floor(Math.log10(raw)), step = [1, 2, 5, 10].map(f => f * pow).find(s => s >= raw), top = Math.ceil(max / size / step) * step * size;
        const x = t => L + (W - L - R) * (t - data.from) / (data.to - data.from), y = v => T + (H - T - B) * (1 - v / top);
        svg.setAttribute('viewBox', `0 0 ${W} ${H}`); svg.style.height = H + 'px';
        svg.textContent = '';
        for (let v = 0; v <= top * 1.001; v += step * size) {
            svg.append(svgEl('line', { x1: L, x2: W - R, y1: y(v), y2: y(v), class: 'grid' }));
            const t = svgEl('text', { x: L - 8, y: y(v) + 4, class: 'axis', 'text-anchor': 'end' });
            t.textContent = `${(v / size).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 2 })} ${unit}`; svg.append(t);
        }
        const marks = W < 560 ? 3 : 6;
        for (let k = 0; k <= marks; k++) {
            const at = data.from + (data.to - data.from) * k / marks, t = svgEl('text', { x: x(at), y: H - 6, class: 'axis', 'text-anchor': k === 0 ? 'start' : k === marks ? 'end' : 'middle' });
            t.textContent = long ? new Date(at).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit' }) : time(at); svg.append(t);
        }
        // Fehlt eine Abfrage, bricht die Linie ab, statt eine Lücke zu überbrücken.
        const Series = [[1, 'net-in', 'Eingehend'], [2, 'net-out', 'Ausgehend']];
        const starts = points.map((p, i) => !i || p[0] - points[i - 1][0] > data.every * 2.5);
        for (const [n, cls] of Series) {
            svg.append(svgEl('path', { d: points.map((p, i) => `${starts[i] ? 'M' : 'L'}${x(p[0]).toFixed(1)},${y(p[n]).toFixed(1)}`).join(''), class: 'line ' + cls }));
            points.forEach((p, i) => { if (starts[i] && (i === points.length - 1 || starts[i + 1])) svg.append(svgEl('circle', { cx: x(p[0]), cy: y(p[n]), r: 4, class: 'dot ' + cls })); });
        }
        const cross = svgEl('line', { y1: T, y2: H - B, class: 'cross', visibility: 'hidden' }), dots = Series.map(([, cls]) => svgEl('circle', { r: 5, class: 'dot ' + cls, visibility: 'hidden' }));
        const hit = svgEl('rect', { x: L, y: 0, width: Math.max(1, W - L - R), height: H, fill: 'transparent' });
        svg.append(cross, ...dots, hit);
        hit.addEventListener('mousemove', e => {
            const r = svg.getBoundingClientRect(), at = data.from + ((e.clientX - r.left) - L) / (W - L - R) * (data.to - data.from);
            const p = points.reduce((a, b) => Math.abs(b[0] - at) < Math.abs(a[0] - at) ? b : a), xx = x(p[0]);
            for (const [k, v] of [['x1', xx], ['x2', xx], ['visibility', 'visible']]) cross.setAttribute(k, v);
            dots.forEach((dot, i) => { for (const [k, v] of [['cx', xx], ['cy', y(p[i + 1])], ['visibility', 'visible']]) dot.setAttribute(k, v); });
            tip.replaceChildren(el('div', 'chart-tip-head', `${time(p[0])} Uhr`), ...Series.map(([n, cls, label]) => { const row = el('div'); row.append(el('span', 'legend-dot ' + cls), ` ${label}: ${rate(p[n])}`); return row; }));
            tip.hidden = false;
            tip.style.left = (xx + 24 + tip.offsetWidth > W ? xx - tip.offsetWidth : xx + 24) + 'px'; tip.style.top = '16px';
        });
        hit.addEventListener('mouseleave', () => { tip.hidden = true; [cross, ...dots].forEach(s => s.setAttribute('visibility', 'hidden')); });
    }
    if (chart) {
        for (const s of ['[data-net-interface]', '[data-net-hours]']) $(s).addEventListener('change', traffic);
        let resize = 0;
        addEventListener('resize', () => { clearTimeout(resize); resize = setTimeout(() => { if (data) draw(); }, 150); });
        traffic();
    }
    // Frisch angelegt läuft die erste Abfrage noch: nicht erst nach 30 Sekunden nachsehen.
    if ($('[data-live="status"] .status.unknown')) for (const s of [4, 12]) setTimeout(() => { if (!busy()) reload(); }, s * 1000);
})();
