// Fenster ohne eigene Verbindung melden, dass sie noch offen sind (ab 0.70.3, Activity Feed → „Zeiten“).
(() => {
    'use strict';
    const id = document.querySelector('[data-work]')?.dataset.work;
    if (!id || /^[0-]+$/.test(id)) return;
    const send = bye => fetch('/api/worktime', { method: 'POST', keepalive: true, headers: { 'Content-Type': 'text/plain' }, body: JSON.stringify({ id, bye }) }).then(r => { if (r.status === 404) clearInterval(timer); }).catch(() => {});
    const timer = setInterval(() => send(false), 30000);
    addEventListener('pagehide', () => { clearInterval(timer); send(true); });
})();
