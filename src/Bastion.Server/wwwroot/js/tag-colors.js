// Bastion RMM – Farben für Tags (ab 0.71.0). Ein Tag hat überall dieselbe Farbe. Jedes Schild trägt nur data-tag-name, die Farben selbst kommen aus
// dem Kopf der Seite. Deshalb stimmen auch Schilder, die erst im Browser entstehen, und eine neue Farbe gilt sofort auf der ganzen Seite.
(() => {
    'use strict';
    const sheet = document.querySelector('[data-tag-colors]');
    if (!sheet) return;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const palette = JSON.parse(sheet.dataset.palette), canColor = sheet.dataset.canColor === '1';
    const token = () => document.getElementById('table-layouts')?.dataset.token ?? document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';

    /** „#rrggbb“ oder leer. */
    function colorOf(name) {
        const probe = el('i');
        probe.dataset.tagName = name; probe.hidden = true;
        document.body.append(probe);
        const color = getComputedStyle(probe).getPropertyValue('--tag').trim();
        probe.remove();
        return color;
    }
    function reload() {
        const old = document.querySelector('[data-tag-colors]'), next = el('link');
        next.rel = 'stylesheet'; next.href = '/tags/colors.css?t=' + Date.now(); next.dataset.palette = old.dataset.palette; next.dataset.canColor = old.dataset.canColor; next.dataset.tagColors = '';
        return new Promise(done => { next.onload = () => { old.remove(); done(); }; next.onerror = () => { next.remove(); done(); }; old.after(next); });
    }
    async function setColor(name, color) {
        const r = await fetch('/api/tags/color', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token() }, body: JSON.stringify({ name, color }) }).catch(() => null);
        if (!r?.ok) { window.bastionToast('Die Farbe ließ sich nicht speichern.', 'error'); return false; }
        await reload();
        return true;
    }
    /** Reihe mit Farben zum Anklicken, dazu eine eigene. pick(color) bekommt „#rrggbb“ oder leer. */
    function swatches(current, pick) {
        const box = el('div', 'dc-colors tag-colors'), own = el('input'), custom = el('label', 'tag-own');
        box.setAttribute('role', 'radiogroup'); box.setAttribute('aria-label', 'Farbe'); box.dataset.noDraft = '';
        const mark = color => {
            box.querySelectorAll('.dc-dot').forEach(b => b.setAttribute('aria-checked', String(b.dataset.color === color)));
            const mine = !!color && !palette.some(p => p.color === color);
            custom.classList.toggle('on', mine); custom.style.setProperty('--kc', mine ? color : 'transparent');
            own.value = color || '#14b8a6';
        };
        for (const p of [{ color: '', label: 'Ohne Farbe' }, ...palette]) {
            const b = el('button', 'dc-dot' + (p.color ? '' : ' none'));
            b.type = 'button'; b.dataset.color = p.color; b.title = p.label; b.setAttribute('role', 'radio'); b.setAttribute('aria-label', p.label);
            if (p.color) b.style.setProperty('--kc', p.color);
            b.addEventListener('click', () => { mark(p.color); pick(p.color); });
            box.append(b);
        }
        own.type = 'color'; own.setAttribute('aria-label', 'Eigene Farbe'); custom.title = 'Eigene Farbe';
        own.addEventListener('change', () => { mark(own.value.toLowerCase()); pick(own.value.toLowerCase()); });
        custom.append(own, el('span', null, '+'));
        box.append(custom);
        mark(current || '');
        return box;
    }
    /** Farbwahl für ein bestimmtes Tag, speichert sofort. null, wenn der Benutzer keine Tags vergeben darf. */
    const picker = name => !canColor ? null : swatches(colorOf(name), async color => { if (await setColor(name, color)) window.bastionToast(color ? `„${name}“ hat jetzt überall diese Farbe.` : `„${name}“ hat keine Farbe mehr.`, 'ok'); });

    // ---- Menü an Schildern, die eine Seite selbst schreibt (Gerät und Netzwerkgerät): <button data-tag-menu data-tag-name="…"> ----
    const menu = el('div', 'ctx-menu tag-menu');
    let opener = null;
    menu.hidden = true; menu.setAttribute('role', 'dialog');
    const close = focus => { if (menu.hidden) return; menu.hidden = true; opener?.setAttribute('aria-expanded', 'false'); if (focus) opener?.focus(); opener = null; };
    function open(chip) {
        const again = opener === chip, name = chip.dataset.tagName, form = chip.closest('form');
        close();
        if (again) return;
        const parts = [el('div', 'ctx-title', name)], colors = picker(name);
        if (colors) parts.push(colors, el('div', 'menu-sep'));
        const drop = el('button', 'menu-item danger', 'Entfernen');
        drop.type = 'button'; drop.addEventListener('click', () => { close(); form.requestSubmit(); });
        menu.setAttribute('aria-label', `Tag ${name}`);
        menu.replaceChildren(...parts, drop);
        (chip.closest('dialog') || document.body).append(menu);
        menu.hidden = false; opener = chip; chip.setAttribute('aria-expanded', 'true');
        const r = chip.getBoundingClientRect(), below = r.bottom + 4 + menu.offsetHeight < innerHeight;
        menu.style.left = Math.max(4, Math.min(r.left, innerWidth - menu.offsetWidth - 4)) + 'px';
        menu.style.top = Math.max(4, below ? r.bottom + 4 : r.top - menu.offsetHeight - 4) + 'px';
        menu.querySelector('button').focus();
    }
    document.addEventListener('click', e => { const chip = e.target.closest?.('[data-tag-menu]'); if (chip) open(chip); });
    document.addEventListener('mousedown', e => { if (!menu.contains(e.target) && !opener?.contains(e.target)) close(); });
    document.addEventListener('scroll', e => { if (!menu.contains(e.target)) close(); }, true);
    menu.addEventListener('keydown', e => { if (e.key === 'Escape') { e.stopPropagation(); close(true); } });

    // ---- Vorschläge: Jedes Feld für Tags bietet an, was es schon gibt, auch Tags, die nur in den Einstellungen stehen ----
    let known = [], asked = 0;
    async function load() {
        if (Date.now() - asked < 10000) return false;
        asked = Date.now();
        const r = await fetch('/tags/known', { cache: 'no-store', headers: { Accept: 'application/json' } }).catch(() => null);
        if (!r?.ok || r.redirected) return false;
        known = await r.json();
        return true;
    }
    /**
     * @param list eigene Namen statt der Tags von Bastion, extra = zusätzliche. taken = was schon dasteht.
     * @param pick bekommt den Namen. Ohne pick steht er danach im Feld, bei several hinter dem letzten Komma.
     */
    function suggest(input, { list = null, extra = [], taken = () => [], pick = null, several = false } = {}) {
        input.autocomplete = 'off'; input.removeAttribute('list');
        const last = () => several ? input.value.slice(input.value.lastIndexOf(',') + 1).trim() : input.value.trim();
        const menu = window.bastionSuggest(input, {
            free: true,
            items() {
                const q = last().toLowerCase(), gone = new Set([...taken(), ...(several ? input.value.split(',').slice(0, -1) : [])].map(t => t.trim().toLowerCase())), seen = new Set();
                return (list ? list() : [...known, ...extra].sort((a, b) => a.localeCompare(b, bastionLang.numbers))).filter(t => { const k = t.toLowerCase(); if (gone.has(k) || seen.has(k) || k === q || q && !k.includes(q)) return false; seen.add(k); return true; })
                    .map(t => { const chip = el('span', 'tag tag-chip', t); chip.translate = false; chip.dataset.tagName = t; return { label: chip, value: t }; });
            },
            pick(t) {
                if (pick) { input.value = ''; pick(t); return; }
                input.value = several ? [...input.value.split(',').slice(0, -1).map(x => x.trim()).filter(Boolean), t].join(', ') : t;
                input.dispatchEvent(new Event('input', { bubbles: true }));
            },
        });
        if (!list) input.addEventListener('focus', async () => { if (await load()) menu.redraw(); });
    }
    addEventListener('DOMContentLoaded', () => window.bastionFresh.each('.tag-add input[name=tag]', input => suggest(input, {
        taken: () => [...(input.closest('.card') ?? document).querySelectorAll('[data-tag-menu]')].map(e => e.dataset.tagName),
        pick(t) { input.value = t; input.form.requestSubmit(); },
    })));

    window.bastionTags = { colorOf, swatches, picker, reload, suggest };
})();
