// Der Griff links an einer Leiste am rechten Rand: Ziehen ändert die Breite, Doppelklick stellt sie zurück, mit der Tastatur Pfeil links und rechts.
//   bastionGrip(dialog, { standard, width, keep(width oder null) }) – null steht für die Breite ab Werk.
(() => {
    'use strict';
    const Min = 420, max = () => Math.max(Min, innerWidth - 60);
    window.bastionGrip = (d, { standard, width, keep }) => {
        const h = document.createElement('div');
        h.className = 'vuln-grip';
        width = Number(width) || standard;
        const set = w => { width = Math.round(Math.min(max(), Math.max(Min, w))); d.style.width = `min(${width}px, 100vw)`; h.setAttribute('aria-valuenow', width); };
        const save = () => keep(width === standard ? null : width);
        h.tabIndex = 0; h.setAttribute('role', 'separator'); h.setAttribute('aria-orientation', 'vertical'); h.setAttribute('aria-label', 'Breite ändern'); h.title = 'Ziehen ändert die Breite, Doppelklick stellt sie zurück';
        h.addEventListener('pointerdown', e => { if (e.button) return; e.preventDefault(); h.setPointerCapture(e.pointerId); d.classList.add('sizing'); });
        h.addEventListener('pointermove', e => { if (h.hasPointerCapture(e.pointerId)) set(innerWidth - e.clientX); });
        h.addEventListener('lostpointercapture', () => { d.classList.remove('sizing'); save(); });
        h.addEventListener('dblclick', () => { set(standard); save(); });
        h.addEventListener('keydown', e => { const by = { ArrowLeft: 40, ArrowRight: -40 }[e.key]; if (by) { e.preventDefault(); set(width + by); save(); } });
        set(width);
        return h;
    };
})();
