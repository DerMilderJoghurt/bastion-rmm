// Bastion RMM – Ordner live auf einem Gerät auswählen (seit 0.70.3 bei den Schwachstellen, ab 0.71.0 auch für Freigaben).
//   bastionFolder({ devices: [{ id, name, platform, detail }], one, start, pick(path, id), list: async (id, path, first) => ({ ok, message, list }) })
(() => {
    'use strict';
    const { el, icon } = window.bastionDom;
    const I = { right: 'M9 6l6 6-6 6', folder: 'M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z', drive: 'M3 13h18M5 6h14l2 7v5a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1v-5zM17 16h.01' };
    let lastBrowsed = '';
    window.bastionFolder = ({ devices, one = devices.length === 1, start = '', title = 'Ordner auswählen', pick, list: load }) => {
        const { d, content, cancel, ok } = window.bastionDialog(title, 'vuln-browse');
        d.dataset.noDraft = ''; d.dataset.noDirty = '';
        const dev = el('select', 'select'), list = el('div', 'browse-list'), crumbs = el('nav', 'browse-path'), search = el('input'), info = el('p', 'muted fine browse-info');
        list.tabIndex = 0; list.setAttribute('role', 'listbox'); list.setAttribute('aria-label', 'Ordner'); crumbs.setAttribute('aria-label', 'Pfad');
        search.type = 'search'; search.placeholder = 'In diesem Ordner suchen'; search.setAttribute('aria-label', 'In diesem Ordner suchen');
        dev.append(...devices.map(x => new Option([x.name, x.detail].filter(Boolean).join(' · '), x.id)));
        if (devices.some(x => x.id === lastBrowsed)) dev.value = lastBrowsed;
        if (!one) content.append(el('label', 'field', 'Gerät (nur eingeschaltete)', dev));
        content.append(crumbs, el('div', 'browse-search', search, window.bastionHidden.button()), list, info);
        window.bastionHidden.changed(() => { if (now) { draw(); choose(now.path, null); } }, d);
        ok.textContent = 'Übernehmen';
        let now = null, chosen = '', first = true, asked = 0;
        const choose = (path, row) => { chosen = path; for (const r of list.children) r.setAttribute('aria-selected', r === row); ok.disabled = !chosen; info.textContent = chosen ? 'Ausgewählt: ' + chosen : 'Klick auf einen Ordner wählt ihn aus, Doppelklick oder der Pfeil öffnet ihn.'; };
        const draw = () => {
            const q = search.value.trim().toLocaleLowerCase('de'), fits = now.folders.filter(f => !q || (f.name + ' ' + (f.label || '')).toLocaleLowerCase('de').includes(q));
            const rows = window.bastionHidden.filter(fits), note = window.bastionHidden.note(fits.length - rows.length, 'versteckter Ordner', 'versteckte Ordner');
            list.replaceChildren(...rows.map(f => {
                const into = el('button', 'icon-button', icon(I.right)); into.type = 'button'; into.setAttribute('aria-label', f.name + ' öffnen'); into.dataset.tip = 'Öffnen'; into.addEventListener('click', e => { e.stopPropagation(); open(f.path); });
                const row = el('div', 'browse-row' + (f.hidden ? ' hidden-item' : ''), icon(now.path ? I.folder : I.drive), el('span', null, f.name, f.label && el('span', 'muted', ' ' + f.label)), into);
                row.setAttribute('role', 'option'); row.tabIndex = -1; row.setAttribute('aria-selected', 'false'); row.dataset.path = f.path;
                row.addEventListener('click', () => { choose(f.path, row); row.focus(); }); row.addEventListener('dblclick', () => open(f.path));
                return row;
            }));
            if (!rows.length) list.append(el('p', 'muted browse-empty', q ? 'Kein Ordner passt zur Suche.' : 'Hier gibt es keine Unterordner.'));
            else if (now.more) list.append(el('p', 'muted browse-empty', 'Hier liegen sehr viele Ordner, es sind nicht alle aufgeführt. Den Pfad kannst du auch von Hand eintragen.'));
            if (note) list.append(note);
        };
        const path = () => {
            // Jeder Teil des Pfads führt direkt dorthin.
            const windows = devices.find(x => x.id === dev.value).platform === 'windows', parts = [], sep = windows ? '\\' : '/';
            if (windows) parts.push(['Laufwerke', '']);
            if (now.path) {
                let sum = windows ? '' : '/'; if (!windows) parts.push(['/', '/']);
                for (const p of now.path.split(sep).filter(Boolean)) { sum = windows ? (sum ? sum.replace(/\\$/, '') + sep + p : p + sep) : (sum === '/' ? '/' : sum + '/') + p; parts.push([p, sum]); }
            }
            crumbs.replaceChildren(...parts.flatMap(([name, to], i) => { const last = i === parts.length - 1, b = el(last ? 'strong' : 'button', last ? null : 'link-button', name); if (!last) { b.type = 'button'; b.addEventListener('click', () => open(to)); } return i ? [el('span', 'muted', '›'), b] : [b]; }));
        };
        async function open(to, fallback = false) {
            const mine = ++asked; list.setAttribute('aria-busy', 'true');
            let r;
            try { r = await load(dev.value, to, first); } catch (e) { r = { ok: false, message: e.message }; }
            if (mine !== asked || !d.isConnected) return;
            list.removeAttribute('aria-busy');
            if (!r.ok && fallback) return open('');
            first = false;
            if (!r.ok) { window.bastionToast(r.message, 'error'); if (!now) { list.replaceChildren(el('p', 'muted browse-empty', r.message)); choose('', null); } return; }
            now = r.list; search.value = ''; path(); draw(); choose(now.path, null); list.scrollTop = 0; lastBrowsed = dev.value;
        }
        search.addEventListener('input', () => now && draw());
        dev.addEventListener('change', () => { now = null; first = true; open(''); });
        list.addEventListener('keydown', e => {
            const rows = [...list.querySelectorAll('.browse-row')], i = rows.indexOf(document.activeElement), go = n => { const r = rows[Math.max(0, Math.min(rows.length - 1, n))]; if (r) { r.focus(); choose(r.dataset.path, r); } };
            if (e.target.closest('button')) return;
            if (e.key === 'ArrowDown') go(i + 1); else if (e.key === 'ArrowUp') go(i - 1); else if ((e.key === 'Enter' || e.key === 'ArrowRight') && i >= 0) open(rows[i].dataset.path); else if ((e.key === 'Backspace' || e.key === 'ArrowLeft') && now?.parent != null) open(now.parent); else return;
            e.preventDefault();
        });
        ok.addEventListener('click', () => { if (chosen) { d.close(); pick(chosen); } });
        ok.disabled = true;
        // Steht schon ein ganzer Pfad im Feld, geht es dort los.
        const from = start.trim(); open(/^([a-z]:[\\/]|\/)[^*?]*$/i.test(from) ? from : '', true);
    };
})();
