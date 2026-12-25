// Eigene Felder (ab 0.70.2): Eingabe und Anzeige je Typ, gleich in den Einstellungen, am Gerät und beim Setzen für mehrere Geräte.
// f = { type, multiple, options: [{ name, color }] }, users = [{ id, name }].
//   bastionField.input(f, value, { users, empty, placeholder }) → { el, get(), focus() }. empty = auch „nichts“ ist wählbar, etwa beim Standardwert.
//   bastionField.view(f, value, text) → Element, text ist die Anzeigeform vom Server.
(() => {
    'use strict';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const Eye = 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z';
    const EyeOff = 'M3 3l18 18M10.6 6.1A10 10 0 0 1 12 6c6 0 10 6 10 6a17 17 0 0 1-3.2 3.7M6.6 6.6C3.9 8.3 2 12 2 12s4 6 10 6a9.7 9.7 0 0 0 4.4-1M9.9 9.9a3 3 0 0 0 4.2 4.2';
    const svg = d => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    const Texts = { link: ['url', 'https://'], email: ['email', 'name@beispiel.de'], phone: ['tel', '+49 30 123456'], number: ['decimal', 'Zahl'], text: ['text', ''] };
    const chip = (name, color) => el('span', 'badge cf-opt' + (color ? ' kc-' + color : ''), name);
    const colorOf = (f, name) => f.options?.find(o => o.name === name)?.color || '';

    function input(f, value, { users = [], empty = false, placeholder = '' } = {}) {
        value ??= '';
        const simple = e => { e.dataset.cfInput = ''; return { el: e, get: () => e.value, focus: () => (e.parentElement?.querySelector('.asg-combo-input') ?? e).focus() }; };
        const select = options => { const s = el('select', 'select', ...options.map(([v, t]) => new Option(t, v, false, v === value))); return simple(s); };
        switch (f.type) {
            case 'bool': {
                if (empty) return select([['', 'Nicht festgelegt'], ['true', 'Ja'], ['false', 'Nein']]);
                const box = el('input'), label = el('span', null, value === 'true' ? 'Ja' : 'Nein');
                box.type = 'checkbox'; box.setAttribute('role', 'switch'); box.checked = value === 'true';
                box.addEventListener('change', () => { label.textContent = box.checked ? 'Ja' : 'Nein'; });
                return { el: el('label', 'asg-switch', box, el('span', 'asg-switch-track'), label), get: () => box.checked ? 'true' : 'false', focus: () => box.focus() };
            }
            case 'list': {
                if (!f.multiple && f.options.length > 12) return select([['', empty ? 'Nichts' : 'Bitte wählen'], ...f.options.map(o => [o.name, o.name])]);
                const chosen = new Set(value.split('\n').filter(Boolean)), box = el('div', 'cf-choice');
                box.setAttribute('role', 'group');
                const buttons = f.options.map(o => {
                    const b = el('button', 'badge cf-opt' + (o.color ? ' kc-' + o.color : ''), o.name);
                    b.type = 'button';
                    b.addEventListener('click', () => {
                        const on = chosen.has(o.name);
                        if (!f.multiple) chosen.clear();
                        if (on) chosen.delete(o.name); else chosen.add(o.name);
                        show(); box.dispatchEvent(new Event('change', { bubbles: true }));
                    });
                    return b;
                });
                const show = () => buttons.forEach((b, i) => b.setAttribute('aria-pressed', chosen.has(f.options[i].name)));
                show(); box.append(...buttons);
                return { el: box, get: () => f.options.map(o => o.name).filter(n => chosen.has(n)).join('\n'), focus: () => buttons[0]?.focus() };
            }
            case 'user': return select([['', empty ? 'Niemand' : 'Bitte wählen'], ...users.map(u => [u.id, u.name]), ...(value && !users.some(u => u.id === value) ? [[value, 'Gelöschter Benutzer']] : [])]);
            case 'date': { const e = el('input'); e.type = 'date'; e.value = value; return simple(e); }
            case 'multiline': { const e = el('textarea'); e.rows = 4; e.maxLength = 10000; e.value = value; e.placeholder = placeholder; return simple(e); }
            case 'password': {
                const e = el('input'), b = el('button', 'icon-button', svg(Eye));
                e.type = 'password'; e.autocomplete = 'new-password'; e.maxLength = 500; e.placeholder = placeholder || 'Passwort'; b.type = 'button'; b.dataset.tip = 'Einblenden'; b.setAttribute('aria-label', 'Einblenden');
                b.addEventListener('click', () => { e.type = e.type === 'password' ? 'text' : 'password'; b.replaceChildren(svg(e.type === 'password' ? Eye : EyeOff)); });
                return { el: el('span', 'cf-pass', e, b), get: () => e.value, focus: () => e.focus() };
            }
            default: {
                const e = el('input'), [mode, hint] = Texts[f.type] ?? Texts.text;
                e.type = 'text'; e.inputMode = mode; e.maxLength = 2000; e.autocomplete = 'off'; e.placeholder = placeholder || hint;
                e.value = f.type === 'number' ? value.replace('.', ',') : value;
                return simple(e);
            }
        }
    }

    function view(f, value, text) {
        const link = (href, external) => { const a = el('a', 'cf-link', text); a.href = href; if (external) { a.target = '_blank'; a.rel = 'noopener noreferrer'; } return a; };
        switch (f.type) {
            case 'bool': return el('span', 'badge cf-bool ' + (value === 'true' ? 'yes' : 'no'), value === 'true' ? 'Ja' : 'Nein');
            case 'list': return el('span', 'cf-chips', ...value.split('\n').filter(Boolean).map(v => chip(v, colorOf(f, v))));
            case 'link': return /^https?:\/\//i.test(value) ? link(value, true) : el('span', 'cf-text', text);
            case 'email': return link('mailto:' + encodeURIComponent(value).replaceAll('%40', '@'));
            case 'phone': return link('tel:' + value.replace(/[^+\d]/g, ''));
            case 'multiline': return el('span', 'cf-text cf-lines', text);
            default: return el('span', 'cf-text', text);
        }
    }

    window.bastionField = { input, view, chip, colorOf };
})();
