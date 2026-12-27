// Einstellungen, Reiter „Eigene Regeln“ (ab 0.97.2): „+ Eigene Regel“ fragt erst nach Ebene und Ziel und öffnet dann das Fenster der Seite.
// Ziele sind Zeilen ohne eigene Regel ([data-rule-row]) und Einträge aus [data-rule-more], beide mit data-scope und data-name. Sie bekommen das Ereignis „bastion:own-rule“.
(() => {
    'use strict';
    const dialog = document.getElementById('rule-new'), open = document.querySelector('[data-rule-new]');
    if (!dialog || !open) return;
    const form = dialog.querySelector('form'), { level, target } = form.elements;
    const none = dialog.querySelector('[data-new-none]'), hint = dialog.querySelector('[data-new-device]'), go = dialog.querySelector('[data-new-go]'), box = dialog.querySelector('[data-new-target]');
    const Empty = { customer: 'Alle Kunden haben schon eine eigene Regel.', site: 'Alle Standorte haben schon eine eigene Regel.', assignment: 'Es gibt keine passende Zuweisung ohne Regel.' };
    let found = [];
    function fill() {
        const now = level?.value ?? 'customer', atDevice = now === 'device' || now === 'network';
        found = atDevice ? [] : [...document.querySelectorAll('[data-rule-row], [data-rule-more] [data-name]')].filter(e => (e.dataset.scope || 'customer') === now && (e.tagName !== 'TR' || !e.dataset.own && now !== 'assignment'));
        target.replaceChildren(...found.map((e, i) => new Option(e.dataset.sub ? `${e.dataset.name} · ${e.dataset.sub}` : e.dataset.name, i)));
        window.bastionCombo(target).sync();
        if (level) dialog.querySelector('[data-new-label]').textContent = level.selectedOptions[0].text;
        box.hidden = !found.length; go.hidden = !found.length;
        if (hint) hint.hidden = !atDevice;
        none.hidden = atDevice || found.length > 0; none.textContent = Empty[now] ?? '';
    }
    level?.addEventListener('change', fill);
    open.addEventListener('click', () => {
        const shown = document.querySelector('[data-ui-levels] [aria-pressed="true"]')?.dataset.level;
        if (level && shown) { level.value = shown; window.bastionCombo(level).sync(); }
        fill(); dialog.showModal();
    });
    dialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
    form.addEventListener('submit', e => {
        e.preventDefault();
        const hit = found[target.value];
        dialog.close();
        hit?.dispatchEvent(new CustomEvent('bastion:own-rule'));
    });
})();
