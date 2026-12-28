// Felder reagieren nur dort, wo man sie sieht (ab 0.70.3), auf allen Seiten und auch bei später eingefügten Feldern.
// Eine Beschriftung (<label>) umschließt oft die ganze Zeile. Der Browser reicht dann jeden Klick in der Zeile an das Feld weiter, auch einen ins Leere.
//   Auswahllisten, Datum, Zahl und Text   nur ein Klick auf das Feld selbst; der Name daneben tut nichts
//   Schalter und Kästchen                 die ganze Zeile, auch ins Leere (ab 0.98.0)
//   Punkte (eine Auswahl von mehreren)    auch ein Klick auf den Text daneben, aber nicht ins Leere
// Eine Karte oder Kachel mit Rahmen oder Hintergrund ist als Ganzes anklickbar.
(() => {
    'use strict';
    const Near = 6;
    const Field = 'input, select, textarea, button, a, summary, .asg-combo, .asg-switch, [contenteditable], [role="button"]';
    const inside = (r, x, y) => r.width > 0 && x >= r.left - Near && x <= r.right + Near && y >= r.top - Near && y <= r.bottom + Near;

    /** Kleiner Knopf, der in einer Beschriftung stehen darf, etwa das „i“. Ein <button> würde dort als deren Feld zählen und bekäme die Klicks, die dem Schalter dahinter gelten. */
    window.bastionLabelButton = cls => {
        const b = document.createElement('span');
        b.className = cls; b.tabIndex = 0; b.setAttribute('role', 'button');
        b.addEventListener('keydown', e => { if (e.target === b && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); b.click(); } });
        return b;
    };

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
    // Kacheln tragen den Rahmen oft auf einem Element innerhalb der Beschriftung, und der Punkt selbst ist unsichtbar.
    function isTile(label, field, target) {
        if (field.type === 'radio' && getComputedStyle(field).opacity === '0') return true;
        for (let x = target; x && x !== label; x = x.parentElement) if (isCard(x)) return true;
        return false;
    }
    document.addEventListener('click', e => {
        // Von der Tastatur oder einem Skript ausgelöst: kein Ort, also nichts zu prüfen.
        if (!e.isTrusted || !e.detail || !(e.target instanceof Element)) return;
        const label = e.target.closest('label'), field = label?.control;
        // Ein Abschnitt, der als Ganzes an- und ausgeht, trägt seinen Schalter im Kopf. Der Kopf verhält sich wie jede andere Zeile mit Schalter.
        const head = !label && !e.target.closest(Field) && e.target.closest('.set-sec > header'), switches = head ? head.querySelectorAll('.head-actions .asg-switch input') : [];
        if (switches.length === 1) { if (getSelection().isCollapsed) switches[0].click(); return; }
        if (!field || label.contains(e.target.closest(Field))) return;
        if (field.type === 'checkbox') return;
        const toggle = field.type === 'radio' || field.type === 'file';
        if (isCard(label) && (toggle || label.contains(field) && !field.matches('select, [role="combobox"]'))) return;
        if (toggle && isTile(label, field, e.target)) return;
        if (!toggle || !onText(label, e.clientX, e.clientY)) e.preventDefault();
    }, true);
})();
