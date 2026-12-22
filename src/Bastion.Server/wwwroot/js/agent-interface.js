// Bastion RMM – Einstellungen „Agent-Oberfläche“ (ab 0.54.0): Schalter, Kundenliste mit Suche und Tag, Dialog je Kunde.
(() => {
    'use strict';
    const forms = [...document.querySelectorAll('[data-ui-form]')];
    // Ist das Fenster aus, spielen die übrigen Schalter keine Rolle; sie bleiben gespeichert.
    const dim = form => form.querySelector('[data-ui-rest]').classList.toggle('ui-off', !form.querySelector('[data-ui-enabled]').checked);
    forms.forEach(f => { f.querySelector('[data-ui-enabled]').addEventListener('change', () => dim(f)); dim(f); });

    const root = document.querySelector('[data-ui-customers]');
    const dialog = document.querySelector('[data-ui-dialog]');
    const rows = [...root.querySelectorAll('[data-ui-row]')];
    const search = root.querySelector('[data-ui-search]'), tag = root.querySelector('[data-ui-tag]');
    function filter() {
        const q = search.value.trim().toLowerCase();
        let shown = 0;
        rows.forEach(tr => {
            const hit = (!q || (tr.dataset.name + ' ' + tr.dataset.number).toLowerCase().includes(q)) && (!tag.value || tr.dataset.tags.split('\n').includes(tag.value));
            tr.hidden = !hit;
            if (hit) shown++;
        });
        root.querySelector('[data-ui-empty]').hidden = shown > 0;
    }
    search.addEventListener('input', filter);
    tag.addEventListener('change', filter);

    const form = dialog.querySelector('form');
    function mode() {
        const own = form.elements.own.value === 'true';
        dialog.querySelector('[data-ui-own]').disabled = !own;
        dialog.querySelector('[data-ui-own]').classList.toggle('ui-off', !own);
    }
    [...form.elements.own].forEach(r => r.addEventListener('change', mode));
    rows.forEach(tr => tr.querySelectorAll('[data-ui-edit]').forEach(b => b.addEventListener('click', () => {
        const rule = JSON.parse(tr.dataset.rule);
        form.elements.id.value = tr.dataset.uiRow;
        dialog.querySelector('[data-ui-name]').textContent = tr.dataset.name;
        form.elements.own.value = tr.dataset.own ? 'true' : 'false';
        form.elements.enabled.checked = rule.enabled;
        form.elements.servers.checked = rule.servers;
        form.elements.terminals.checked = rule.terminals;
        form.elements.userUpdates.checked = rule.userUpdates;
        form.querySelectorAll('[name="sections"]').forEach(c => { c.checked = rule.sections.includes(c.value); });
        dim(form);
        mode();
        dialog.showModal();
    })));
    dialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
})();
