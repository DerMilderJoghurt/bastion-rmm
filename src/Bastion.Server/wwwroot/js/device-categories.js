// Einstellungen, Netzwerk, Gerätekategorien (ab 0.70.2): anlegen, ändern, sortieren, abschalten und eigene löschen.
(() => {
    'use strict';
    const root = document.querySelector('[data-dc]');
    if (!root) return;
    let data = JSON.parse(document.querySelector('[data-dc-data]').textContent);
    bastionFresh.data('[data-dc-data]', d => { data = d; draw(); });
    const body = root.querySelector('tbody'), table = root.querySelector('table');
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const svg = d => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    const Icons = { grip: 'M9 6h.01M9 12h.01M9 18h.01M15 6h.01M15 12h.01M15 18h.01', edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', trash: 'M5 7h14M10 7V4h4v3M7 7l1 13h8l1-13M10 11v5M14 11v5', close: 'M6 6l12 12M18 6L6 18' };
    const iconButton = (d, title, click) => { const b = el('button', 'icon-button', svg(d)); b.type = 'button'; b.dataset.tip = title; b.setAttribute('aria-label', title); b.addEventListener('click', e => { e.stopPropagation(); click(b); }); return b; };
    const button = (text, cls, click) => { const b = el('button', 'button ' + cls, text); b.type = 'button'; if (click) b.addEventListener('click', () => click(b)); return b; };
    const pathOf = symbol => data.symbols.find(s => s.key === symbol)?.path ?? '';
    const look = k => ({ label: k.label, icon: pathOf(k.symbol), color: k.color });
    const colorOf = key => data.colors.find(c => c.key === key)?.label ?? key;

    async function send(handler, values, quiet) {
        const form = new URLSearchParams();
        for (const [k, v] of Object.entries(values)) for (const x of [v].flat()) form.append(k, x);
        try {
            const r = await fetch('/settings/network?handler=' + handler, { method: 'POST', body: form, headers: { RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value } });
            if (!r.ok || r.redirected) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
            const answer = await r.json();
            if (answer.error) throw new Error(answer.error);
            data = answer;
            draw();
            return true;
        } catch (e) {
            const text = e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message;
            if (quiet) return text;
            window.bastionToast(text, 'error');
            draw();
            return false;
        }
    }
    function toggle(on, label, change) {
        const input = el('input'); input.type = 'checkbox'; input.setAttribute('role', 'switch'); input.checked = on; input.setAttribute('aria-label', label);
        input.addEventListener('change', () => change?.(input.checked));
        return { input, box: el('label', 'asg-switch', input, el('span', 'asg-switch-track')) };
    }

    // ---- Tabelle ----
    const bulk = window.bastionBulk(table, {
        one: 'Kategorie', many: 'Kategorien', text: 'Kategorien, die noch ein Gerät oder eine Zuweisung nutzt, bleiben stehen. Lösche sie einzeln, dann fragt Bastion nach dem Ersatz.',
        async remove(k) {
            const r = await send('Delete', { key: k.key, replace: '' }, true);
            return { ok: r === true, message: r === true ? 'Kategorie gelöscht.' : r };
        },
    });
    const cf = window.bastionFilter.attach(table, { items: () => data.kinds, row: k => row(k), change: () => draw() });
    function row(k) {
        const grip = el('button', 'asg-grip dc-grip', svg(Icons.grip)), tr = el('tr');
        grip.type = 'button'; grip.setAttribute('aria-label', `${k.label} verschieben, auch mit den Pfeiltasten`);
        const name = el('td', 'dc-name', el('span', 'inf-title', window.bastionKind(look(k)), k.label), k.own && el('span', 'badge', 'Eigene')); name.dataset.filter = k.label;
        const color = el('td', null, el('span', 'dc-color', el('i', 'dc-dot kc-' + k.color), colorOf(k.color)));
        const active = el('td', null, toggle(k.active, `${k.label} aktiv`, on => send('Toggle', { key: k.key, active: on })).box); active.dataset.filter = k.active ? 'An' : 'Aus';
        tr.append(k.own ? bulk.cell(k.key, k.label, k) : bulk.cell(), el('td', 'dc-grip-cell', grip), name, color, el('td', 'num', k.devices ? k.devices.toLocaleString(bastionLang.numbers) : '–'), active,
            el('td', 'live-actions', iconButton(Icons.edit, 'Bearbeiten', () => edit(k)), k.own && iconButton(Icons.trash, 'Löschen', () => remove(k))));
        tr.dataset.key = k.key;
        return tr;
    }
    function draw() {
        const list = cf.apply(data.kinds), locked = list.length !== data.kinds.length;
        body.replaceChildren(...list.map(row));
        body.classList.toggle('dc-locked', locked);
        for (const g of body.querySelectorAll('.dc-grip')) { g.disabled = locked; g.dataset.tip = locked ? 'Sortieren geht nur ohne Filter' : 'Ziehen oder Pfeiltasten'; }
        if (!list.length) { const td = el('td', 'empty-row', 'Nichts passt zum Filter.'); td.colSpan = 7; body.append(el('tr', null, td)); }
    }

    // ---- Reihenfolge ----
    const order = () => [...body.children].map(tr => tr.dataset.key);
    const store = () => { const keys = order(); if (keys.join() !== data.kinds.map(k => k.key).join()) return send('Order', { keys }); };
    body.addEventListener('pointerdown', e => {
        const grip = e.target.closest('.dc-grip');
        if (!grip || grip.disabled || e.button) return;
        grip.focus();
        window.bastionSortDrag({ start: e, item: grip.closest('tr'), items: [...body.children], scroll: root.querySelector('.table-scroll'), done: moved => { if (moved) store(); } });
    });
    let wait = 0;
    body.addEventListener('keydown', e => {
        const grip = e.target.closest('.dc-grip');
        if (!grip || grip.disabled || !['ArrowUp', 'ArrowDown'].includes(e.key)) return;
        e.preventDefault();
        const tr = grip.closest('tr');
        if (e.key === 'ArrowUp') tr.previousSibling?.before(tr); else tr.nextSibling?.after(tr);
        grip.focus(); tr.scrollIntoView({ block: 'nearest' });
        clearTimeout(wait); const key = tr.dataset.key;
        wait = setTimeout(async () => { await store(); body.querySelector(`[data-key="${key}"] .dc-grip`)?.focus(); }, 700);
    });

    // ---- Dialoge ----
    function dialog(title, cls = '') {
        const d = el('dialog', 'modal ' + cls), form = el('form', 'modal-body'), content = el('div', 'dc-form'), actions = el('div', 'modal-actions');
        const close = iconButton(Icons.close, 'Schließen', () => d.close()); delete close.dataset.tip;
        form.append(el('div', 'modal-head', el('h2', null, title), close), content, actions);
        d.append(form); d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal();
        return { d, form, content, actions };
    }
    function edit(k) {
        const now = k ? { ...k } : { key: '', label: '', symbol: 'other', color: 'grau', active: true };
        const { d, form, content, actions } = dialog(k ? 'Kategorie bearbeiten' : 'Neue Kategorie');
        const tile = el('span'), title = el('strong'), name = el('input'), symbols = el('div', 'dc-symbols'), colors = el('div', 'dc-colors');
        name.type = 'text'; name.maxLength = 60; name.required = true; name.value = now.label; name.placeholder = 'z. B. Wallbox'; name.autocomplete = 'off';
        const pick = (box, items, prop, make) => {
            box.setAttribute('role', 'radiogroup');
            box.append(...items.map(x => { const b = make(x); b.type = 'button'; b.dataset.value = x.key; b.setAttribute('role', 'radio'); b.addEventListener('click', () => { now[prop] = x.key; show(); }); return b; }));
            box.addEventListener('keydown', e => {
                const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[e.key];
                if (!step) return;
                e.preventDefault(); const all = [...box.children]; const b = all[(all.indexOf(document.activeElement) + step + all.length) % all.length]; b.click(); b.focus();
            });
        };
        pick(symbols, data.symbols, 'symbol', s => { const b = el('button', 'dc-symbol', svg(s.path)); b.setAttribute('aria-label', 'Symbol ' + (data.kinds.find(x => x.symbol === s.key)?.label ?? s.key)); return b; });
        pick(colors, data.colors, 'color', c => { const b = el('button', 'dc-dot kc-' + c.key); b.setAttribute('aria-label', c.label); b.title = c.label; return b; });
        const active = toggle(now.active, 'Aktiv', on => now.active = on);
        function show() {
            tile.replaceChildren(window.bastionKind(look(now)));
            title.textContent = name.value.trim() || 'Name der Kategorie';
            symbols.className = 'dc-symbols kc-' + now.color;
            for (const [box, value] of [[symbols, now.symbol], [colors, now.color]]) for (const b of box.children) { const on = b.dataset.value === value; b.setAttribute('aria-checked', String(on)); b.tabIndex = on ? 0 : -1; }
        }
        name.addEventListener('input', show);
        content.append(el('div', 'dc-preview', tile, el('span', null, title, el('small', 'muted', 'Vorschau, so steht die Kategorie überall'))), el('label', 'field', 'Name', name),
            el('div', 'field', 'Symbol', symbols), el('div', 'field', 'Farbe', colors),
            el('div', 'dc-active', el('span', null, el('strong', null, 'Aktiv'), el('small', 'muted', 'Ausgeschaltet fehlt sie nur in der Auswahl. Geräte, die sie schon haben, behalten sie.')), active.box));
        const save = button(k ? 'Speichern' : 'Anlegen', ''); save.type = 'submit';
        actions.append(...[k?.own && button('Löschen', 'danger dc-left', () => { d.close(); remove(k); }), button('Abbrechen', 'secondary', () => d.close()), save].filter(Boolean));
        form.addEventListener('submit', async e => {
            e.preventDefault(); save.disabled = true;
            if (await send('Save', { key: now.key, label: name.value, symbol: now.symbol, color: now.color, active: now.active })) { d.close(); window.bastionToast(k ? 'Kategorie gespeichert.' : 'Kategorie angelegt.', 'ok'); } else save.disabled = false;
        });
        show(); name.focus();
    }
    async function remove(k) {
        let usage;
        try { usage = await (await fetch('/settings/network?handler=Usage&key=' + encodeURIComponent(k.key), { cache: 'no-store' })).json(); } catch { window.bastionToast('Der Server ist nicht erreichbar.', 'error'); return; }
        const { d, form, content, actions } = dialog(`„${k.label}“ löschen`), used = usage.devices || usage.rules.length;
        const select = el('select', 'select', new Option('Bitte wählen', ''), ...data.kinds.filter(x => x.key !== k.key && x.active).map(x => new Option(x.label, x.key)));
        select.required = true;
        if (used) {
            const parts = [usage.devices && (usage.devices === 1 ? '1 Gerät' : `${usage.devices} Geräte`), usage.rules.length && (usage.rules.length === 1 ? `die Zuweisung „${usage.rules[0]}“` : `die Zuweisungen ${usage.rules.map(r => `„${r}“`).join(', ')}`)].filter(Boolean);
            content.append(el('p', null, `Diese Kategorie nutzen noch: ${parts.join(' und ')}. Welche Kategorie soll an ihre Stelle treten?`), el('label', 'field', 'Neue Kategorie', select));
        } else content.append(el('p', null, 'Kein Gerät und keine Zuweisung nutzt diese Kategorie.'));
        const ok = button('Löschen', 'danger'); ok.type = 'submit';
        actions.append(button('Abbrechen', 'secondary', () => d.close()), ok);
        form.addEventListener('submit', async e => { e.preventDefault(); ok.disabled = true; if (await send('Delete', { key: k.key, replace: used ? select.value : '' })) { d.close(); window.bastionToast('Kategorie gelöscht.', 'ok'); } else ok.disabled = false; });
    }
    document.querySelector('[data-dc-new]').addEventListener('click', () => edit(null));
    draw();
})();
