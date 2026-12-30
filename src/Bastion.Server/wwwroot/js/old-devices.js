// Alte Geräte (ab 0.114.0): was sich lange nicht gemeldet hat, archivieren oder löschen, dazu das Archiv.
(() => {
    'use strict';
    const root = document.querySelector('[data-old-devices]');
    if (!root) return;
    const { el, button, iconButton, input, field, check, call, finds } = window.bastionDom, $ = s => root.querySelector(s);
    const P = { box: 'M4 5h16v5H4zM4 10v9h16v-9M9 14h6', back: 'M9 7L4 12l5 5M4 12h11a5 5 0 0 1 0 10', bin: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3' };
    const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
    const table = $('table'), body = table.tBodies[0], links = [...root.querySelectorAll('[data-old-view]')], q = $('[data-old-q]'), days = $('[data-old-days]'), Store = 'bastion.old.days';
    let view = new URLSearchParams(location.search).get('view') === 'archive' ? 'archive' : 'old', rows = null;
    q.value = new URLSearchParams(location.search).get('q') ?? '';
    try { const own = localStorage.getItem(Store); if ([...days.options].some(o => o.value === own)) days.value = own; } catch { }
    const post = async (handler, values) => { try { return await call('?handler=' + handler, values); } catch (e) { return { ok: false, message: e.message }; } };
    const ids = list => list.map(d => d.id).join(','), count = n => n === 1 ? '1 Gerät' : `${n} Geräte`;
    const day = ms => new Date(ms).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });
    const ago = ms => { const n = Math.floor((Date.now() - ms) / 86400000); return n === 1 ? 'vor 1 Tag' : `vor ${n} Tagen`; };
    async function run(handler, values) {
        const r = await post(handler, values);
        window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 9000);
        if (r.ok) await load();
        return r.ok;
    }
    /** Namen im Fenster, höchstens zehn. */
    const names = list => raw('p', 'old-names', list.slice(0, 10).map(d => d.name).join(', ') + (list.length > 10 ? ` + ${list.length - 10}` : ''));

    function archive(list) {
        const w = window.bastionDialog(list.length === 1 ? 'Gerät archivieren' : `${list.length} Geräte archivieren`), note = input('', { max: 300, placeholder: 'Zum Beispiel: Ausgemustert' });
        w.content.append(names(list), el('p', 'muted', 'Archivierte Geräte verschwinden aus Listen, Alarmen, Jobs und Zählungen. Verlauf, Notizen und gespeicherte Schlüssel bleiben. Du holst sie jederzeit zurück.'));
        const watches = list.reduce((n, d) => n + d.watches, 0);
        if (watches) w.content.append(el('div', 'notice', watches === 1 ? '1 Netzwerkgerät wird von hier aus überwacht. Wähl dafür danach ein anderes Gerät.' : `${watches} Netzwerkgeräte werden von hier aus überwacht. Wähl dafür danach ein anderes Gerät.`));
        w.content.append(field('Notiz', note));
        w.ok.textContent = 'Archivieren';
        w.ok.addEventListener('click', async () => { w.ok.disabled = true; if (await run('Archive', { ids: ids(list), note: note.value })) w.d.close(); else w.ok.disabled = false; });
    }
    const restore = list => run('Restore', { ids: ids(list) });
    function remove(list) {
        const w = window.bastionDialog(list.length === 1 ? 'Gerät löschen' : `${list.length} Geräte löschen`), word = window.bastionSay('entfernen'), typed = input('', { max: 40, placeholder: word });
        const agent = check('Agent deinstallieren, falls sich das Gerät doch noch meldet', true, null, 'Ohne Haken meldet es sich dann als neues Gerät an.'), keys = list.filter(d => d.keys);
        typed.dataset.noDraft = typed.dataset.noDirty = '';
        w.content.append(names(list), el('p', '', 'Verlauf, Notizen, eigene Felder und Kennwörter sind danach weg. Das lässt sich nicht rückgängig machen.'));
        if (keys.length) w.content.append(el('div', 'notice', keys.length === 1 ? 'Für 1 Gerät ist ein BitLocker-Schlüssel gespeichert. Liegt die Festplatte noch irgendwo, archiviere es lieber.' : `Für ${keys.length} Geräte ist ein BitLocker-Schlüssel gespeichert. Liegen die Festplatten noch irgendwo, archiviere sie lieber.`));
        if (list.every(d => d.mayUninstall)) w.content.append(agent); else agent.input.checked = false;
        w.content.append(field(`Zum Bestätigen „${word}“ eintippen`, typed));
        w.ok.textContent = 'Löschen'; w.ok.classList.add('danger'); w.ok.disabled = true;
        typed.addEventListener('input', () => { w.ok.disabled = typed.value.trim().toLowerCase() !== word.toLowerCase(); });
        w.ok.addEventListener('click', async () => { w.ok.disabled = true; if (await run('Delete', { ids: ids(list), archived: view === 'archive', uninstall: agent.input.checked, confirm: typed.value })) w.d.close(); else w.ok.disabled = false; });
        typed.focus();
    }

    const bulk = window.bastionBulk(table, { one: 'Gerät', many: 'Geräte', actions: [
        { label: 'Archivieren …', when: l => l.every(d => !d.archived && d.mayArchive && !d.removing), run: archive },
        { label: 'Zurückholen', when: l => l.every(d => d.archived && d.mayArchive), run: restore },
        { label: 'Löschen …', when: l => l.every(d => d.mayDelete), run: remove },
    ] });
    const tag = t => raw('span', 'tag', t);
    function row(d) {
        const name = d.archived ? raw('strong', null, d.name) : raw('a', null, d.name), at = d.seen ?? d.created;
        if (!d.archived) name.href = `/devices/${d.id}`;
        const hints = [d.removing && el('span', 'badge warn', 'Wird entfernt'), d.keys && el('span', 'badge outline', 'BitLocker-Schlüssel'), d.watches > 0 && el('span', 'badge outline', d.watches === 1 ? 'überwacht 1 Netzwerkgerät' : `überwacht ${d.watches} Netzwerkgeräte`),
            d.archived && el('small', 'muted block', `Archiviert am ${day(d.archived)}`), d.archived && d.by && raw('small', 'muted block', d.by), d.note && raw('span', 'block', d.note)].filter(Boolean);
        const contact = el('td', 'nowrap', d.seen ? day(d.seen) : 'nie', el('small', 'muted block', d.seen ? ago(at) : `angelegt ${ago(at)}`));
        contact.dataset.sort = at;
        const any = d.mayDelete || d.mayArchive;
        return el('tr', null, any ? bulk.cell(d.id, d.name, d) : bulk.cell(), el('td', null, name, el('small', 'muted block', d.type), d.tags.length > 0 && el('span', 'old-tags', ...d.tags.map(tag))), el('td', null, d.customer ? raw('span', null, d.customer) : el('span', 'muted', 'Nicht zugeordnet'), d.site && raw('small', 'muted block', d.site)),
            raw('td', null, d.system || '–'), el('td', null, raw('span', null, d.model || '–'), d.serial && raw('small', 'muted block mono', d.serial)), raw('td', null, d.user || '–'), contact, el('td', null, ...(hints.length ? hints.flatMap(h => [h, ' ']) : [el('span', 'muted', '–')])),
            el('td', 'live-actions', d.mayArchive && !d.removing && (d.archived ? iconButton(P.back, 'Zurückholen', () => restore([d])) : iconButton(P.box, 'Archivieren …', () => archive([d]))), d.mayDelete && iconButton(P.bin, 'Löschen …', () => remove([d]), 'danger')));
    }
    const wanted = () => (rows ?? []).filter(d => finds([d.name, d.customer, d.site, d.system, d.model, d.serial, d.user, d.note, ...d.tags].join(' '), q.value));
    const filter = window.bastionFilter.attach(table, { items: wanted, row, change: () => again() }), foot = window.bastionPaging.footerAfter(table.parentElement, 'old-devices', () => draw());
    const again = () => { foot.reset(); draw(); };
    function draw() {
        filter.refresh();
        const page = foot.slice(filter.apply(wanted()));
        body.replaceChildren(...page.map(row));
        if (!page.length) { const td = el('td', 'empty-row', !rows ? 'Lade …' : rows.length ? 'Nichts passt zum Filter.' : view === 'archive' ? 'Im Archiv ist nichts.' : 'Alle Geräte haben sich in dieser Zeit gemeldet.'); td.colSpan = table.tHead.rows[0].cells.length; body.append(el('tr', null, td)); }
        for (const a of links) { const on = a.dataset.oldView === view; a.classList.toggle('active', on); if (on) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); }
        $('[data-old-days-box]').hidden = view === 'archive';
    }
    const badge = (i, n) => { const b = links[i].querySelector('.count-badge'); b.textContent = n; b.hidden = !n; };
    async function load(silent) {
        const asked = view;
        let r;
        try { r = await call('?' + new URLSearchParams({ handler: 'List', days: days.value, archived: view === 'archive' })); }
        catch (e) { if (silent) throw e; window.bastionToast(e.message, 'error'); return; }
        if (asked !== view || silent && (window.bastionFresh.busy() || window.bastionFresh.same('old-devices', r))) return;
        window.bastionFresh.same('old-devices', r);
        rows = r.rows; badge(1, r.archive); if (view === 'old') badge(0, rows.length);
        draw();
    }
    for (const a of links) a.addEventListener('click', e => {
        if (e.ctrlKey || e.metaKey || e.shiftKey || e.button) return;
        e.preventDefault(); if (view === a.dataset.oldView) return;
        view = a.dataset.oldView; rows = null; history.replaceState(history.state, '', a.href); again(); load();
    });
    q.addEventListener('input', again);
    days.addEventListener('change', () => { try { localStorage.setItem(Store, days.value); } catch { } foot.reset(); load(); });
    draw(); load();
    window.bastionFresh.every(() => load(true), { seconds: 60 });
})();
