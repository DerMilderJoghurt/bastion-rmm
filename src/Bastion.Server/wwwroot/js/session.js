// Hält die Anmeldung im Blick (ab 0.68.8) und meldet dem Server, ob hier noch jemand arbeitet (ab 0.70.3). Endet sie, geht es zur Anmeldung und von
// dort zurück. Wurde Bastion nur neu gestartet und hat jemand gerade etwas eingegeben, bleibt die Seite mit einem Hinweis stehen.
(() => {
    'use strict';
    const top = window === window.top, tab = Math.random().toString(36).slice(2) + Date.now().toString(36);
    const channel = 'BroadcastChannel' in window ? new BroadcastChannel('bastion-session') : null;
    let typed = false, over = false, timer = 0, input = Date.now(), warning = null, watching = false;
    document.addEventListener('input', e => { if (e.isTrusted && !e.target.matches('[type="search"], [data-live-filter]')) typed = true; }, true);
    document.addEventListener('submit', () => { typed = false; }, true);
    // Eine Eingabe ist nur, was ein Mensch tut. Seiten, die sich selbst auffrischen, zählen nicht.
    for (const type of ['pointerdown', 'pointermove', 'keydown', 'wheel', 'touchstart']) document.addEventListener(type, e => { if (e.isTrusted && !warning) input = Date.now(); }, { capture: true, passive: true });

    const body = more => JSON.stringify({ tab, idle: Math.round((Date.now() - input) / 1000), ...more });
    const post = (path, text) => fetch('/api/session/' + path, { method: 'POST', cache: 'no-store', keepalive: true, headers: { 'Content-Type': 'text/plain' }, body: text });
    const plan = seconds => { clearTimeout(timer); timer = setTimeout(check, Math.max(1, seconds) * 1000); };
    async function check() {
        clearTimeout(timer);
        if (over) return;
        let next = 30;
        try {
            // Gesperrt, aber der Server war da nicht erreichbar: nachholen.
            const r = localLock() ? await post('lock', '{}') : await post('alive', body(warning ? { idle: null } : {}));
            if (r.status === 401) { ended((await r.json().catch(() => null))?.reason); return; }
            localLock(null);
            if (r.ok && r.status === 200) {
                const { left, watchLock } = await r.json();
                if (watchLock && top) watch();
                if (left != null && left <= 65) warn(left); else unwarn();
                next = warning ? 5 : left == null ? 30 : Math.min(30, left - 60);
            }
        } catch { /* Server startet gerade oder das Netz ist weg, nächster Versuch */ }
        plan(next);
    }

    // ---- Eine Minute vorher ----
    function warn(left) {
        if (!top) return;
        const until = Date.now() + left * 1000;
        if (warning) { warning.until = until; return; }
        const d = document.createElement('dialog'), h = document.createElement('h2'), p = document.createElement('p'), actions = document.createElement('div'), out = document.createElement('button'), stay = document.createElement('button');
        d.className = 'modal session-warn'; d.dataset.once = ''; d.dataset.noDraft = ''; d.setAttribute('role', 'alertdialog');
        h.textContent = 'Bist du noch da?'; actions.className = 'modal-actions';
        out.type = stay.type = 'button'; out.className = 'button secondary'; stay.className = 'button'; out.textContent = 'Jetzt abmelden'; stay.textContent = 'Angemeldet bleiben';
        const inner = document.createElement('div'); inner.className = 'modal-body';
        const head = document.createElement('div'); head.className = 'modal-head'; head.append(h);
        actions.append(out, stay); inner.append(head, p, actions); d.append(inner);
        const show = () => { const s = Math.max(0, Math.ceil((warning.until - Date.now()) / 1000)); p.textContent = s ? `Hier gab es länger keine Eingabe. Bastion meldet dich in ${s} ${s === 1 ? 'Sekunde' : 'Sekunden'} ab.` : 'Bastion meldet dich ab …'; if (!s) check(); };
        warning = { d, until, tick: setInterval(show, 1000) };
        stay.addEventListener('click', () => { stayed(); channel?.postMessage({ stay: true }); });
        out.addEventListener('click', () => { const f = document.createElement('form'); f.method = 'post'; f.action = '/logout'; document.body.append(f); f.submit(); });
        // Esc und der Klick daneben heißen auch: Ich bin da.
        d.addEventListener('close', () => { if (warning?.d === d) { stayed(); channel?.postMessage({ stay: true }); } });
        document.body.append(d); show(); d.showModal(); stay.focus();
    }
    function unwarn() { if (!warning) return; const { d, tick } = warning; clearInterval(tick); warning = null; d.close(); d.remove(); }
    function stayed() { unwarn(); input = Date.now(); check(); }

    // ---- PC gesperrt: nur Chrome und Edge über HTTPS, und nur mit Erlaubnis ----
    function localLock(set) { try { if (set === undefined) return localStorage.getItem('bastion-locked'); set ? localStorage.setItem('bastion-locked', set) : localStorage.removeItem('bastion-locked'); } catch { /* ohne Speicher geht es auch */ } }
    const lock = window.bastionLock = {
        /** 'granted' | 'prompt' | 'denied' | 'missing' */
        async state() {
            if (!('IdleDetector' in window)) return 'missing';
            try { return (await navigator.permissions.query({ name: 'idle-detection' })).state; } catch { return 'prompt'; }
        },
        async ask() { try { await IdleDetector.requestPermission(); } catch { /* abgelehnt */ } const s = await lock.state(); if (s === 'granted') watch(); return s; },
    };
    async function watch() {
        if (watching) return;
        watching = true;
        const state = await lock.state();
        if (state !== 'granted') {
            watching = false;
            let told; try { told = sessionStorage.getItem('bastion-lock-told'); sessionStorage.setItem('bastion-lock-told', '1'); } catch { told = '1'; }
            if (!told && state === 'prompt' && !location.pathname.startsWith('/account')) window.bastionToast?.('Damit Bastion dich beim Sperren des PCs abmelden kann, braucht dieser Browser deine Erlaubnis. Die gibst du unter „Mein Konto“.', 'info');
            return;
        }
        try {
            const detector = new IdleDetector();
            detector.addEventListener('change', async () => {
                if (detector.screenState !== 'locked' || over) return;
                localLock('1');
                try { const r = await post('lock', '{}'); localLock(null); if (r.status === 401) ended('lock'); } catch { /* beim nächsten Lebenszeichen */ }
            });
            await detector.start({ threshold: 60000 });
        } catch { watching = false; }
    }

    // ---- Ende ----
    const Quick = ['idle', 'close', 'lock', 'revoked', 'changed'];
    function ended(reason) {
        // Die Wartung startet Bastion gerade selbst neu und zeigt dazu ihr eigenes Fenster.
        if (over || window.bastionLeaving) return;
        over = true; clearTimeout(timer); unwarn(); localLock(null);
        channel?.postMessage({ ended: reason || 'other' });
        if (!top) return;
        if (Quick.includes(reason)) { location.replace(`/login?why=${reason}&ReturnUrl=${encodeURIComponent(location.pathname + location.search)}`); return; }
        if (!typed) { location.reload(); return; }
        const bar = document.createElement('div');
        bar.className = 'session-bar'; bar.setAttribute('role', 'alert');
        const text = document.createElement('span'), button = document.createElement('button');
        text.textContent = 'Du bist abgemeldet, zum Beispiel weil Bastion neu gestartet wurde. Was du gerade eingegeben hast, ist noch nicht gespeichert.';
        button.type = 'button'; button.className = 'button small'; button.textContent = 'Neu anmelden';
        button.addEventListener('click', () => location.reload());
        bar.append(text, button);
        document.body.append(bar);
    }
    channel?.addEventListener('message', e => { if (e.data?.ended) ended(e.data.ended); else if (e.data?.stay && warning) { unwarn(); input = Date.now(); check(); } });
    document.addEventListener('visibilitychange', () => { if (!document.hidden) check(); });
    addEventListener('pagehide', () => { if (!over) navigator.sendBeacon('/api/session/alive', body({ bye: true })); });
    // „Zurück“ holt eine Seite manchmal fertig aus dem Speicher des Browsers. Nach dem Abmelden darf sie nicht noch einmal zu sehen sein.
    addEventListener('pageshow', async e => {
        if (!e.persisted) return;
        const page = document.documentElement;
        page.style.visibility = 'hidden';
        try { if ((await fetch('/api/session', { cache: 'no-store' })).status === 401) { typed = false; location.reload(); return; } } catch { /* Server nicht erreichbar */ }
        page.style.visibility = '';
        over = false; check();
    });
    check();
})();
