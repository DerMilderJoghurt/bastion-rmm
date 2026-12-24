// Bastion RMM – „Agent-Oberfläche“ (ab 0.54.0) und „Fernwartung“ (ab 0.65.0): Felder einer Regel, Dialog je Kunde, Standort, Gerät oder Zuweisung und die Liste in den Einstellungen.
(() => {
    'use strict';
    // Auf der Geräteseite gibt es beide Dialoge, das Skript läuft dann zweimal.
    const fresh = (selector, root = document) => [...root.querySelectorAll(selector)].filter(e => !e.dataset.uiReady && (e.dataset.uiReady = '1'));
    // Ist das Fenster aus, spielen die übrigen Schalter keine Rolle; sie bleiben gespeichert.
    const dim = form => form.querySelector('[data-ui-rest]')?.classList.toggle('ui-off', !form.querySelector('[data-ui-enabled]').checked);
    // ---- Reihenfolge der Bereiche: ziehen oder Pfeiltasten (ab 0.68.6) ----
    const arrange = (list, keys) => keys.forEach(k => { const item = list.querySelector(`[data-ui-area="${k}"]`); if (item) list.append(item); });
    /** Verdrahtet die Felder einer Regel, auch wenn sie erst später in die Seite kommen. */
    function wire(root) {
        fresh('[data-ui-form]', root).forEach(f => { f.querySelector('[data-ui-enabled]')?.addEventListener('change', () => dim(f)); dim(f); });
        // „Zugriff wie bei RustDesk“ gilt erst nach dem Speichern, die Felder zeigen es gleich.
        fresh('[data-ui-sync]', root).forEach(sync => sync.addEventListener('change', () => {
            const f = sync.closest('form');
            f.querySelectorAll('[data-ui-synced]').forEach(s => { s.disabled = sync.checked; s.dispatchEvent(new Event('change', { bubbles: true })); });
            f.querySelector('[data-ui-synced-hint]').hidden = !sync.checked;
        }));

        fresh('[data-ui-order]', root).forEach(list => {
            const items = () => [...list.children];
            const changed = () => list.dispatchEvent(new Event('change', { bubbles: true }));
            list.previousElementSibling.querySelector('[data-ui-order-reset]').addEventListener('click', () => { arrange(list, list.dataset.standard.split(' ')); changed(); });
            list.addEventListener('pointerdown', e => {
                const grip = e.target.closest('[data-ui-grip]');
                if (!grip || e.button) return;
                grip.focus();
                window.bastionSortDrag({ start: e, item: grip.closest('[data-ui-area]'), items: items(), scroll: list.closest('.modal-body, .table-scroll'), done: moved => { if (moved) changed(); } });
            });
            list.addEventListener('keydown', e => {
                const grip = e.target.closest('[data-ui-grip]'), up = e.key === 'ArrowUp';
                if (!grip || !up && e.key !== 'ArrowDown') return;
                e.preventDefault();
                const item = grip.closest('[data-ui-area]'), other = up ? item.previousElementSibling : item.nextElementSibling;
                if (!other) return;
                list.insertBefore(item, up ? other : other.nextSibling);
                grip.focus(); changed();
            });
        });
    }
    // ---- Fernwartung: erlaubte Funktionen (ab 0.70.3) ----
    if (!window.bastionRemoteRule) {
        const yes = '1', shown = e => !e.hidden && !e.closest('[hidden]');
        document.addEventListener('click', e => {
            const all = e.target.closest('[data-rr-all]');
            if (!all) return;
            const cell = all.closest('td'), value = all.dataset.rrAll;
            all.closest('tbody').querySelectorAll(`[data-rr-col="${cell.dataset.rrCol}"] input`).forEach(i => {
                if (!shown(i.closest('tr'))) return;
                const on = i.type === 'checkbox' ? value === yes : i.value === value;
                if (i.checked === on) return;
                i.checked = on;
                if (on || i.type === 'checkbox') i.dispatchEvent(new Event('change', { bubbles: true }));
            });
        });
        const access = root => { const on = root.querySelector('[data-rr-inherit]')?.checked === true; root.querySelectorAll('[data-rr-access]').forEach(f => { f.disabled = on; f.classList.toggle('ui-off', on); }); };
        document.addEventListener('change', e => { if (e.target.matches?.('[data-rr-inherit]')) access(e.target.closest('[data-rr]')); });
        window.bastionRemoteRule = {
            /** Der eine Dialog in den Einstellungen bekommt die Werte einer Zeile. above: was dort geerbt wird, groups: Gerätearten, etwa „ws“. */
            fill(root, rule, above, groups) {
                root.querySelectorAll('[data-rr-col]').forEach(c => { c.hidden = !groups.includes(c.dataset.rrCol); });
                root.querySelectorAll('[data-rr-groups]').forEach(r => { r.hidden = ![...r.dataset.rrGroups].some(g => groups.includes(g)); });
                root.querySelectorAll('[data-rr-area]').forEach(a => { a.hidden = ![...a.querySelectorAll('[data-rr-groups]')].some(r => !r.hidden); });
                root.querySelector('[data-rr-user]').hidden = groups === 'n';
                root.querySelectorAll('[data-rr-tri]').forEach(t => {
                    const key = t.dataset.rrTri, fn = key.includes('.'), own = fn ? rule.allow?.[key] : rule[key], up = fn ? !(key in above.locks) : above[key];
                    t.querySelectorAll('input').forEach(i => { i.checked = i.value === (own == null ? '' : own ? '1' : '0'); });
                    t.dataset.above = up ? '1' : '0';
                    t.querySelector('span').dataset.tip = 'Erbt: ' + (fn ? up ? 'erlaubt' : `gesperrt (${above.locks[key]})` : up ? 'an' : 'aus');
                });
                root.querySelector('[data-rr-above]').textContent = above.access;
                access(root);
            },
        };
    }
    wire(document);
    window.bastionUiForms = wire;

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
        const remote = form.querySelector('[data-rr]');
        for (const [key, value] of Object.entries(rule)) {
            if (remote && (key === 'allow' || form.querySelector(`[data-rr-tri="${key}"]`))) continue;
            if (key === 'order') arrange(form.querySelector('[data-ui-order]'), value);
            else if (Array.isArray(value)) form.querySelectorAll(`[name="${key}"]`).forEach(c => { c.checked = value.includes(c.value); });
            else if (typeof value === 'boolean') form.querySelector(`[type="checkbox"][name="${key}"]`).checked = value;
            else if (form.elements[key]) {
                const field = form.elements[key];
                field.value = value;
                (field instanceof RadioNodeList ? field[0] : field).dispatchEvent(new Event('change', { bubbles: true }));
            }
        }
        if (remote) window.bastionRemoteRule.fill(remote, rule, JSON.parse(from.dataset.above), from.dataset.groups || 'wsn');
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
        empty.textContent = q || tag.value ? 'Nichts gefunden.' : { customer: 'Noch keine Kunden.', site: 'Noch keine Standorte.', device: 'Kein Gerät hat eine eigene Regel.', network: 'Kein Netzwerkgerät hat eine eigene Regel.' }[level.value];
        root.querySelector('[data-ui-devices-hint]').hidden = !['device', 'network'].includes(level.value);
    }
    search.addEventListener('input', filter);
    tag.addEventListener('change', filter);
    level.addEventListener('change', filter);
    filter();
})();
