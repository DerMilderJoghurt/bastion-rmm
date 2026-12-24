// Alle SNMP-Werte eines Netzwerkgeräts (ab 0.70.4): lesen lassen, als Baum oder Liste ansehen, durchsuchen, als CSV sichern.
(() => {
    'use strict';
    const card = document.querySelector('[data-snmp]');
    if (!card) return;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const $ = n => card.querySelector(`[data-snmp-${n}]`), base = location.pathname, num = n => n.toLocaleString('de-DE');
    const Caret = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6l6 6-6 6" /></svg>';
    const tree = $('tree'), listBox = $('list'), table = listBox.querySelector('table'), search = $('search'), detail = $('detail'), readButton = $('read');
    let saved = null, view = 'tree', values = null, round = 0, watching = false;

    async function get(handler, query = {}) {
        const r = await fetch(`${base}?${new URLSearchParams({ handler, ...query })}`, { cache: 'no-store' });
        if (!r.ok || r.redirected) throw new Error(String(r.status));
        return r.json();
    }
    async function post(handler, data = {}) {
        const body = new URLSearchParams({ ...data, __RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value });
        try { const r = await fetch(`${base}?handler=${handler}`, { method: 'POST', body }); return r.ok && !r.redirected ? await r.json() : { ok: false, message: r.status === 403 ? 'Dafür fehlt dir das Recht.' : `Fehler ${r.status}` }; }
        catch { return { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
    }

    // ---- Stand ----
    function running(run) {
        $('run').hidden = !run.running;
        $('stop').hidden = !card.dataset.canRead;
        if (readButton) readButton.disabled = run.running;
        if (!run.running) return;
        // Wie viele es werden, weiß vorher niemand. Der Balken zeigt, wie viel von der Höchstzahl schon da ist.
        $('run').querySelector('i').style.width = `${Math.min(100, 100 * run.count / run.max)}%`;
        $('run').querySelector('[role=status]').textContent = `${num(run.count)} Werte gelesen, seit ${run.seconds < 60 ? `${run.seconds} s` : `${Math.floor(run.seconds / 60)} min ${run.seconds % 60} s`}`;
    }
    async function load(first) {
        let a;
        try { a = await get('Snmp', { stored: true }); } catch { return; }
        saved = a.saved;
        running(a.run);
        $('empty').hidden = !!saved;
        $('bar').hidden = $('csv').hidden = !saved;
        $('info').textContent = saved ? `${num(saved.count)} Werte, gelesen ${saved.today ? 'heute um ' + saved.at.split(', ')[1] : 'am ' + saved.at}, ${num(saved.named)} mit Namen` : '';
        if (readButton) readButton.lastChild.textContent = saved ? ' Neu lesen' : ' Alle Werte lesen';
        const warn = [];
        if (saved?.limited) warn.push(`Die Höchstzahl war bei ${num(saved.count)} Werten erreicht, es fehlen also welche. Lies mit einer höheren Zahl noch einmal.`);
        if (saved?.error) warn.push(`Das Lesen endete vorzeitig, es können Werte fehlen: ${saved.error}`);
        if (saved?.standard) warn.push('Gelesen ohne die Werte des Herstellers.');
        $('warn').hidden = !warn.length;
        $('warn').textContent = warn.join(' ');
        values = null;
        if (saved) await show();
        if (a.run.running) watch();
    }
    async function watch() {
        if (watching) return;
        watching = true;
        for (; ;) {
            await new Promise(r => setTimeout(r, 1500));
            let a;
            try { a = await get('Snmp'); } catch { continue; }
            running(a.run);
            if (a.run.running) continue;
            if (a.run.message) window.bastionToast(a.run.message, a.run.ok ? 'ok' : 'warn');
            break;
        }
        watching = false;
        await load();
    }

    // ---- Baum ----
    function pick(node, b) {
        tree.querySelector('.on')?.classList.remove('on');
        node?.classList.add('on');
        detail.hidden = !b;
        if (!b) return;
        detail.replaceChildren(el('strong', null, b.name || 'Ohne Namen'), el('span', 'mono', b.oid));
        if (b.type) detail.append(el('span', 'muted', b.type));
        if (b.module) detail.append(el('span', 'muted', b.module));
        if (b.description) detail.append(el('p', 'muted', b.description));
    }
    function branch(b, depth) {
        const box = el('div', 'snmp-item'), line = el('div', 'snmp-row');
        box.setAttribute('role', 'none');
        line.tabIndex = -1;
        line.style.setProperty('--depth', depth);
        line.setAttribute('role', 'treeitem');
        line.setAttribute('aria-level', depth + 1);
        const twist = el('span', 'snmp-twist');
        if (b.open) { twist.innerHTML = Caret; line.setAttribute('aria-expanded', 'false'); }
        line.append(twist, el('span', b.name ? 'snmp-name' : 'snmp-name muted', b.name || 'Ohne Namen'), el('span', 'mono faint', b.short), el('span', 'snmp-value' + (b.open ? ' muted' : ''), b.text));
        line.snmp = b;
        line.addEventListener('click', () => { if (String(getSelection())) return; pick(line, b); line.focus({ preventScroll: true }); if (b.open) toggle(box, b, depth); });
        box.append(line);
        return box;
    }
    async function toggle(box, b, depth, on = box.children.length < 2 || box.lastElementChild.hidden) {
        const line = box.firstElementChild;
        if (box.children.length < 2) {
            if (!on) return;
            const under = el('div', 'snmp-under');
            under.setAttribute('role', 'group');
            box.append(under);
            if (!await fill(under, { oid: b.oid }, depth + 1)) { under.remove(); return; }
        } else box.lastElementChild.hidden = !on;
        line.setAttribute('aria-expanded', String(on));
    }
    /** Hängt den nächsten Teil an. */
    async function fill(host, query, depth) {
        const now = round, skip = host.querySelectorAll(':scope > .snmp-item').length;
        let a;
        try { a = await get('SnmpTree', { ...query, skip }); } catch { window.bastionToast('Die Werte lassen sich gerade nicht laden.', 'error'); return false; }
        if (now !== round) return false;
        host.querySelector(':scope > .snmp-more')?.remove();
        host.append(...a.items.map(b => branch(b, depth)));
        const rest = a.total - skip - a.items.length;
        if (rest > 0) {
            const more = el('button', 'link-button snmp-more', `${num(Math.min(rest, 200))} weitere zeigen (noch ${num(rest)})`);
            more.type = 'button';
            more.style.setProperty('--depth', depth);
            more.addEventListener('click', () => { more.disabled = true; fill(host, query, depth).then(ok => { if (!ok) more.disabled = false; }); });
            host.append(more);
        }
        return true;
    }
    const lines = () => [...tree.querySelectorAll('.snmp-row')].filter(l => l.offsetParent);
    tree.addEventListener('keydown', e => {
        const line = e.target.closest('.snmp-row');
        if (!line) return;
        const all = lines(), at = all.indexOf(line), b = line.snmp, open = line.getAttribute('aria-expanded') === 'true', box = line.parentElement, depth = Number(line.style.getPropertyValue('--depth'));
        const go = to => { if (to) { pick(to, to.snmp); to.focus(); } };
        if (e.key === 'ArrowDown') go(all[at + 1]);
        else if (e.key === 'ArrowUp') go(all[at - 1]);
        else if (e.key === 'ArrowRight') { if (b.open && !open) toggle(box, b, depth, true); else if (b.open) go(all[at + 1]); }
        else if (e.key === 'ArrowLeft') { if (open) toggle(box, b, depth, false); else go(box.parentElement.closest('.snmp-item')?.firstElementChild); }
        else if ((e.key === 'Enter' || e.key === ' ') && b.open) toggle(box, b, depth);
        else return;
        e.preventDefault();
    });
    async function drawTree() {
        round++;
        const now = round, q = search.value.trim(), next = el('div');
        if (!await fill(next, q ? { q } : {}, 0) || now !== round) return;
        pick(null, null);
        if (!next.children.length) next.append(el('p', 'empty flat', 'Nichts gefunden.'));
        tree.replaceChildren(...next.childNodes);
        const more = tree.querySelector(':scope > .snmp-more');
        // Die Schaltfläche zeigt auf den Behälter von vorhin.
        if (more) { const again = more.cloneNode(true); again.addEventListener('click', () => { again.disabled = true; fill(tree, q ? { q } : {}, 0).then(ok => { if (!ok) again.disabled = false; }); }); more.replaceWith(again); }
        if (tree.firstElementChild?.firstElementChild) tree.firstElementChild.firstElementChild.tabIndex = 0;
        // Das Übliche steht gleich offen da.
        const first = tree.firstElementChild;
        if (!q && first?.firstElementChild?.snmp?.open) toggle(first, first.firstElementChild.snmp, 0, true);
    }

    // ---- Liste ----
    const found = () => { const words = search.value.toLowerCase().split(/\s+/).filter(Boolean); return !values ? [] : words.length ? values.filter(v => { const t = `${v[0]} ${v[1]} ${v[2]}`.toLowerCase(); return words.every(w => t.includes(w)); }) : values; };
    function row(v) {
        const tr = el('tr');
        tr.append(el('td', v[0] ? null : 'muted', v[0] || 'Ohne Namen'), el('td', 'mono', v[1]), el('td', 'snmp-cell', v[2]), el('td', null, v[3]), el('td', null, v[4] || '–'));
        return tr;
    }
    const filter = window.bastionFilter.attach(table, { items: found, row, change: () => { foot.reset(); drawList(); } });
    const foot = window.bastionPaging.footerAfter(table.closest('.table-scroll'), 'snmp-values', () => drawList());
    function drawList() {
        const part = foot.slice(filter.apply(found()));
        if (part.length) { table.tBodies[0].replaceChildren(...part.map(row)); return; }
        const td = el('td', 'empty', 'Nichts gefunden.'), tr = el('tr');
        td.colSpan = 5; tr.append(td);
        table.tBodies[0].replaceChildren(tr);
    }
    async function need() {
        if (values) return true;
        try { values = await get('SnmpList'); return true; } catch { window.bastionToast('Die Werte lassen sich gerade nicht laden.', 'error'); return false; }
    }
    async function show() {
        card.querySelectorAll('[data-snmp-view]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.snmpView === view)));
        tree.hidden = view !== 'tree';
        listBox.hidden = view !== 'list';
        if (view === 'tree') return drawTree();
        detail.hidden = true;
        if (await need()) { foot.reset(); drawList(); }
    }
    card.querySelectorAll('[data-snmp-view]').forEach(b => b.addEventListener('click', () => { view = b.dataset.snmpView; show(); }));
    let wait = 0;
    search.addEventListener('input', () => { clearTimeout(wait); wait = setTimeout(show, 250); });

    $('csv').addEventListener('click', async () => {
        if (!await need()) return;
        const rows = view === 'list' ? filter.apply(found()) : found();
        // Zellen, die eine Tabellenkalkulation als Formel lesen würde, bekommen einen Apostroph davor.
        const cell = v => { let t = String(v ?? '').replace(/\r?\n/g, ' '); if (/^[=+\-@\t]/.test(t) && !/^-?\d+([.,]\d+)?$/.test(t)) t = "'" + t; return /[";]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t; };
        const a = el('a');
        a.href = URL.createObjectURL(new Blob(['\ufeff' + [['Name', 'OID', 'Wert', 'Typ', 'Modul'], ...rows].map(l => l.map(cell).join(';')).join('\r\n')], { type: 'text/csv;charset=utf-8' }));
        a.download = `snmp-werte-${new Date().toISOString().slice(0, 10)}.csv`;
        a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 2000);
        window.bastionToast(`${num(rows.length)} ${rows.length === 1 ? 'Wert' : 'Werte'} exportiert.`, 'ok');
    });

    // ---- Lesen ----
    const dialog = document.querySelector('[data-snmp-dialog]');
    readButton?.addEventListener('click', () => dialog.showModal());
    dialog?.querySelectorAll('[data-net-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
    dialog?.querySelector('form').addEventListener('submit', async e => {
        e.preventDefault();
        const f = e.target, go = f.querySelector('[type=submit]');
        go.disabled = true;
        const a = await post('SnmpStart', { max: f.elements.max.value, vendor: f.elements.vendor.checked });
        go.disabled = false;
        if (!a.ok) { window.bastionToast(a.message, 'error'); return; }
        dialog.close();
        running({ running: true, count: 0, max: 1, seconds: 0 });
        watch();
    });
    $('stop').addEventListener('click', async e => { e.currentTarget.disabled = true; await post('SnmpStop'); $('stop').disabled = false; });

    // Mit einer neuen MIB bekommen auch die schon gelesenen Werte Namen.
    window.addEventListener('bastion:mibs', () => load());
    load();
})();
