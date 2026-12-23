// Bastion RMM – Tastenkombinationen für die Fernwartung im Fenster (ab 0.64.0).
// Windows-Taste, Alt+Tab oder Strg+W bekommt eine Webseite nur im Vollbild. Im Fenster hilft „Bastion Connect“ auf dem
// eigenen PC: Es benennt diese Tasten um, solange die Fernwartung die Tastatur hat, und der Browser reicht sie dann durch.
// Ob sie die Tastatur hat, zeigt ein unsichtbares Kennzeichen im Fenstertitel, siehe src/Bastion.Connect/keys.go.
// Ein oder aus steht im Profil (prefs.shortcuts), im Browser nur, was diesen PC betrifft.
// Mit der Taste F24 meldet sich das Programm zurück. Eine andere Verbindung zwischen beiden gibt es nicht.
window.bastionRemoteKeys = (root, canvas, isOpen, prefs, savePrefs, toast) => {
    'use strict';
    const button = root.querySelector('[data-remote-shortcuts]');
    const system = `${navigator.userAgentData?.platform || ''} ${navigator.platform || ''}`;
    if (!button || !/win/i.test(system) || /darwin/i.test(system)) return { hello: () => false };

    const StoreKey = 'bastion-remote-keys', Answer = 1000, Patience = 20000, Pause = 24 * 3600 * 1000;
    let saved = {};
    try { saved = JSON.parse(localStorage.getItem(StoreKey)) || {}; } catch { }
    if (!/^[0-9a-f]{8}$/.test(saved.code || '')) saved.code = [...crypto.getRandomValues(new Uint8Array(4))].map(b => b.toString(16).padStart(2, '0')).join('');
    // Bis 0.64.0 stand der Schalter im Browser.
    if (saved.on && !prefs.shortcuts) { prefs.shortcuts = true; savePrefs(); }
    delete saved.on;
    const save = () => { try { localStorage.setItem(StoreKey, JSON.stringify(saved)); } catch { } };
    save();
    const marker = [...saved.code].map(c => parseInt(c, 16).toString(2).padStart(4, '0')).join('').replace(/0/g, '\u200b').replace(/1/g, '\u200c');
    // Im Overlay zählt der Titel der Seite darunter, nur der steht im Fenstertitel.
    const page = window.bastionOverlay?.self ? window.top.document : document;
    let marked = false, active = false, timer = 0, opened = false, asked = false, askUntil = 0;
    /** Auf diesem PC hat zuletzt kein Programm geantwortet. Einen Tag lang nicht von allein erneut versuchen. */
    const lacking = () => Date.now() - (saved.failed || 0) < Pause;

    function show() {
        button.setAttribute('aria-pressed', String(!!prefs.shortcuts));
        button.classList.toggle('on', !!prefs.shortcuts && active);
        button.dataset.tip = !prefs.shortcuts ? 'Tasten an das Gerät schicken\nWindows-Taste, Alt+Tab, Strg+W und Ähnliches, auch im Fenster'
            : active ? 'Tasten gehen an das Gerät\nSolange du im Bild arbeitest. Klicken zum Ausschalten'
            : lacking() ? 'Bastion Connect fehlt auf diesem PC\nTasten wie die Windows-Taste gehen deshalb nur im Vollbild an das Gerät. Klicken für Hilfe'
            : 'Tasten an das Gerät schicken ist an\nGilt, sobald du ins Bild klickst. Klicken zum Ausschalten';
    }
    /** Im Vollbild übernimmt das der Browser selbst. */
    const lockedByBrowser = () => !!document.fullscreenElement && !!navigator.keyboard?.lock;
    function update() {
        const want = !!prefs.shortcuts && isOpen() && document.hasFocus() && document.activeElement === canvas && !lockedByBrowser();
        if (want === marked) return;
        marked = want;
        page.title = page.title.replaceAll(marker, '') + (want ? marker : '');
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
        if (!opened && !lacking()) { open(); timer = setTimeout(silent, Answer); return; }
        if (Date.now() < askUntil) { timer = setTimeout(silent, Answer); return; }
        if (!askUntil) return;
        askUntil = 0;
        saved.failed = Date.now();
        save();
        show();
        // Den Dialog nur, wenn der Knopf gerade gedrückt wurde. Kommt die Einstellung aus dem Profil, reicht ein Hinweis am Tag.
        if (asked) missing();
        else toast('Bastion Connect hat sich nicht gemeldet. Tasten wie die Windows-Taste gehen nur im Vollbild.', 8000);
    }
    const dialog = root.querySelector('[data-remote-shortcuts-dialog]');
    function missing() { if (!dialog.open) dialog.showModal(); }
    dialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => { dialog.close(); canvas.focus(); }));
    dialog.querySelector('[data-again]').addEventListener('click', () => { dialog.close(); asked = true; open(); canvas.focus(); });
    dialog.querySelector('[data-off]').addEventListener('click', () => { dialog.close(); set(false); });

    button.addEventListener('click', () => {
        if (prefs.shortcuts && !active && lacking()) missing();
        else set(!prefs.shortcuts);
    });
    function set(on) {
        prefs.shortcuts = on;
        savePrefs();
        asked = on;
        if (on) open();
        canvas.focus();
        update();
        show();
    }
    canvas.addEventListener('focus', update);
    canvas.addEventListener('blur', update);
    window.addEventListener('focus', update);
    window.addEventListener('blur', update);
    document.addEventListener('visibilitychange', update);
    window.addEventListener('pagehide', () => { page.title = page.title.replaceAll(marker, ''); });
    document.addEventListener('fullscreenchange', update);
    button.hidden = false;
    show();
    return {
        update,
        /** Meldung des Programms? Sie geht nicht an das Gerät. */
        hello(ev) {
            if (!prefs.shortcuts || ev.code !== 'F24') return false;
            if (ev.type === 'keydown' && marked && !active) {
                active = true;
                askUntil = 0;
                clearTimeout(timer);
                if (saved.failed) { delete saved.failed; save(); }
                if (dialog.open) dialog.close();
                show();
            }
            return true;
        },
    };
};
