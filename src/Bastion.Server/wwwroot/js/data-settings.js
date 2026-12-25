// Einstellungen „Daten & Aufbewahrung“ (ab 0.69.0).
(() => {
    'use strict';
    const form = document.querySelector('[data-retention]');
    let sure = false;
    form.addEventListener('submit', async e => {
        if (sure) return;
        e.preventDefault();
        e.stopImmediatePropagation();
        try {
            const q = new URLSearchParams({ handler: 'Preview' });
            form.querySelectorAll('select').forEach(s => q.set(s.name, s.value));
            const r = await fetch('?' + q, { cache: 'no-store' });
            if (!r.ok) throw new Error(`Fehler ${r.status}`);
            const list = await r.json();
            if (list.length) {
                const text = list.map(x => `${x.label} auf ${x.to}: ${x.count ? `${x.count.toLocaleString(bastionLang.numbers)} Einträge werden gelöscht` : 'im Moment nichts zu löschen'}.`).join(' ');
                if (!await window.bastionConfirm(text + ' Das lässt sich nicht rückgängig machen.', { title: 'Aufbewahrung kürzen?', ok: 'Kürzen und löschen', danger: true })) return;
            }
            sure = true;
            form.requestSubmit();
        } catch (x) { window.bastionToast(x.message, 'error'); }
    });

    const every = document.querySelector('select[name="every"]'), often = document.querySelector('[data-often]');
    const warn = () => { const n = Number(every.value); often.hidden = !(n > 0 && n < 3); };
    every.addEventListener('change', warn); warn();

    const token = () => document.querySelector('input[name="__RequestVerificationToken"]').value;
    const button = document.querySelector('[data-feeds-refresh]');
    const box = () => document.querySelector('[data-feeds]');
    let fast = 0, timer = null, running = box().dataset.running === '1';
    async function whole() {
        const r = await fetch('?handler=Feeds', { cache: 'no-store' });
        if (r.ok) { const t = document.createElement('template'); t.innerHTML = await r.text(); box().replaceWith(t.content.querySelector('[data-feeds]')); }
    }
    const put = (node, badge, text, extra) => {
        const [b, more] = [node.querySelector('.badge'), node.querySelector('.muted')];
        if (b.textContent !== text) b.textContent = text;
        b.className = 'badge ' + badge;
        if (more.textContent !== (extra || '')) more.textContent = extra || '';
    };
    /** Nur die Zellen ändern, damit Filter, Spalten und Markierungen bleiben. */
    async function reload() {
        clearTimeout(timer);
        if (!document.hidden) try {
            const r = await fetch('?handler=FeedStatus', { cache: 'no-store' });
            if (r.ok) {
                const state = await r.json(), rows = new Map([...box().querySelectorAll('[data-feed]')].map(tr => [tr.dataset.feed, tr]));
                // Neue Quellen oder ein beendeter Lauf: Auch Anzahl und Größe haben sich geändert.
                if (state.rows.some(x => !rows.has(x.name)) || running && !state.running) await whole();
                else for (const x of state.rows) {
                    const tr = rows.get(x.name), status = tr.querySelector('.feed-status'), bar = status.querySelector('.feed-bar'), result = tr.querySelector('[data-feed-result]');
                    put(status, x.badge, x.text, x.detail); status.dataset.filter = x.word;
                    bar.hidden = x.percent == null; bar.firstElementChild.style.width = (x.percent || 0) + '%';
                    const at = tr.querySelector('[data-feed-at]'); if (at.textContent !== x.loaded) at.textContent = x.loaded;
                    put(result, x.resultBadge, x.result, x.error); result.dataset.filter = x.result;
                }
                running = state.running;
            }
        } catch { }
        plan();
    }
    function plan() {
        const busy = running || fast-- > 0;
        button.disabled = running;
        clearTimeout(timer);
        // Auch wenn gerade nichts läuft: Der nächste Lauf kann jederzeit von selbst beginnen.
        timer = setTimeout(reload, busy ? 1500 : 6000);
    }
    document.addEventListener('visibilitychange', () => { if (!document.hidden) reload(); });
    button.addEventListener('click', async () => {
        button.disabled = true;
        try {
            const r = await fetch('?handler=Refresh', { method: 'POST', headers: { RequestVerificationToken: token() } });
            if (!r.ok) throw new Error(`Fehler ${r.status}`);
            const res = await r.json();
            window.bastionToast(res.message, res.ok ? 'ok' : 'warn');
            fast = 3;
        } catch (x) { window.bastionToast(x.message, 'error'); }
        reload();
    });
    plan();
})();
