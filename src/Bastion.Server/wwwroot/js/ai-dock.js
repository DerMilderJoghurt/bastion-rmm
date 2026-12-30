// KI-Chat an der Seite (ab 0.113.0): dieselbe Seite /assistant, schmal am rechten Rand neben der Seite, auf der man gerade ist. bastionAiDock('#…') öffnet sie, bastionAiDock(null) schließt sie.
(() => {
    'use strict';
    const opener = document.querySelector('[data-ai-dock]');
    if (!opener || location.pathname === '/assistant') return;
    const Open = 'bastion.ai.dock', Last = 'bastion.ai.dock.chat', wide = matchMedia('(min-width: 1100px)');
    const store = (where, key, value) => { try { if (value === null) where.removeItem(key); else where.setItem(key, value); } catch { /* geht auch ohne */ } };
    const read = (where, key) => { try { return where.getItem(key); } catch { return null; } };
    let dock = null, frame = null;
    function show(hash) {
        if (!wide.matches) { location.href = '/assistant' + (hash || ''); return; }
        if (!dock) {
            dock = window.bastionDom.el('aside', 'ai-dock'); dock.setAttribute('aria-label', 'KI-Chat');
            frame = document.createElement('iframe'); frame.title = 'KI-Chat';
            const last = read(sessionStorage, Last);
            frame.src = '/assistant?side=1' + (hash || (last ? '#' + last : ''));
            dock.append(frame);
            document.body.append(dock);
        } else if (hash) frame.contentWindow.postMessage({ bastionAi: hash }, location.origin);
        document.body.classList.add('ai-docked');
        if (dock.hidden) { dock.hidden = false; if (!hash) frame.contentWindow.bastionAiBack?.(); }
        opener.setAttribute('aria-expanded', 'true');
        store(localStorage, Open, '1');
    }
    function hide() {
        document.body.classList.remove('ai-docked'); if (dock) dock.hidden = true;
        opener.setAttribute('aria-expanded', 'false'); store(localStorage, Open, null);
        // Läuft dort noch eine Antwort, fragt die Seite ab jetzt oft genug nach.
        window.bastionAiNews?.();
    }
    window.bastionAiDock = hash => hash === null ? hide() : show(hash);
    /** Ist dieser Chat gerade neben der Seite zu sehen, braucht es keine Meldung. */
    window.bastionAiOpen = id => !!dock && !dock.hidden && frame.contentWindow?.bastionAiOpen?.(id);
    const plain = e => e.button === 0 && !e.ctrlKey && !e.metaKey && !e.shiftKey && !e.altKey;
    opener.addEventListener('click', e => { if (!plain(e) || !wide.matches) return; e.preventDefault(); if (dock && !dock.hidden) hide(); else show(); });
    document.addEventListener('click', e => {
        const a = e.target.closest?.('a[href^="/assistant#ask="]');
        if (!a || !plain(e) || !wide.matches || e.defaultPrevented) return;
        e.preventDefault(); show(a.getAttribute('href').slice('/assistant'.length));
    });
    window.addEventListener('message', e => {
        if (e.origin !== location.origin || !frame || e.source !== frame.contentWindow) return;
        if (e.data?.bastionAi === 'close') { hide(); opener.focus(); }
        else if (e.data?.bastionAi === 'news') window.bastionAiNews?.();
        else if (e.data?.bastionAi === 'chat') store(sessionStorage, Last, e.data.id || null);
    });
    if (read(localStorage, Open) && wide.matches) (window.requestIdleCallback || setTimeout)(() => { if (!dock) show(); });
})();
