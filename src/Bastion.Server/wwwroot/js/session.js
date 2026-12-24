// Bemerkt, dass die Anmeldung nicht mehr gilt (ab 0.68.8), zum Beispiel weil Bastion neu gestartet oder aktualisiert wurde. Die Seite lädt dann neu,
// das führt zur Anmeldung und von dort zurück. Hat jemand gerade etwas eingegeben, bleibt sie mit einem Hinweis stehen, damit nichts verloren geht.
(() => {
    'use strict';
    let typed = false, bar = null, timer = 0;
    document.addEventListener('input', e => { if (e.isTrusted && !e.target.matches('[type="search"], [data-live-filter]')) typed = true; }, true);
    document.addEventListener('submit', () => { typed = false; }, true);
    async function check() {
        clearTimeout(timer);
        if (!document.hidden && !bar) {
            try { if ((await fetch('/api/session', { cache: 'no-store' })).status === 401) ended(); } catch { /* Server startet gerade, nächster Versuch */ }
        }
        timer = setTimeout(check, 30000);
    }
    function ended() {
        if (!typed) { location.reload(); return; }
        bar = document.createElement('div');
        bar.className = 'session-bar'; bar.setAttribute('role', 'alert');
        const text = document.createElement('span'), button = document.createElement('button');
        text.textContent = 'Du bist abgemeldet, zum Beispiel weil Bastion neu gestartet wurde. Was du gerade eingegeben hast, ist noch nicht gespeichert.';
        button.type = 'button'; button.className = 'button small'; button.textContent = 'Neu anmelden';
        button.addEventListener('click', () => location.reload());
        bar.append(text, button);
        document.body.append(bar);
    }
    document.addEventListener('visibilitychange', () => { if (!document.hidden) check(); });
    // „Zurück“ holt eine Seite manchmal fertig aus dem Speicher des Browsers. Nach dem Abmelden darf sie nicht noch einmal zu sehen sein.
    addEventListener('pageshow', async e => {
        if (!e.persisted) return;
        const page = document.documentElement;
        page.style.visibility = 'hidden';
        try { if ((await fetch('/api/session', { cache: 'no-store' })).status === 401) { typed = false; location.reload(); return; } } catch { /* Server nicht erreichbar */ }
        page.style.visibility = '';
    });
    timer = setTimeout(check, 30000);
})();
