// Bastion RMM – Tastenkombinationen für die Fernwartung im Fenster (ab 0.64.0).
// Windows-Taste, Alt+Tab oder Strg+W bekommt eine Webseite nur im Vollbild. Im Fenster hilft „Bastion Connect“ auf dem
// eigenen PC: Es benennt diese Tasten um, solange die Fernwartung die Tastatur hat, und der Browser reicht sie dann durch.
// Ob sie die Tastatur hat, zeigt ein unsichtbares Kennzeichen im Fenstertitel, siehe src/Bastion.Connect/keys.go.
// Mit der Taste F24 meldet sich das Programm zurück. Eine andere Verbindung zwischen beiden gibt es nicht.
window.bastionRemoteKeys = (root, canvas, isOpen) => {
    'use strict';
    const button = root.querySelector('[data-remote-shortcuts]');
    const system = `${navigator.userAgentData?.platform || ''} ${navigator.platform || ''}`;
    if (!button || !/win/i.test(system) || /darwin/i.test(system)) return { hello: () => false };

    const StoreKey = 'bastion-remote-keys', Answer = 1000, Patience = 20000;
    let saved = {};
    try { saved = JSON.parse(localStorage.getItem(StoreKey)) || {}; } catch { }
    if (!/^[0-9a-f]{8}$/.test(saved.code || '')) saved.code = [...crypto.getRandomValues(new Uint8Array(4))].map(b => b.toString(16).padStart(2, '0')).join('');
    const save = () => { try { localStorage.setItem(StoreKey, JSON.stringify(saved)); } catch { } };
    const marker = [...saved.code].map(c => parseInt(c, 16).toString(2).padStart(4, '0')).join('').replace(/0/g, '\u200b').replace(/1/g, '\u200c');
    const title = document.title;
    let marked = false, active = false, timer = 0, opened = false, askUntil = 0;

    function show() {
        button.setAttribute('aria-pressed', String(!!saved.on));
        button.classList.toggle('on', !!saved.on && active);
        button.dataset.tip = !saved.on ? 'Windows-Taste, Alt+Tab, Strg+W und Ähnliches an das Gerät schicken, auch im Fenster'
            : active ? 'Tastenkombinationen gehen an das Gerät, solange du im Bild arbeitest. Klicken zum Ausschalten'
            : 'Tastenkombinationen sind eingeschaltet und gelten, sobald du ins Bild klickst. Klicken zum Ausschalten';
    }
    /** Im Vollbild übernimmt das der Browser selbst. */
    const lockedByBrowser = () => !!document.fullscreenElement && !!navigator.keyboard?.lock;
    function update() {
        const want = !!saved.on && isOpen() && document.hasFocus() && document.activeElement === canvas && !lockedByBrowser();
        if (want === marked) return;
        marked = want;
        document.title = want ? title + marker : title;
        clearTimeout(timer);
        if (!want) active = false;
        else timer = setTimeout(silent, Answer);
        show();
    }
    function open() {
        opened = true;
        askUntil = Date.now() + Patience;
        // In einem eigenen Rahmen, damit die Verbindung der Seite bestehen bleibt.
        const frame = document.createElement('iframe');
        frame.hidden = true;
        frame.src = `bastion-connect://keys?server=${encodeURIComponent(root.dataset.server)}&code=${saved.code}`;
        document.body.append(frame);
        setTimeout(() => frame.remove(), Patience);
    }
    /** Keine Antwort: Das Programm läuft noch nicht oder fehlt. */
    function silent() {
        if (!marked || active) return;
        if (saved.known && !opened) { open(); timer = setTimeout(silent, Answer); return; }
        if (Date.now() < askUntil) { timer = setTimeout(silent, Answer); return; }
        if (askUntil) { askUntil = 0; saved.known = false; save(); missing(); }
    }
    const dialog = root.querySelector('[data-remote-shortcuts-dialog]');
    function missing() { if (!dialog.open) dialog.showModal(); }
    dialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => { dialog.close(); canvas.focus(); }));
    dialog.querySelector('[data-again]').addEventListener('click', () => { dialog.close(); open(); canvas.focus(); });

    button.addEventListener('click', () => {
        saved.on = !saved.on;
        save();
        if (saved.on) open();
        canvas.focus();
        update();
        show();
    });
    canvas.addEventListener('focus', update);
    canvas.addEventListener('blur', update);
    window.addEventListener('focus', update);
    window.addEventListener('blur', update);
    document.addEventListener('visibilitychange', update);
    document.addEventListener('fullscreenchange', update);
    button.hidden = false;
    show();
    return {
        update,
        /** Meldung des Programms? Sie geht nicht an das Gerät. */
        hello(ev) {
            if (!saved.on || ev.code !== 'F24') return false;
            if (ev.type === 'keydown' && marked && !active) {
                active = true;
                askUntil = 0;
                clearTimeout(timer);
                if (!saved.known) { saved.known = true; save(); }
                if (dialog.open) dialog.close();
                show();
            }
            return true;
        },
    };
};
