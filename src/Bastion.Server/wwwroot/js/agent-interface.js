// Bastion RMM – „Agent-Oberfläche“ (ab 0.54.0): Schalter einer Regel, Dialog je Kunde, Standort, Gerät oder Zuweisung und die Liste in den Einstellungen.
(() => {
    'use strict';
    const forms = [...document.querySelectorAll('[data-ui-form]')];
    // Ist das Fenster aus, spielen die übrigen Schalter keine Rolle; sie bleiben gespeichert.
    const dim = form => form.querySelector('[data-ui-rest]').classList.toggle('ui-off', !form.querySelector('[data-ui-enabled]').checked);
    forms.forEach(f => { f.querySelector('[data-ui-enabled]').addEventListener('change', () => dim(f)); dim(f); });

    const dialog = document.querySelector('[data-ui-dialog]'), form = dialog?.querySelector('form');
    if (!dialog) return;
    function mode() {
        const own = form.elements.own.value === 'true';
        dialog.querySelector('[data-ui-own]').disabled = !own;
        dialog.querySelector('[data-ui-own]').classList.toggle('ui-off', !own);
    }
    [...form.elements.own].forEach(r => r.addEventListener('change', mode));
    mode();
    dialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => dialog.close()));

    // ---- Einstellungen: ein Dialog für alle Zeilen ----
    function open(from) {
        const { scope, id, name, own, rule: json, from: source } = from.dataset, rule = JSON.parse(json);
        form.elements.scope.value = scope;
        form.elements.id.value = id;
        dialog.querySelector('[data-ui-name]').textContent = name;
        dialog.querySelector('[data-ui-from]').textContent = source ? `(${source})` : '';
        // Eine Zuweisung erbt nichts, sie gilt oder sie ist nicht in der Liste.
        dialog.querySelector('[data-ui-mode]').hidden = scope === 'assignment';
        form.elements.own.value = own || scope === 'assignment' ? 'true' : 'false';
        for (const key of ['enabled', 'servers', 'terminals', 'userUpdates']) form.elements[key].checked = rule[key];
        form.querySelectorAll('[name="sections"]').forEach(c => { c.checked = rule.sections.includes(c.value); });
        dim(form);
        mode();
        dialog.showModal();
    }
    document.querySelectorAll('[data-ui-row]').forEach(tr => tr.querySelectorAll('[data-ui-edit]').forEach(b => b.addEventListener('click', () => open(tr))));
    const add = document.querySelector('[data-ui-add]');
    add?.addEventListener('change', () => {
        const option = add.selectedOptions[0];
        if (option?.value) open(option);
        add.value = '';
    });

    const root = document.querySelector('[data-ui-list]');
    if (!root) return;
    const rows = [...root.querySelectorAll('[data-ui-row]')];
    const search = root.querySelector('[data-ui-search]'), tag = root.querySelector('[data-ui-tag]'), level = root.querySelector('[data-ui-level]');
    function filter() {
        const q = search.value.trim().toLowerCase();
        let shown = 0;
        rows.forEach(tr => {
            const hit = tr.dataset.scope === level.value && (!q || (tr.dataset.name + ' ' + tr.dataset.search).toLowerCase().includes(q)) && (!tag.value || tr.dataset.tags.split('\n').includes(tag.value));
            tr.hidden = !hit;
            if (hit) shown++;
        });
        const empty = root.querySelector('[data-ui-empty]');
        empty.hidden = shown > 0;
        empty.textContent = q || tag.value ? 'Nichts gefunden.' : { customer: 'Noch keine Kunden.', site: 'Noch keine Standorte.', device: 'Kein Gerät hat eine eigene Regel.' }[level.value];
        root.querySelector('[data-ui-devices-hint]').hidden = level.value !== 'device';
    }
    search.addEventListener('input', filter);
    tag.addEventListener('change', filter);
    level.addEventListener('change', filter);
    filter();
})();
