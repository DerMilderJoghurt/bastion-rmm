// Tags eines Kunden, eines Standorts oder einer Zuweisung (ab 0.70.2), seit 0.71.0 als Schilder nebeneinander mit drei Stufen je Tag:
// „Nur hier“ steht in tags, „Hier und vererben“ in tags und inherited, „Nur vererben“ nur in inherited und zählt an der Herkunft selbst nicht.
// Kunde und Standort bringen ihr HTML über _TagBox.cshtml mit, der Editor der Zuweisungen ruft bastionTagBox selbst auf.
(() => {
    'use strict';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const same = (a, b) => a.toLowerCase() === b.toLowerCase(), has = (list, t) => list.some(x => same(x, t)), without = (list, t) => list.filter(x => !same(x, t));
    const Pass = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 4v7M6 20v-4a5 5 0 0 1 5-5h2a5 5 0 0 1 5 5v4M3.5 17.5L6 20l2.5-2.5M15.5 17.5L18 20l2.5-2.5"/></svg>';
    const Modes = [['here', 'Nur hier'], ['both', 'Hier und vererben'], ['pass', 'Nur vererben']];
    const Done = { here: t => `„${t}“ gilt nur hier.`, both: t => `„${t}“ gilt hier und wird vererbt.`, pass: t => `„${t}“ wird nur vererbt.` };
    const modeOf = (d, t) => !has(d.inherited, t) ? 'here' : has(d.tags, t) ? 'both' : 'pass';
    // An seinem Platz bleibt ein Tag in der Liste, in der es schon steht.
    const put = (list, t, on) => !on ? without(list, t) : has(list, t) ? list : [...list, t];
    const withMode = (d, t, mode) => ({ tags: put(d.tags, t, mode !== 'pass'), inherited: put(d.inherited, t, mode !== 'here') });
    let menus = 0;

    /**
     * @param box Element mit [data-tag-rows], [data-tag-input] und [data-tag-mode] (die letzten beiden nur zum Bearbeiten).
     * @param opts data = { tags, inherited }, save(next, Meldung) liefert den neuen Stand oder null, canEdit, here und below = wer das Tag jeweils hat.
     * @returns { set(data) } für einen neuen Stand von außen.
     */
    window.bastionTagBox = (box, opts) => {
        const rows = box.querySelector('[data-tag-rows]'), input = box.querySelector('[data-tag-input]'), mode = box.querySelector('[data-tag-mode]'), canEdit = opts.canEdit;
        const tells = { here: `Hat nur ${opts.here}.`, both: `Haben ${opts.here} und ${opts.below}.`, pass: `Haben nur ${opts.below}, ${opts.here} selbst nicht.` };
        let data = opts.data, queue = Promise.resolve();
        // Nacheinander, sonst überholt eine Änderung die andere.
        const save = (change, done) => queue = queue.then(async () => { data = await opts.save(change(data), done) ?? data; render(); });
        async function remove(t) {
            if (await window.bastionConfirm(`Tag „${t}“ entfernen?${has(data.inherited, t) ? ' Es wird dann auch nicht mehr vererbt.' : ''}`)) save(d => ({ tags: without(d.tags, t), inherited: without(d.inherited, t) }), `„${t}“ entfernt.`);
        }

        // ---- Menü am Schild ----
        const menu = el('div', 'ctx-menu tag-menu'), group = `tag-menu-${++menus}`;
        menu.hidden = true; menu.setAttribute('role', 'dialog'); menu.dataset.noDraft = '';
        box.append(menu);
        let opener = null;
        const close = focus => { if (menu.hidden) return; menu.hidden = true; opener?.setAttribute('aria-expanded', 'false'); if (focus) opener?.focus(); opener = null; };
        function open(chip, t) {
            const again = opener === chip;
            close();
            if (again) return;
            const now = modeOf(data, t), drop = el('button', 'menu-item danger', 'Entfernen');
            const choices = Modes.map(([key, name]) => {
                const label = el('label', 'tag-mode'), radio = el('input'), text = el('span', null, name);
                radio.type = 'radio'; radio.name = group; radio.value = key; radio.checked = key === now;
                radio.addEventListener('change', () => save(d => withMode(d, t, key), Done[key](t)));
                text.append(el('small', 'muted', tells[key]));
                label.append(radio, text);
                return label;
            });
            drop.type = 'button'; drop.addEventListener('click', () => { close(); remove(t); });
            menu.setAttribute('aria-label', `Tag ${t}`);
            const colors = window.bastionTags?.picker(t);
            menu.replaceChildren(el('div', 'ctx-title', t), ...choices, ...(colors ? [el('div', 'menu-sep'), colors] : []), el('div', 'menu-sep'), drop);
            menu.hidden = false; opener = chip; chip.setAttribute('aria-expanded', 'true');
            const r = chip.getBoundingClientRect(), below = r.bottom + 4 + menu.offsetHeight < innerHeight;
            menu.style.left = Math.max(4, Math.min(r.left, innerWidth - menu.offsetWidth - 4)) + 'px';
            menu.style.top = Math.max(4, below ? r.bottom + 4 : r.top - menu.offsetHeight - 4) + 'px';
            menu.querySelector('input:checked').focus();
        }
        document.addEventListener('mousedown', e => { if (!menu.contains(e.target) && !opener?.contains(e.target)) close(); });
        document.addEventListener('scroll', e => { if (!menu.contains(e.target)) close(); }, true);
        menu.addEventListener('keydown', e => { if (e.key === 'Escape') { e.stopPropagation(); close(true); } });

        // ---- Schilder ----
        let all = false;
        const more = el('button', 'link-button tag-more');
        more.type = 'button'; more.hidden = true;
        more.addEventListener('click', () => { all = !all; clamp(); });
        rows.after(more);
        /** Bei sehr vielen Tags stehen zuerst nur die ersten vier Reihen da. */
        function clamp() {
            rows.classList.remove('short');
            const chips = [...rows.children], tops = [...new Set(chips.map(c => c.offsetTop))], many = tops.length > 5;
            more.hidden = !many;
            if (!many) return;
            more.textContent = all ? 'Weniger anzeigen' : `Alle ${chips.length} anzeigen`;
            if (!all) { rows.style.setProperty('--tag-height', tops[4] - tops[0] - 6 + 'px'); rows.classList.add('short'); }
        }
        function render() {
            const reopen = opener?.dataset.tag;
            rows.replaceChildren(...[...data.tags, ...data.inherited.filter(t => !has(data.tags, t))].map(t => {
                const now = modeOf(data, t), li = el('li'), chip = el(canEdit ? 'button' : 'span', 'tag tag-chip' + (now === 'here' ? '' : now === 'both' ? ' passed' : ' passed only'));
                if (now !== 'here') chip.innerHTML = Pass;
                chip.append(el('span', null, t));
                chip.dataset.tag = chip.dataset.tagName = t; chip.dataset.tip = `${Modes.find(m => m[0] === now)[1]}: ${tells[now]}`;
                if (canEdit) {
                    chip.type = 'button'; chip.setAttribute('aria-haspopup', 'dialog'); chip.setAttribute('aria-expanded', 'false');
                    chip.addEventListener('click', () => open(chip, t));
                    if (reopen && same(reopen, t)) { opener = chip; chip.setAttribute('aria-expanded', 'true'); }
                }
                li.append(chip);
                return li;
            }));
            clamp();
        }
        // Reiter und Fenstergröße ändern, wie viel in eine Reihe passt.
        let width = 0;
        new ResizeObserver(() => { if (rows.offsetWidth !== width) { width = rows.offsetWidth; clamp(); } }).observe(box);
        if (mode) mode.replaceChildren(...Modes.map(([key, name]) => new Option(name, key)));
        function add(text) {
            const added = text.split(/[,;]/).map(t => t.trim()).filter(Boolean), how = mode.value;
            if (!added.length) return;
            // Das nächste Tag gilt wieder nur hier, vererbt wird nie aus Versehen.
            input.value = ''; mode.value = 'here';
            // Gibt es das Tag schon, bleibt seine Stufe, außer man wählt ausdrücklich eine andere.
            save(d => added.reduce((x, t) => how === 'here' && (has(x.tags, t) || has(x.inherited, t)) ? x : withMode(x, t, how), d), `„${added.join('“, „')}“ hinzugefügt${how === 'here' ? '' : how === 'both' ? ' und vererbt' : ', wird nur vererbt'}.`);
        }
        if (input) window.bastionTags.suggest(input, { extra: opts.known, taken: () => [...data.tags, ...data.inherited], pick: add });
        input?.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); add(input.value); } });
        render();
        return { set(next) { data = next; close(); render(); } };
    };

    const boxes = new WeakMap();
    bastionFresh.data('[data-tag-data]', (data, e) => boxes.get(e.closest('[data-tag-box]'))?.set(data));
    bastionFresh.each('[data-tag-box]', box => {
        const token = box.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
        boxes.set(box, window.bastionTagBox(box, {
            data: JSON.parse(box.querySelector('[data-tag-data]').textContent), canEdit: box.dataset.edit === '1', here: box.dataset.here, below: box.dataset.below,
            async save(next, done) {
                try {
                    const r = await fetch(box.dataset.url, {
                        method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded', RequestVerificationToken: token },
                        body: new URLSearchParams({ tags: next.tags.join(','), inherited: next.inherited.join(','), __RequestVerificationToken: token }),
                    });
                    if (!r.ok) throw new Error(String(r.status));
                    const saved = await r.json();
                    window.bastionToast?.(done, 'ok');
                    return saved;
                } catch { window.bastionToast?.('Die Tags konnten nicht gespeichert werden.', 'error'); return null; }
            },
        }));
    });
})();
