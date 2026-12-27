// Auswahllisten im Bastion-Design (ab 0.31.0 in den Zuweisungen, ab 0.46.0 auf allen Seiten).
// Jede <select> wird automatisch umgestellt, auch nachträglich eingefügte. Mit data-native bleibt die Liste des Browsers.
// Die <select> bleibt unsichtbar im Baum, behält Name und Wert und löst weiterhin „change“ aus. Lange Listen lassen sich
// durchsuchen, kurze springen beim Tippen zum passenden Eintrag. Optionen für bastionCombo:
//   placeholder  Option mit leerem Wert als Platzhalter zeigen statt als Eintrag
//   skip(option) Eintrag nicht anbieten
// data-search an der <select>: auch eine kurze Liste lässt sich durchsuchen. data-find an einem Eintrag: Auch darin wird gesucht.
//   onSame(input) Der schon gewählte Wert wurde noch einmal gewählt
(() => {
    'use strict';
    const SearchFrom = 8, finds = (...a) => window.bastionDom.finds(...a);
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    // Daran erkennt man eine Vorgabe wie „Kunde wählen …“. Das Wort steht auch in der Sprachdatei.
    const Pick = 'wählen';
    const known = new WeakMap();
    const groupOf = o => o.parentElement instanceof HTMLOptGroupElement ? o.parentElement.label : '';

    window.bastionCombo = (sel, { placeholder = false, skip = null, onSame = null, auto = false } = {}) => {
        if (known.has(sel)) return known.get(sel);
        sel.dataset.combo = '1';
        sel.tabIndex = -1;
        const empty = () => {
            const o = sel.querySelector('option[value=""]');
            return o && (placeholder || o.text.toLowerCase().includes(Pick)) ? o : null;
        };
        const box = document.createElement('span');
        box.className = 'asg-combo' + (auto ? ' auto' : '');
        sel.before(box);
        box.innerHTML = `<input type="text" class="asg-combo-input" size="1" autocomplete="off" spellcheck="false" role="combobox" aria-expanded="false" />
            <span class="asg-picker-caret">${ico('M6 9l6 6 6-6')}</span><div class="asg-combo-menu" role="listbox" popover="manual"></div>`;
        const input = box.querySelector('.asg-combo-input');
        const menu = box.querySelector('.asg-combo-menu');
        box.append(sel);
        const isOpen = () => menu.matches(':popover-open');
        const label = () => { const o = sel.options[sel.selectedIndex]; return !o || o === empty() ? '' : o.text; };
        const usable = () => [...sel.options].filter(o => o !== empty() && !o.hidden && !skip?.(o));
        function sync() {
            input.disabled = sel.disabled;
            input.readOnly = sel.dataset.search === undefined && usable().length < SearchFrom;
            input.placeholder = empty()?.text ?? '';
            box.hidden = sel.hidden;
            if (!isOpen()) input.value = label();
        }
        if (sel.getAttribute('aria-label')) input.setAttribute('aria-label', sel.getAttribute('aria-label'));
        for (const a of ['tip', 'tipTitle']) if (sel.dataset[a]) { input.dataset[a] = sel.dataset[a]; delete sel.dataset[a]; }
        // Änderungen per Skript (Wert, gesperrt, neue Einträge) erscheinen von selbst.
        for (const prop of ['value', 'selectedIndex', 'disabled']) {
            const native = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, prop);
            Object.defineProperty(sel, prop, { configurable: true, get() { return native.get.call(sel); }, set(v) { native.set.call(sel, v); sync(); } });
        }
        new MutationObserver(sync).observe(sel, { childList: true, subtree: true, attributes: true, attributeFilter: ['disabled', 'hidden', 'selected'] });
        sel.form?.addEventListener('reset', () => setTimeout(sync));
        sel.focus = () => input.focus();
        sel.addEventListener('focus', () => input.focus());
        sync();

        let shown = [], active = 0;
        function place() {
            const r = input.getBoundingClientRect();
            menu.style.minWidth = r.width + 'px';
            const h = menu.offsetHeight, w = menu.offsetWidth, below = innerHeight - r.bottom - 8, above = r.top - 8;
            menu.style.top = (h <= below || below >= above ? r.bottom + 4 : Math.max(4, r.top - 4 - h)) + 'px';
            menu.style.left = Math.max(4, Math.min(r.left, innerWidth - w - 4)) + 'px';
        }
        function fill(q) {
            const t = (q || '').trim().toLowerCase();
            const opts = usable();
            shown = t ? opts.filter(o => finds(`${o.text}\n${groupOf(o)}\n${o.dataset.find ?? ''}`, t)) : opts;
            if (!t) active = Math.max(0, shown.indexOf(sel.options[sel.selectedIndex]));
            else active = Math.min(active, Math.max(0, shown.length - 1));
            let group = '';
            menu.innerHTML = shown.length
                ? shown.map((o, n) => {
                    const i = t ? o.text.toLowerCase().indexOf(t) : -1;
                    const text = i < 0 ? esc(o.text) : esc(o.text.slice(0, i)) + '<mark>' + esc(o.text.slice(i, i + t.length)) + '</mark>' + esc(o.text.slice(i + t.length));
                    const g = groupOf(o), head = g !== group && g ? `<div class="menu-head">${esc(g)}</div>` : '';
                    group = g;
                    return `${head}<button type="button" tabindex="-1" class="asg-picker-opt ${o.selected ? 'on' : ''} ${n === active ? 'active' : ''}" data-n="${n}" role="option" aria-selected="${o.selected}" ${o.disabled ? 'disabled' : ''}>
                        <span class="asg-dd-check">${o.selected ? ico('M5 12l5 5L20 7') : ''}</span><span>${text}</span></button>`;
                }).join('')
                : '<p class="muted fine">Nichts gefunden.</p>';
            if (!isOpen()) { menu.showPopover(); input.setAttribute('aria-expanded', 'true'); addEventListener('scroll', onScroll, true); addEventListener('resize', close); addEventListener('pointerdown', outside, true); }
            place();
            menu.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
        }
        // Ein Klick daneben schließt, auch wenn das Feld dabei den Fokus behält.
        function outside(e) { if (!box.contains(e.target)) close(); }
        function onScroll(e) { if (e.target !== menu) { if (input.isConnected) place(); else close(); } }
        function close() {
            if (isOpen()) menu.hidePopover();
            input.setAttribute('aria-expanded', 'false');
            removeEventListener('scroll', onScroll, true); removeEventListener('resize', close); removeEventListener('pointerdown', outside, true);
            input.value = label();
        }
        function mark(n) {
            active = n;
            menu.querySelectorAll('[data-n]').forEach((b, i) => b.classList.toggle('active', i === active));
            menu.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
        }
        function pick(n) {
            const o = shown[n];
            if (!o || o.disabled) return;
            close();
            // Zwei Einträge dürfen denselben Wert haben, etwa „Täglich“ und „Benutzerdefiniert: 1 Tag“.
            if (sel.selectedIndex !== o.index) {
                sel.selectedIndex = o.index;
                sel.dispatchEvent(new Event('change', { bubbles: true }));
            } else onSame?.(input);
        }
        // Eigene Ereignisse des Suchfelds nicht an das Formular melden, dort zählt nur die <select>.
        for (const type of ['input', 'change']) box.addEventListener(type, e => { if (e.target === input) e.stopPropagation(); });
        // Klick, Pfeiltaste, Enter oder Tippen öffnet, noch ein Klick schließt (kurze Listen). Der Fokus allein öffnet nie.
        let wasOpen = false;
        input.addEventListener('mousedown', () => { wasOpen = isOpen(); });
        // Nichts markieren, solange die Liste zu ist: Dialoge setzen den Fokus von selbst auf ihr erstes Feld, das sah aus wie ausgewählter Text.
        // Tippen und Einfügen ersetzen den angezeigten Eintrag trotzdem im Ganzen.
        input.addEventListener('focus', () => { if (!isOpen()) input.setSelectionRange(0, 0); });
        const replace = () => { if (!input.readOnly && !isOpen()) input.select(); };
        input.addEventListener('paste', replace);
        input.addEventListener('click', () => { if (!isOpen()) { fill(''); if (!input.readOnly) input.select(); } else if (wasOpen && input.readOnly) close(); });
        input.addEventListener('input', () => { active = 0; fill(input.value); });
        input.addEventListener('blur', () => setTimeout(() => { if (document.activeElement !== input) close(); }, 120));
        let typed = '', typedAt = 0;
        input.addEventListener('keydown', e => {
            const open = isOpen();
            if ((e.key.length === 1 || ['Dead', 'Process', 'Backspace', 'Delete'].includes(e.key)) && (!e.ctrlKey || e.altKey) && !e.metaKey) replace();
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                if (!open) { fill(''); return; }
                mark((active + (e.key === 'ArrowDown' ? 1 : -1) + shown.length) % Math.max(1, shown.length));
            } else if (e.key === 'Enter') { e.preventDefault(); if (open) pick(active); else fill(''); }
            else if (e.key === 'Escape') { if (open) { e.preventDefault(); e.stopPropagation(); close(); } }
            else if (e.key === 'Tab') { if (open && !input.readOnly && input.value.trim() && input.value !== label()) pick(active); }
            else if (input.readOnly && e.key.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey) {
                e.preventDefault();
                if (!open) fill('');
                if (e.key === ' ' && !typed) return;
                typed = Date.now() - typedAt < 800 ? typed + e.key.toLowerCase() : e.key.toLowerCase();
                typedAt = Date.now();
                const n = shown.findIndex(o => o.text.toLowerCase().startsWith(typed));
                if (n >= 0) mark(n);
            }
        });
        menu.addEventListener('mousedown', e => e.preventDefault());
        menu.addEventListener('click', e => { e.preventDefault(); const b = e.target.closest('[data-n]'); if (b) pick(+b.dataset.n); });
        const api = { sync };
        known.set(sel, api);
        return api;
    };

    // Alle übrigen Listen umstellen, sobald die Seite ihre eigenen eingerichtet hat.
    const Auto = 'select:not([data-combo]):not([data-native]):not([multiple])';
    const enhance = root => {
        if (root.matches?.(Auto)) window.bastionCombo(root, { auto: true });
        root.querySelectorAll?.(Auto).forEach(s => window.bastionCombo(s, { auto: true }));
    };
    document.addEventListener('DOMContentLoaded', () => {
        enhance(document);
        new MutationObserver(list => { for (const m of list) for (const n of m.addedNodes) if (n.nodeType === 1 && n.isConnected) enhance(n); })
            .observe(document.body, { childList: true, subtree: true });
    });
})();
