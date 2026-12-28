// Einstellungen „Paketspeicher“ (ab 0.101.0): Speicherort anlegen, ändern und testen, Pakete umziehen.
// Die Felder je Art stehen in store-form.js.
(() => {
    'use strict';
    const Kinds = JSON.parse(document.currentScript.dataset.kinds), { el, button, iconButton, field, select } = window.bastionDom;
    const kit = window.bastionPatchKit('/settings/package-storage'), { get, post, act, raw, menu, bytes, errorLine, say } = kit;
    const Close = 'M6 6l12 12M18 6L6 18', Icons = { test: 'M5 12l5 5 9-10', edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', standard: 'M12 4l2.400 5 5.600.800-4 3.900 1 5.500-5-2.700-5 2.700 1-5.500-4-3.900 5.600-.800z', move: 'M4 8h13M13 4l4 4-4 4M20 16H7M11 12l-4 4 4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3' };
    const kindOf = key => Kinds.find(k => k.key === key);
    const list = document.querySelector('.pst-list');

    function dialog(title, cls = '') {
        const f = bastionDialog(title, 'pm-dialog ' + cls);
        f.d.dataset.noDraft = ''; f.head.parentElement.append(iconButton(Close, 'Schließen', () => f.cancel.click()));
        return f;
    }
    const row = (cls, ...fields) => el('div', 'form-row ' + cls, ...fields);
    const Names = { s3: 'Cloud-Speicher', smb: 'NAS Zentrale', nfs: 'NFS-Server', sftp: 'Archiv', ftps: 'Webspace', webdav: 'Nextcloud', local: 'Lokal' };

    // ---------- Speicherort anlegen und ändern ----------
    const taken = stores => key => key === 'local' && stores.some(s => s.kind === 'local');
    const choose = stores => bastionStoreKinds(Kinds, taken(stores), kind => edit(null, kind, stores));
    /** s = Speicherort aus Stores oder null für einen neuen. */
    const edit = (s, kind, stores) => bastionStoreDialog(s, { what: 'packages', kind, kinds: Kinds.filter(k => k.key === kind || !s && !taken(stores)(k.key)).map(k => [k.key, k.label]), names: Names, post, test: 'Try', save: 'Save', done: () => bastionFresh.now() });

    // ---------- Pakete umziehen ----------
    async function move(from) {
        const all = (await get('Stores'))?.stores;
        if (!all) return;
        if (all.length < 2) return bastionToast('Dafür brauchst du einen zweiten Speicherort.', 'error');
        const f = dialog('Pakete umziehen', 'pkg-wide'), names = () => all.map(s => [s.id, `${s.name} (${kindOf(s.kind).label})`]), a = select(names(), from ?? all.find(s => s.files)?.id ?? all[0].id), b = select([]), error = errorLine();
        a.translate = b.translate = false;
        const table = el('table', 'devices pm-table'), body = el('tbody'), head = el('input'), picked = new Set(), started = new Map();
        head.type = 'checkbox'; head.setAttribute('aria-label', 'Alle markieren'); table.dataset.cols = 'package-move';
        table.append(el('thead', null, el('tr', null, el('th', 'sel', head), ...['Paket', 'Versionen', 'Größe', 'Stand'].map((t, i) => el('th', i === 1 || i === 2 ? 'num' : null, t)))), body);
        let packages = [], closed = false, first = true;
        function targets() { const old = b.value; b.replaceChildren(...names().filter(([id]) => id !== a.value).map(([v, t]) => new Option(t, v))); if ([...b.options].some(o => o.value === old)) b.value = old; else b.value = (all.find(s => s.standard && s.id !== a.value) ?? all.find(s => s.id !== a.value)).id; }
        const sum = files => files.reduce((n, x) => n + x.size, 0);
        /** Dateien am alten Ort, und was davon gerade zum neuen unterwegs ist. */
        const here = p => p.files.filter(x => x.store === a.value), going = p => here(p).filter(x => x.to === b.value);
        function draw() {
            const rows = packages.filter(p => here(p).length || started.has(p.id)), moving = packages.some(p => going(p).length);
            body.replaceChildren(...rows.map(p => {
                const c = el('input'), left = here(p), way = going(p), total = started.get(p.id) ?? sum(left), bad = way.find(x => x.error);
                c.type = 'checkbox'; c.checked = picked.has(p.id); c.disabled = !left.length || way.length > 0; c.setAttribute('aria-label', p.name);
                c.addEventListener('change', () => { if (c.checked) picked.add(p.id); else picked.delete(p.id); draw(); });
                const done = total ? Math.floor((total - way.reduce((n, x) => n + x.size * (1 - (x.percent ?? 0) / 100), 0) - (sum(left) - sum(way))) / total * 100) : 0;
                const state = !left.length ? el('span', 'badge ok', 'Umgezogen') : bad ? el('span', null, el('span', 'badge bad', 'Klappt gerade nicht'), el('small', 'muted pm-under', bad.error))
                    : way.length ? way.some(x => x.percent != null) || done > 0 ? el('span', 'badge warn', `Kopiert, ${Math.max(0, Math.min(99, done))} %`) : el('span', 'badge outline', 'Wartet') : el('span', 'muted', '–');
                const tr = el('tr', null, el('td', 'sel', c), el('td', null, raw('strong', null, p.name)), el('td', 'num', String(p.versions)), el('td', 'num nowrap', bytes(total)), el('td', null, state));
                tr.addEventListener('click', e => { if (!e.target.closest('input') && !c.disabled) c.click(); });
                menu(tr, p.name, () => [[[Icons.move, 'Dieses Paket umziehen', () => go([p.id]), !left.length ? 'Schon umgezogen.' : way.length ? 'Der Umzug läuft schon.' : null]]]);
                return tr;
            }), ...rows.length ? [] : [el('tr', null, Object.assign(el('td', 'empty-row', 'Hier liegen keine Pakete.'), { colSpan: 5 }))]);
            const free = rows.filter(p => here(p).length && !going(p).length), count = free.filter(p => picked.has(p.id)).length;
            head.checked = free.length > 0 && count === free.length; head.indeterminate = count > 0 && count < free.length; head.disabled = !free.length;
            stop.hidden = !moving; start.disabled = !count; start.textContent = count ? `Umziehen (${count})` : 'Umziehen'; a.disabled = b.disabled = moving;
        }
        async function load() {
            const r = await get('Packages');
            if (!r || closed) return;
            packages = r.packages;
            if (first) {
                first = false;
                // Läuft schon ein Umzug, zeigt das Fenster ihn.
                const way = packages.flatMap(p => p.files).find(x => x.store && x.to);
                if (way) { a.value = way.store; targets(); b.value = way.to; }
            }
            for (const p of packages) if (going(p).length && !started.has(p.id)) started.set(p.id, sum(here(p)));
            draw();
        }
        async function go(ids) {
            say(error, ''); start.disabled = true;
            for (const id of ids) started.set(id, sum(here(packages.find(p => p.id === id))));
            // Mehrere Werte unter demselben Namen kann der Baustein nicht, deshalb hier als eigene Anfrage.
            const q = new URLSearchParams([['from', a.value], ['to', b.value], ...ids.map(id => ['packages', id])]);
            let r;
            try { const x = await fetch(kit.url('Move'), { method: 'POST', headers: { RequestVerificationToken: window.bastionDom.token() }, body: q }); r = x.ok && !x.redirected ? await x.json() : { ok: false, message: `Fehler ${x.status}` }; } catch { r = { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
            if (!r.ok) { ids.forEach(id => started.delete(id)); say(error, r.message); }
            else ids.forEach(id => picked.delete(id));
            await load();
        }
        head.addEventListener('change', () => { for (const p of packages) if (here(p).length && !going(p).length) { if (head.checked) picked.add(p.id); else picked.delete(p.id); } draw(); });
        a.addEventListener('change', () => { targets(); picked.clear(); started.clear(); draw(); }); b.addEventListener('change', draw);
        const stop = button('Anhalten', 'secondary', async () => { stop.disabled = true; await act('Stop', {}); stop.disabled = false; await load(); }), start = f.ok;
        start.textContent = 'Umziehen'; start.addEventListener('click', () => go([...picked]));
        f.cancel.textContent = 'Schließen'; f.actions.prepend(stop, el('span', 'remote-spacer'));
        targets();
        f.content.append(row('', field('Von', a), field('Nach', b)), el('div', 'table-scroll', table), error, el('p', 'muted fine', 'Bastion kopiert, vergleicht die Prüfsumme und löscht erst danach am alten Ort. Installationen laufen währenddessen weiter.'));
        table.parentElement.dataset.noFit = '';
        await load();
        const watch = bastionFresh.every(load, { seconds: 1.5, always: true });
        f.d.addEventListener('close', () => { closed = true; watch.stop(); bastionFresh.now(); });
    }

    // ---------- Liste ----------
    const of = e => e.closest('li[data-store]');
    async function open(li) { const r = await get('Stores'), s = r?.stores.find(x => x.id === li.dataset.store); if (s) edit(s, s.kind, r.stores); else if (r) bastionToast('Diesen Speicherort gibt es nicht mehr.', 'error'); }
    async function test(li) {
        const b = li.querySelector('[data-pst-test]'); b.disabled = true;
        const t = await post('Test', { id: li.dataset.store });
        b.disabled = false;
        bastionToast(t.help ? `${t.message} ${t.help}` : t.message, t.ok ? 'ok' : 'error'); bastionFresh.now();
    }
    async function standard(li) { if (await act('Standard', { id: li.dataset.store })) bastionFresh.now(); }
    document.querySelector('[data-pst-new]').addEventListener('click', async () => { const r = await get('Stores'); if (r) choose(r.stores); });
    list.addEventListener('click', e => {
        const li = of(e.target), b = e.target.closest('button');
        if (!li || !b) return;
        const run = 'pstTest' in b.dataset ? test : 'pstEdit' in b.dataset ? open : 'pstStandard' in b.dataset ? standard : 'pstMove' in b.dataset ? x => move(x.dataset.store) : null;
        if (!run) return;
        b.closest('details')?.removeAttribute('open'); run(li);
    });
    bastionFresh.each('.pst-list > li', li => menu(li, li.dataset.name, () => {
        const files = Number(li.dataset.files), std = !!li.dataset.standard, alone = list.children.length < 2;
        return [[[Icons.test, 'Verbindung testen', () => test(li)], [Icons.edit, 'Ändern', () => open(li)]],
            [[Icons.standard, 'Als Standard setzen', () => standard(li), std ? 'Das ist schon der Standard.' : null], [Icons.move, 'Pakete umziehen', () => move(li.dataset.store), !files ? 'Hier liegen keine Pakete.' : alone ? 'Dafür brauchst du einen zweiten Speicherort.' : null]],
            [[Icons.bin, 'Löschen', () => li.querySelector('form[data-bulk-name]').requestSubmit(), std ? 'Der Standard lässt sich nicht löschen.' : files ? 'Hier liegen noch Pakete. Zieh sie zuerst um.' : null, true]]];
    }));
})();
