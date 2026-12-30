// Pakete aussuchen (ab 0.113.0), für den Job „Software installieren“ und den Schritt „Paket installieren“ in Workflows.
//   bastionPackagePick(quellen, gewählt, { many, mixed, change })   mixed = Programme aus mehreren Quellen zugleich, für Softwarepakete
//   quellen = PackageRules.Shown, gewählt = [{ id, name }]
//   liefert { box, items(), source(), problem() }. Je Paketquelle ein Reiter, gesucht wird nur im offenen. Das Suchwort bleibt beim Wechsel stehen.
(() => {
    'use strict';
    const { el, iconButton, call, input, finds } = window.bastionDom;
    const Close = 'M6 6l12 12M18 6L6 18', Most = 30;
    const raw = (tag, cls, text) => { const e = el(tag, cls, text ?? ''); e.translate = false; return e; };
    const owner = (sources, id) => sources.find(s => s.managers.includes(String(id).split(':')[0]));

    window.bastionPackagePick = (sources, chosen, { many = false, mixed = false, source, change } = {}) => {
        const items = chosen.map(p => ({ ...p })), known = items.length ? owner(sources, items[0].id) : sources.find(s => s.key === source);
        let open = known ?? (items.length ? null : sources[0]), own = null, sets = null, timer = 0, run = 0, slow = !!open?.slow;
        const tabs = el('nav', 'tabs pp-tabs'), q = input('', { type: 'search', placeholder: 'Programm suchen …', label: 'Programm suchen' }), list = el('div', 'wf-found'), picked = el('div', 'jb-chips'), note = el('small', 'muted'), lost = el('p', 'notice warn-box');
        tabs.setAttribute('aria-label', 'Paketquellen'); q.dataset.noDraft = q.dataset.noDirty = '';
        const box = el('div', 'pp', lost, tabs, picked, q, note, list);
        const tell = () => { draw(); change?.(); box.dispatchEvent(new Event('input', { bubbles: true })); };

        function draw() {
            const missing = items.length > 0 && !owner(sources, items[0].id);
            lost.hidden = !missing;
            if (missing) lost.textContent = 'Die Paketquelle dazu ist hier nicht mehr eingerichtet. Richte sie wieder ein oder wähle etwas anderes.';
            tabs.replaceChildren(...sources.map(s => {
                const a = el('a', s === open ? 'active' : null, s.own || s.set ? bastionSay(s.label) : s.label), n = items.filter(i => owner(sources, i.id) === s).length;
                if (!s.own && !s.set) a.translate = false;
                a.href = '#'; a.setAttribute('aria-current', s === open ? 'page' : 'false');
                if (n && many) a.append(' ', el('span', 'count-badge', String(n)));
                a.addEventListener('click', e => { e.preventDefault(); if (s === open) return; open = s; slow = s.slow; list.replaceChildren(); draw(); find(); q.focus(); });
                return a;
            }));
            picked.replaceChildren(...items.map(i => el('span', 'chip', raw('span', null, i.name || i.id), i.name && i.name !== i.id && !i.id.startsWith('set:') && raw('small', 'muted', i.id.slice(i.id.indexOf(':') + 1)), iconButton(Close, 'Entfernen', () => { items.splice(items.indexOf(i), 1); tell(); }))));
            const others = many && !mixed && items.length > 0 && open && owner(sources, items[0].id) !== open;
            note.hidden = !others;
            note.textContent = others ? 'Ein Job nimmt nur Programme aus einer Paketquelle. Wählst du hier etwas, fallen die bisherigen weg.' : '';
        }
        function take(p) {
            if (!many || !mixed && items.length && owner(sources, items[0].id) !== open) items.length = 0;
            if (!items.some(i => i.id.toLowerCase() === p.id.toLowerCase())) items.push({ id: p.id, name: p.name });
            q.value = ''; list.replaceChildren(); tell();
        }
        async function find() {
            const mine = ++run, from = open, word = q.value.trim();
            if (!from) return;
            let rows = [], problem = '';
            if (!from.own && !from.set && word.length < 2) { list.replaceChildren(); return; }
            list.replaceChildren(el('p', 'muted', from.slow ? 'Suche über ein Gerät …' : 'Suche …'));
            try {
                if (from.set) {
                    sets ??= (await call('/patch-management/software-sets?handler=List')).rows;
                    rows = sets.filter(s => finds(`${s.name} ${s.description} ${s.items.map(i => i.name).join(' ')}`, word)).map(s => ({ id: s.package, name: s.name, sub: s.items.map(i => i.name).join(', ') }));
                    // Workflows merken sich nur die Kennung.
                    if (items.some(i => !i.name && sets.some(s => s.package === i.id))) { for (const i of items) i.name ||= sets.find(s => s.package === i.id)?.name ?? ''; draw(); }
                }
                else if (from.own) { own ??= (await call('/patch-management/packages?handler=OwnList')).rows; rows = own.filter(p => finds(`${p.name} ${p.description}`, word)).map(p => ({ id: p.package, name: p.name, sub: p.version })); }
                else {
                    const r = await call(`/patch-management/packages?${new URLSearchParams({ handler: 'Catalog', source: from.key, q: word, size: Most })}`);
                    if (r.ok === false) problem = r.message;
                    else { rows = r.rows.map(p => ({ id: p.id, name: p.name, sub: p.package })); problem = r.problem ?? ''; if (from === open) slow = !r.state.count; }
                }
            } catch (e) { problem = e.message; }
            if (mine !== run) return;
            list.replaceChildren(...rows.slice(0, Most).map(p => { const b = el('button', null, raw('span', null, p.name), raw('small', 'muted', p.sub ?? '')); b.type = 'button'; b.addEventListener('click', () => take(p)); return b; }), ...[problem ? el('p', 'muted', problem) : !rows.length && el('p', 'muted', from.own && !own.length ? 'Es gibt noch keine eigenen Pakete.' : 'Nichts gefunden.')].filter(Boolean));
        }
        // Ohne Katalog geht jede Suche über ein Gerät, und manche Quelle erlaubt nur wenige Abfragen.
        q.addEventListener('input', e => { e.stopPropagation(); clearTimeout(timer); timer = setTimeout(find, slow ? 800 : 300); });
        q.addEventListener('change', e => e.stopPropagation());
        q.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); list.querySelector('button')?.click(); } });
        draw();
        // Die eigenen Pakete stehen gleich da, dafür muss niemand suchen.
        if (open?.own || open?.set) find();
        return {
            box, items: () => items.map(i => ({ ...i })), source: () => (items.length ? owner(sources, items[0].id) : open) ?? null,
            problem: () => items.length ? '' : many ? 'Bitte mindestens ein Programm wählen.' : 'Bitte ein Programm wählen.',
        };
    };
})();
