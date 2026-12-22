// Durchsuchbare Auswahlliste im Bastion-Design (ab 0.31.0 in den Zuweisungen, ab 0.45.0 auch in „Agent installieren“).
// Die <select> bleibt versteckt im Baum und löst weiterhin „change“ aus. Optionen:
//   placeholder  Option mit leerem Wert als Platzhalter zeigen statt als Eintrag
//   skip(option) Eintrag nicht anbieten
//   onSame(input) Der schon gewählte Wert wurde noch einmal gewählt
(() => {
    'use strict';
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    window.bastionCombo = (sel, { placeholder = false, skip = null, onSame = null } = {}) => {
        sel.dataset.combo = '1';
        const empty = () => placeholder ? sel.querySelector('option[value=""]') : null;
        const box = document.createElement('div');
        box.className = 'asg-combo';
        sel.before(box);
        box.append(sel);
        box.insertAdjacentHTML('beforeend', `<input type="text" class="asg-combo-input" autocomplete="off" spellcheck="false" />
            <span class="asg-picker-caret">${ico('M6 9l6 6 6-6')}</span><div class="asg-combo-menu" role="listbox" hidden></div>`);
        const input = box.querySelector('.asg-combo-input');
        const menu = box.querySelector('.asg-combo-menu');
        const label = () => { const o = sel.options[sel.selectedIndex]; return !o || o === empty() ? '' : o.text; };
        // Nach Änderungen per Skript (Werte, Optionen, gesperrt) aufrufen.
        function sync() { input.disabled = sel.disabled; input.placeholder = empty()?.text ?? ''; input.value = label(); }
        if (sel.getAttribute('aria-label')) input.setAttribute('aria-label', sel.getAttribute('aria-label'));
        sync();
        let shown = [], active = 0;
        function fill(q) {
            const t = (q || '').trim().toLowerCase();
            const opts = [...sel.options].filter(o => o !== empty() && !skip?.(o));
            shown = t ? opts.filter(o => o.text.toLowerCase().includes(t)) : opts;
            if (!t) active = Math.max(0, shown.indexOf(sel.options[sel.selectedIndex]));
            else active = Math.min(active, Math.max(0, shown.length - 1));
            menu.innerHTML = shown.length
                ? shown.map((o, n) => {
                    const i = t ? o.text.toLowerCase().indexOf(t) : -1;
                    const text = i < 0 ? esc(o.text) : esc(o.text.slice(0, i)) + '<mark>' + esc(o.text.slice(i, i + t.length)) + '</mark>' + esc(o.text.slice(i + t.length));
                    return `<button type="button" class="asg-picker-opt ${o.selected ? 'on' : ''} ${n === active ? 'active' : ''}" data-n="${n}" role="option">
                        <span class="asg-dd-check">${o.selected ? ico('M5 12l5 5L20 7') : ''}</span><span>${text}</span></button>`;
                }).join('')
                : '<p class="muted fine">Nichts gefunden.</p>';
            menu.hidden = false;
            menu.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
        }
        function close() { menu.hidden = true; input.value = label(); }
        function pick(n) {
            const o = shown[n];
            if (!o) return;
            close();
            if (sel.value !== o.value) {
                sel.value = o.value;
                input.value = label();
                sel.dispatchEvent(new Event('change', { bubbles: true }));
            } else onSame?.(input);
        }
        input.addEventListener('focus', () => { input.select(); fill(''); });
        input.addEventListener('mousedown', () => { if (document.activeElement === input && menu.hidden) fill(''); });
        input.addEventListener('input', () => { active = 0; fill(input.value); });
        input.addEventListener('blur', () => setTimeout(() => { if (document.activeElement !== input) close(); }, 120));
        input.addEventListener('keydown', e => {
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                if (menu.hidden) { fill(''); return; }
                active = (active + (e.key === 'ArrowDown' ? 1 : -1) + shown.length) % Math.max(1, shown.length);
                menu.querySelectorAll('[data-n]').forEach((b, n) => b.classList.toggle('active', n === active));
                menu.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
            } else if (e.key === 'Enter') { e.preventDefault(); if (!menu.hidden) pick(active); }
            else if (e.key === 'Escape') { if (!menu.hidden) { e.preventDefault(); e.stopPropagation(); close(); } }
            else if (e.key === 'Tab' && !menu.hidden && input.value.trim() && input.value !== label()) pick(active);
        });
        menu.addEventListener('mousedown', e => e.preventDefault());
        menu.addEventListener('click', e => { const b = e.target.closest('[data-n]'); if (b) pick(+b.dataset.n); });
        return { sync };
    };
})();
