// MIB-Dateien hochladen (ab 0.70.4), in den Einstellungen und an der Seite eines Netzwerkgeräts, dazu die Symbole eines Moduls.
// Danach meldet das Fenster „bastion:mibs“.
(() => {
    'use strict';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const Url = '/settings/mibs', own = location.pathname === Url;
    let busy = false;

    async function send(files, replace) {
        const body = new FormData();
        for (const f of files) body.append('files', f);
        body.append('replace', replace);
        body.append('__RequestVerificationToken', document.querySelector('input[name="__RequestVerificationToken"]').value);
        const r = await fetch(`${Url}?handler=Upload`, { method: 'POST', body });
        if (r.status === 413) return { ok: false, message: 'Die Dateien sind zusammen zu groß. Lade sie einzeln hoch oder als ZIP.' };
        return r.ok && !r.redirected ? r.json() : { ok: false, message: `Fehler ${r.status}` };
    }
    async function upload(files) {
        files = [...files];
        if (!files.length || busy) return;
        busy = true;
        document.querySelectorAll('[data-mib-upload]').forEach(b => b.classList.add('busy'));
        try {
            let a = await send(files, false);
            if (a.ok && a.existing.length) {
                if (!await window.bastionConfirm(a.existing.length === 1 ? `${a.existing[0]} gibt es schon, aber mit anderem Inhalt.` : 'Diese Module gibt es schon, aber mit anderem Inhalt:', { title: 'Vorhandene MIB ersetzen?', ok: 'Ersetzen', items: a.existing.length > 1 ? a.existing : undefined })) return;
                a = await send(files, true);
            }
            if (!a.ok) { window.bastionToast(a.message, 'error'); return; }
            const lines = [];
            if (a.added.length) lines.push(a.added.length === 1 ? `${a.added[0]} hochgeladen.` : `${a.added.length} Module hochgeladen.`);
            if (a.missing.length) lines.push(`Es ${a.missing.length === 1 ? 'fehlt' : 'fehlen'} noch: ${a.missing.slice(0, 5).join(', ')}${a.missing.length > 5 ? ` und ${a.missing.length - 5} weitere` : ''}`);
            lines.push(...a.errors.slice(0, 5));
            if (a.errors.length > 5) lines.push(`und ${a.errors.length - 5} weitere Fehler`);
            const kind = !a.added.length ? 'error' : a.errors.length || a.missing.length ? 'warn' : 'ok';
            // In den Einstellungen kommt die Liste vom Server, die Meldung soll das Neuladen überstehen.
            if (own && a.added.length) { try { sessionStorage.setItem('bastion.mibs', JSON.stringify([lines.join('\n'), kind])); } catch { } location.href = Url; return; }
            window.bastionToast(lines.join('\n'), kind, kind === 'ok' ? undefined : 12000);
            if (a.added.length) window.dispatchEvent(new Event('bastion:mibs'));
        } catch { window.bastionToast('Bastion ist nicht erreichbar.', 'error'); }
        finally { busy = false; document.querySelectorAll('[data-mib-upload]').forEach(b => b.classList.remove('busy')); }
    }
    const picker = el('input');
    picker.type = 'file'; picker.multiple = true; picker.hidden = true;
    picker.addEventListener('change', () => { upload(picker.files); picker.value = ''; });
    document.body.append(picker);
    bastionFresh.each('[data-mib-upload]', b => b.addEventListener('click', () => { b.closest('details.menu')?.removeAttribute('open'); if (!busy) picker.click(); }));
    if (!own) return;

    // toast.js steht erst am Ende der Seite.
    addEventListener('DOMContentLoaded', () => { try { const said = JSON.parse(sessionStorage.getItem('bastion.mibs')); sessionStorage.removeItem('bastion.mibs'); if (said) window.bastionToast(said[0], said[1], said[1] === 'ok' ? undefined : 12000); } catch { } });

    // ---- Ziehen, auf der ganzen Seite ----
    const drop = document.querySelector('[data-mib-drop]');
    let depth = 0;
    const files = e => e.dataTransfer?.types.includes('Files');
    const mark = on => drop.classList.toggle('over', on);
    addEventListener('dragenter', e => { if (files(e)) { depth++; mark(true); } });
    addEventListener('dragleave', e => { if (files(e) && --depth <= 0) { depth = 0; mark(false); } });
    addEventListener('dragover', e => { if (files(e)) e.preventDefault(); });
    addEventListener('drop', e => { if (!files(e)) return; e.preventDefault(); depth = 0; mark(false); upload(e.dataTransfer.files); });

    // ---- Symbole ----
    const dialog = document.querySelector('[data-mib-symbols]'), table = dialog.querySelector('table'), search = dialog.querySelector('input[type=search]');
    let all = [];
    const found = () => { const words = search.value.toLowerCase().split(/\s+/).filter(Boolean); return words.length ? all.filter(s => { const t = s.join(' ').toLowerCase(); return words.every(w => t.includes(w)); }) : all; };
    function row([name, type, oid, text]) {
        const tr = el('tr'), first = el('td'), what = el('td');
        what.append(el('div', 'mib-text', text || '–'));
        first.append(el('strong', 'sw-name', name), el('div', 'muted fine', type));
        if (text.length > 160) what.dataset.tip = text.slice(0, 1000);
        tr.append(first, el('td', 'mono', oid), what);
        return tr;
    }
    const filter = window.bastionFilter.attach(table, { items: found, row, change: () => { foot.reset(); draw(); } });
    const draw = () => {
        const list = foot.slice(filter.apply(found()));
        if (list.length) table.tBodies[0].replaceChildren(...list.map(row));
        else { const td = el('td', 'empty', all.length ? 'Nichts gefunden.' : 'Dieses Modul enthält keine Symbole.'); td.colSpan = 3; const tr = el('tr'); tr.append(td); table.tBodies[0].replaceChildren(tr); }
    };
    const foot = window.bastionPaging.footerAfter(table.closest('.table-scroll'), 'mib-symbols', draw);
    search.addEventListener('input', () => { foot.reset(); draw(); });
    dialog.querySelector('[data-close]').addEventListener('click', () => dialog.close());
    async function show(module) {
        try {
            const r = await fetch(`${Url}?handler=Symbols&module=${encodeURIComponent(module)}`);
            if (!r.ok || r.redirected) throw 0;
            all = await r.json();
        } catch { window.bastionToast('Die Symbole lassen sich gerade nicht laden.', 'error'); return; }
        dialog.querySelector('h2').textContent = module;
        dialog.querySelector('[data-mib-sub]').textContent = `${all.length.toLocaleString(bastionLang.numbers)} ${all.length === 1 ? 'Symbol' : 'Symbole'}`;
        search.value = '';
        foot.reset(); draw();
        dialog.showModal();
    }
    bastionFresh.each('tr[data-module]', tr => {
        tr.dataset.rowDetails = '';
        tr.addEventListener('click', e => { if (!e.target.closest('button, a, input, label, .sel') && !String(getSelection())) show(tr.dataset.module); });
        tr.addEventListener('keydown', e => { if (e.key === 'Enter' && e.target === tr) show(tr.dataset.module); });
    });

    // ---- Gruppen nach Hersteller (ab 0.96.0), zuerst alle zugeklappt (ab 0.96.1) ----
    const list = document.querySelector('[data-mib-list]');
    if (!list) return;
    const Open = 'bastion-mib-open', heads = [...list.querySelectorAll('[data-mib-group]')], mibs = [...list.querySelectorAll('tr[data-module]')];
    let opened = new Set();
    try { opened = new Set(JSON.parse(localStorage.getItem(Open)) || []); } catch { }
    /** Sortiert oder gefiltert gibt es keine zugeklappten Gruppen, sonst fehlten Treffer. */
    function groups() {
        const t = window.bastionFilter.of(list), filtered = Object.keys(t?.read() ?? {}).length > 0, flat = filtered || !!t?.sorted;
        for (const tr of mibs) tr.classList.toggle('mib-closed', !flat && !opened.has(tr.dataset.vendor));
        for (const h of heads) {
            const name = h.dataset.mibGroup, open = flat || opened.has(name);
            h.querySelector('button').setAttribute('aria-expanded', open);
            h.hidden = filtered && !mibs.some(tr => tr.dataset.vendor === name && !tr.classList.contains('cf-out'));
        }
    }
    for (const h of heads) h.querySelector('button').addEventListener('click', () => {
        const name = h.dataset.mibGroup;
        if (!opened.delete(name)) opened.add(name);
        try { localStorage.setItem(Open, JSON.stringify([...opened])); } catch { }
        groups();
    });
    for (const kind of ['bastion:filter', 'bastion:sort']) list.addEventListener(kind, groups);
    addEventListener('DOMContentLoaded', groups);

    async function post(handler, values) {
        const body = new URLSearchParams(values);
        body.append('__RequestVerificationToken', document.querySelector('input[name="__RequestVerificationToken"]').value);
        const r = await fetch(`${Url}?handler=${handler}`, { method: 'POST', body });
        if (!r.ok) return { ok: false, message: `Fehler ${r.status}` };
        return r.redirected ? { ok: true } : r.json();
    }
    /** Kategorie für eine oder mehrere Dateien. Leer heißt: wieder nach dem Hersteller, den Bastion erkennt. */
    function category(rows) {
        const { el: node, field, input } = window.bastionDom, w = window.bastionDialog('Kategorie ändern');
        const now = new Set(rows.map(tr => tr.dataset.vendor)), text = input(rows.every(tr => tr.dataset.manual === '1') && now.size === 1 ? rows[0].dataset.vendor : '', { max: 60 }), known = node('datalist');
        known.id = 'mib-categories'; known.append(...[...new Set([...mibs.map(tr => tr.dataset.vendor), ...[...document.querySelectorAll('.mib-vendors a')].map(a => a.textContent)])].sort((a, b) => a.localeCompare(b, bastionLang.numbers)).map(v => new Option(v, v)));
        text.setAttribute('list', known.id); text.name = 'category';
        w.content.append(node('p', 'muted', rows.length === 1 ? rows[0].dataset.module : `${rows.length} MIBs`), field('Hersteller oder eigene Kategorie', text, 'Leer = Bastion erkennt den Hersteller selbst.'), known);
        w.ok.textContent = bastionSay('Speichern'); w.ok.type = 'submit';
        w.d.querySelector('form').addEventListener('submit', async () => {
            w.ok.disabled = true;
            let r;
            try { r = await post('Category', [...rows.map(tr => ['modules', tr.dataset.module]), ['category', text.value]]); } catch { r = { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
            if (!r.ok) { w.ok.disabled = false; window.bastionToast(r.message, 'error'); return; }
            try { sessionStorage.setItem('bastion.mibs', JSON.stringify([r.message, 'ok'])); } catch { }
            w.d.close(); location.href = Url;
        });
        text.focus();
    }
    list.addEventListener('click', e => { const b = e.target.closest('[data-mib-category]'); if (b && window.bastionMay('settings.mibs')) category([b.closest('tr')]); });
    // bulk.js und dom.js stehen am Ende der Seite.
    addEventListener('DOMContentLoaded', () => {
        const bulk = window.bastionBulk(list, { need: 'settings.mibs',
            one: 'MIB', many: 'MIBs', text: 'Werte daraus stehen danach wieder nur als Nummer da.', reload: true, remove: tr => post('Delete', [['module', tr.dataset.module]]),
            actions: [{ label: 'Kategorie ändern', need: 'settings.mibs', run: category }],
        });
        for (const tr of mibs) tr.querySelector('.sel').replaceChildren(...bulk.cell(tr.dataset.module, tr.dataset.module, tr).childNodes);
    });
})();
