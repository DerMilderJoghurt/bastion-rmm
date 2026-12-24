// Wem gehört das Mausrad? (ab 0.70.2) Für alles, was mit dem Rad zoomt: Zeitleiste, Weltkarte, Topologie.
// Über so einer Fläche scrollt das Rad die Seite nie, auch nicht, wenn es nichts mehr zu zoomen gibt. Ausnahme: Rutscht die Fläche beim Scrollen der
// Seite nur unter den Zeiger, geht das Scrollen weiter, bis das Rad kurz ruht oder die Maus sich bewegt.
(() => {
    'use strict';
    const Rest = 250;
    let owner = null, last = 0;
    document.addEventListener('pointermove', e => { if (e.movementX || e.movementY) last = 0; }, { capture: true, passive: true });
    document.addEventListener('wheel', e => {
        const now = performance.now();
        if (now - last > Rest) owner = e.target instanceof Element ? e.target.closest('[data-wheel]') : null;
        last = now;
    }, { capture: true, passive: true });
    /** zoom(e) läuft nur, wenn das Rad wirklich dieser Fläche gilt. Strg und Rad zoomt weiter den Browser. */
    window.bastionWheel = (area, zoom) => {
        area.dataset.wheel = '';
        area.addEventListener('wheel', e => {
            if (e.ctrlKey || owner !== area) return;
            e.preventDefault();
            zoom(e, e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? 400 : 1);
        }, { passive: false });
    };
})();
