// Bastion RMM – „Agent-Oberfläche“ (ab 0.54.0) und „Fernwartung“ (ab 0.65.0): Felder einer Regel, Dialog je Kunde, Standort, Gerät oder Zuweisung und die Liste in den Einstellungen.
(() => {
    'use strict';
    // Auf der Geräteseite gibt es beide Dialoge, das Skript läuft dann zweimal.
    const fresh = selector => [...document.querySelectorAll(selector)].filter(e => !e.dataset.uiReady && (e.dataset.uiReady = '1'));
    // Ist das Fenster aus, spielen die übrigen Schalter keine Rolle; sie bleiben gespeichert.
    const dim = form => form.querySelector('[data-ui-rest]')?.classList.toggle('ui-off', !form.querySelector('[data-ui-enabled]').checked);
    fresh('[data-ui-form]').forEach(f => { f.querySelector('[data-ui-enabled]')?.addEventListener('change', () => dim(f)); dim(f); });
    // „Zugriff wie bei RustDesk“ gilt erst nach dem Speichern, die Felder zeigen es gleich.
    fresh('[data-ui-sync]').forEach(sync => sync.addEventListener('change', () => {
        const f = sync.closest('form');
        f.querySelectorAll('[data-ui-synced]').forEach(s => { s.disabled = sync.checked; s.dispatchEvent(new Event('change', { bubbles: true })); });
        f.querySelector('[data-ui-synced-hint]').hidden = !sync.checked;
    }));

    const modes = new Map();
    const dialogs = fresh('[data-ui-dialog]');
    for (const d of dialogs) {
        const f = d.querySelector('form'), box = d.querySelector('[data-ui-own]');
        const mode = () => {
            const own = f.elements.own.value === 'true';
            box.disabled = !own;
            box.classList.toggle('ui-off', !own);
        };
        [...f.elements.own].forEach(r => r.addEventListener('change', mode));
        mode();
        modes.set(d, mode);
        d.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => d.close()));
    }
    const dialog = dialogs[0], form = dialog?.querySelector('form');
    if (!dialog) return;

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
        for (const [key, value] of Object.entries(rule)) {
            if (Array.isArray(value)) form.querySelectorAll(`[name="${key}"]`).forEach(c => { c.checked = value.includes(c.value); });
            else if (typeof value === 'boolean') form.elements[key].checked = value;
            else { form.elements[key].value = value; form.elements[key].dispatchEvent(new Event('change', { bubbles: true })); }
        }
        dim(form);
        modes.get(dialog)();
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
