// Vorgemerkte Aufträge eines Geräts (ab 0.70.4): Schild im Kopf, Liste mit Ergebnis und Zurücknehmen.
(() => {
    'use strict';
    const badge = document.querySelector('[data-queue-open]');
    if (!badge) return;
    const base = badge.dataset.base, token = document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const States = { waiting: ['Wartet', 'maint'], running: ['Läuft', 'maint'], done: ['Erledigt', 'online'], failed: ['Fehlgeschlagen', 'offline'], expired: ['Verfallen', ''], cancelled: ['Zurückgenommen', ''] };
    const open = r => r.state === 'waiting' || r.state === 'running';
    const time = v => v ? new Date(v).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : '–';
    let rows = [], dialog = null, body = null, timer = null, sign = '';

    async function load() {
        clearTimeout(timer);
        try {
            const res = document.hidden ? null : await fetch(`${base}?handler=Queue`, { headers: { Accept: 'application/json' }, cache: 'no-store' });
            if (res?.ok) { rows = await res.json(); draw(); }
        } catch { /* nächster Versuch gleich */ }
        timer = setTimeout(load, dialog?.open || badge.dataset.offline || rows.some(open) ? 4000 : 15000);
    }
    function draw() {
        const n = rows.filter(open).length;
        badge.hidden = !n;
        badge.textContent = `${n} vorgemerkt`;
        badge.dataset.tip = 'Wird ausgeführt, sobald das Gerät online ist. Klick zeigt die Aufträge.';
        const now = JSON.stringify(rows);
        if (!body || now === sign || document.querySelector('.pk-pop')) return;
        sign = now;
        body.replaceChildren(...(rows.length ? rows.map(row) : [none()]));
    }
    function none() {
        const td = el('td', 'muted', 'Nichts vorgemerkt. Änderungen an einem Gerät, das offline ist, stehen hier, bis es sich meldet, und danach 30 Tage mit ihrem Ergebnis.');
        td.colSpan = 7;
        return el('tr', null, td);
    }
    function row(r) {
        const [text, cls] = States[r.state] || [r.state, ''], act = el('td', 'live-actions');
        if (r.state === 'waiting') {
            const b = el('button', 'button secondary small', 'Zurücknehmen');
            b.type = 'button';
            b.addEventListener('click', () => cancel(r, b));
            act.append(window.bastionNeed('devices.view.unqueue', b));
        }
        return el('tr', null, el('td', null, el('span', 'sw-name', r.action), r.details && el('span', 'muted fine queue-details', r.details)), el('td', null, r.user), el('td', 'muted', time(r.at)),
            el('td', 'muted', r.state === 'waiting' ? time(r.expires) : '–'), el('td', null, el('span', `status ${cls}`, text)),
            el('td', 'queue-result', r.message || '–', r.finished && el('span', 'muted fine queue-details', time(r.finished))), act);
    }
    async function cancel(r, button) {
        if (!await window.bastionConfirm(`${r.action}${r.details ? `: ${r.details}` : ''}. Das Gerät führt den Auftrag dann nicht mehr aus.`, { title: 'Auftrag zurücknehmen?', ok: 'Zurücknehmen', danger: true })) return;
        button.disabled = true;
        let answer;
        try {
            const res = await fetch(`${base}?handler=QueueCancel`, { method: 'POST', headers: { RequestVerificationToken: token }, body: new URLSearchParams({ entry: r.id }) });
            answer = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        } catch { answer = { ok: false, message: 'Bastion ist gerade nicht erreichbar.' }; }
        window.bastionToast(answer.message, answer.ok ? 'ok' : 'error');
        button.disabled = false;
        load();
    }
    function show() {
        if (!dialog) {
            const x = el('button', 'icon-button'), table = el('table', 'devices', el('thead', null, el('tr', null, ...['Auftrag', 'Von', 'Vorgemerkt', 'Verfällt', 'Stand', 'Ergebnis', ''].map(t => el('th', null, t)))));
            x.type = 'button'; x.setAttribute('aria-label', 'Schließen');
            x.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg>';
            table.dataset.cols = 'queue'; table.dataset.filterKey = 'queue';
            body = table.appendChild(el('tbody'));
            dialog = el('dialog', 'modal queue-modal', el('div', 'modal-body', el('div', 'modal-head', el('h2', null, `Vorgemerkte Aufträge für ${badge.dataset.name}`), x), el('div', 'table-scroll', table)));
            dialog.setAttribute('aria-label', 'Vorgemerkte Aufträge');
            x.addEventListener('click', () => dialog.close());
            document.body.append(dialog);
        }
        sign = '';
        dialog.showModal();
        draw();
        load();
    }
    badge.addEventListener('click', show);
    bastionFresh.each('[data-queue-show]', b => b.addEventListener('click', () => { b.closest('details')?.removeAttribute('open'); show(); }));
    document.addEventListener('visibilitychange', () => { if (!document.hidden) load(); });
    load();
})();
