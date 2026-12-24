// Felder reagieren nur dort, wo man sie sieht (ab 0.70.3), auf allen Seiten und auch bei später eingefügten Feldern.
// Eine Beschriftung (<label>) umschließt oft die ganze Zeile. Der Browser reicht dann jeden Klick in der Zeile an das Feld weiter, auch einen ins Leere.
//   Auswahllisten, Datum, Zahl und Text   nur ein Klick auf das Feld selbst; der Name daneben tut nichts
//   Schalter, Kästchen, Punkte            auch ein Klick auf den Text daneben, aber nicht ins Leere
// Eine Karte mit Rahmen oder Hintergrund ist als Ganzes anklickbar.
(() => {
    'use strict';
    const Near = 6;
    const Field = 'input, select, textarea, button, a, summary, .asg-combo, .asg-switch, [contenteditable]';
    const inside = (r, x, y) => r.width > 0 && x >= r.left - Near && x <= r.right + Near && y >= r.top - Near && y <= r.bottom + Near;

    function onText(label, x, y) {
        const walk = document.createTreeWalker(label, NodeFilter.SHOW_TEXT), range = document.createRange();
        for (let n; (n = walk.nextNode());) {
            if (!n.data.trim()) continue;
            range.selectNodeContents(n);
            for (const r of range.getClientRects()) if (inside(r, x, y)) return true;
        }
        // Symbole, Farbfelder und das Kästchen selbst zählen wie Text.
        return [...label.querySelectorAll('input, svg, img, i, .asg-switch')].some(e => inside(e.getBoundingClientRect(), x, y));
    }
    function isCard(label) {
        const s = getComputedStyle(label);
        return ['Top', 'Right', 'Bottom', 'Left'].every(side => parseFloat(s[`border${side}Width`]) > 0 && s[`border${side}Style`] !== 'none') || !/^(transparent|rgba\(0, 0, 0, 0\))$/.test(s.backgroundColor);
    }
    document.addEventListener('click', e => {
        // Von der Tastatur oder einem Skript ausgelöst: kein Ort, also nichts zu prüfen.
        if (!e.isTrusted || !e.detail || !(e.target instanceof Element)) return;
        const label = e.target.closest('label'), field = label?.control;
        if (!field || label.contains(e.target.closest(Field))) return;
        const toggle = field.type === 'checkbox' || field.type === 'radio' || field.type === 'file';
        if (isCard(label) && (toggle || label.contains(field) && !field.matches('select, [role="combobox"]'))) return;
        if (!toggle || !onText(label, e.clientX, e.clientY)) e.preventDefault();
    }, true);
})();
