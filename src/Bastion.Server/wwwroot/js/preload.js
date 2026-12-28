// Seite schon holen, während die Maus auf dem Menüpunkt steht (ab 0.76.2). Es kommt nur die Seite selbst, ihre Skripte laufen erst nach dem Klick.
// Geräte sind ausgenommen, ihr Aufruf steht unter „Zuletzt verwendet“. Browser ohne Speculation Rules laden wie bisher beim Klick.
(() => {
    'use strict';
    if (!HTMLScriptElement.supports?.('speculationrules')) return;
    // Wer nur vorbeifährt, löst nichts aus. Was länger liegt, wäre beim Klick womöglich schon überholt.
    const Rest = 60, Keep = 5000;
    let link = null, rules = null, timer = 0;
    const drop = () => { clearTimeout(timer); rules?.remove(); link = rules = null; };
    function load() {
        rules = document.createElement('script');
        rules.type = 'speculationrules';
        rules.textContent = JSON.stringify({ prefetch: [{ source: 'list', urls: [link.href], eagerness: 'immediate' }] });
        document.head.append(rules);
        clearTimeout(timer); timer = setTimeout(drop, Keep);
    }
    const target = e => {
        const a = e.target.closest?.('.side-nav a[href], .side-settings, .admin-nav a[href]');
        return a && !a.closest('[data-recent]') && a.origin === location.origin && (a.pathname !== location.pathname || a.search !== location.search) ? a : null;
    };
    document.addEventListener('pointerover', e => {
        const a = e.pointerType === 'touch' ? null : target(e);
        if (a === link) return;
        drop();
        if (a) { link = a; timer = setTimeout(load, Rest); }
    }, { passive: true });
    // Schneller Klick oder Finger: ab dem Drücken laden, das Loslassen dauert noch etwas.
    document.addEventListener('pointerdown', e => {
        const a = e.button || e.ctrlKey || e.metaKey || e.shiftKey ? null : target(e);
        if (!a || a === link && rules) return;
        drop(); link = a; load();
    }, { passive: true });
    // Die Maus hat das Fenster verlassen oder jemand arbeitet mit der Tastatur weiter: Die Seite könnte sich inzwischen ändern.
    document.documentElement.addEventListener('pointerleave', drop);
    document.addEventListener('keydown', drop, true);
    addEventListener('pageshow', e => { if (e.persisted) drop(); });
})();
