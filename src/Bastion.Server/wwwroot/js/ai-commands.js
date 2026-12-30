// Seite „KI-Befehle“ (ab 0.96.0). Ausführen am Gerät: ai-command-run.js.
(() => {
    'use strict';
    const table = document.querySelector('[data-ac-list]');
    if (!table) return;
    const { el, iconButton, button, call, finds, finder } = window.bastionDom, body = table.tBodies[0], rows = bastionFresh.list(body, 'tr[data-id]', () => apply()), canManage = !!table.querySelector('th.sel'), may = what => canManage && window.bastionMay('commands.manage.' + what);
    let commands = new Map(JSON.parse(document.getElementById('ai-commands').textContent).map(c => [c.id, c]));
    bastionFresh.data('#ai-commands', list => { commands = new Map(list.map(c => [c.id, c])); });
    const search = document.querySelector('[data-ac-q]'), empty = body.querySelector('[data-ac-empty]'), total = document.querySelector('[data-ac-count]');
    const Saved = 'bastion-saved:' + location.pathname;
    const reload = (text, to = location.pathname) => { try { sessionStorage.setItem(Saved, text); } catch { } location.replace(to); };
    async function post(handler, values, page = '/ai-commands') {
        try {
            const r = await call(page + '?handler=' + handler, values);
            if (!r.ok) bastionToast(r.message, 'error');
            return r;
        } catch (e) { bastionToast(e.message, 'error'); return { ok: false }; }
    }

    function apply() {
        let shown = 0;
        for (const tr of rows) { const hit = finds(tr.dataset.find, search.value); tr.hidden = !hit; if (hit) shown++; }
        empty.hidden = shown > 0;
        total.textContent = shown === rows.length ? `${shown} ${shown === 1 ? 'KI-Befehl' : 'KI-Befehle'}` : `${shown} von ${rows.length}`;
    }
    search.addEventListener('input', apply);

    // ---- KI-Freigabe ----
    const Warning = 'Skript und Ausgabe gehen damit an das KI-Programm, das du mit Bastion verbunden hast.';
    /** Fragt nur beim Freigeben. list = [{ name, changes }] */
    function askRelease(list) {
        const changing = list.filter(c => c.changes).length;
        const effect = list.length === 1 ? (changing ? 'Die KI kann diesen Befehl vorschlagen. Er läuft jedes Mal erst nach deinem Ja.' : 'Die KI darf diesen Befehl auf deinen Geräten sofort ausführen, ohne dich zu fragen.')
            : !changing ? 'Die KI darf diese Befehle auf deinen Geräten sofort ausführen, ohne dich zu fragen.' : changing === list.length ? 'Die KI kann diese Befehle vorschlagen. Sie laufen jedes Mal erst nach deinem Ja.'
                : 'Befehle mit „Nur lesen“ darf die KI sofort ausführen, ohne dich zu fragen. Alle anderen laufen erst nach deinem Ja.';
        return bastionConfirm(`${bastionSay(effect)} ${bastionSay(Warning)}`, { title: list.length === 1 ? `„${list[0].name}“ für die KI freigeben?` : `${list.length} KI-Befehle freigeben?`, ok: 'Freigeben' });
    }
    async function release(list, on) {
        const back = () => { for (const tr of list) tr.querySelector('[data-ac-ai]').checked = tr.dataset.ai === '1'; };
        if (on && !await askRelease(list.map(tr => ({ name: tr.dataset.name, changes: tr.dataset.changes === '1' })))) { back(); return; }
        const r = await post('Release', { ids: list.map(tr => tr.dataset.id).join(','), on });
        if (r.ok) reload(r.message); else back();
    }

    // ---- Bearbeiten ----
    const edit = document.querySelector('[data-ac-edit]'), form = edit.querySelector('form'), tabs = [...edit.querySelectorAll('[data-tab]')], scripts = [...edit.querySelectorAll('[data-ac-script]')];
    const shell = edit.querySelector('[data-ac-shell]'), bash = edit.querySelector('[data-ac-bash]');
    // template = Vorlage, die gerade bearbeitet wird, {} für eine neue, null für einen Befehl. after = was nach dem Speichern oder Schließen kommt.
    let current = null, tab = 'windows', template = null, after = null;
    const releaseRow = edit.querySelector('[data-ac-release]');
    function dots() { for (const b of tabs) b.classList.toggle('filled', !!form.elements[b.dataset.tab].value.trim()); }
    function show(name) {
        tab = name;
        for (const b of tabs) { b.classList.toggle('on', b.dataset.tab === name); b.setAttribute('aria-selected', b.dataset.tab === name); }
        for (const t of scripts) t.hidden = t.dataset.acScript !== name;
        (shell.closest('.asg-combo') ?? shell).hidden = name !== 'windows';
        bash.hidden = name === 'windows';
    }
    for (const b of tabs) b.addEventListener('click', () => show(b.dataset.tab));
    for (const t of scripts) t.addEventListener('input', dots);
    function open(c, copy, as = null, then = null) {
        [template, after] = [as, then];
        current = copy || as ? null : c;
        releaseRow.hidden = !!as;
        form.reset();
        const f = form.elements;
        if (c) {
            f.name.value = copy ? `${c.name} (${bastionSay('Kopie')})`.slice(0, 100) : c.name;
            [f.description.value, f.seconds.value, f.aiAllowed.checked] = [c.description, c.seconds, !copy && !as && c.aiAllowed];
            for (const k of ['windows', 'linux', 'mac']) f[k].value = c[k];
        } else f.seconds.value = 60;
        f.changes.value = String(c ? c.changes : true);
        if (shell.bastionSet) shell.bastionSet(c?.windowsShell || 'powershell'); else shell.value = c?.windowsShell || 'powershell';
        edit.querySelector('[data-ac-title]').textContent = as ? (as.key ? `${bastionSay('Vorlage')}: ${c.name}` : bastionSay('Neue Vorlage')) : current ? c.name : bastionSay('Neuer KI-Befehl');
        dots(); show(['windows', 'linux', 'mac'].find(k => f[k].value) ?? 'windows');
        edit.showModal();
        if (!current && may('edit')) f.name.focus();
    }
    form.addEventListener('submit', async e => {
        e.preventDefault();
        const f = form.elements, values = { name: f.name.value, description: f.description.value, windowsShell: shell.value, windows: f.windows.value, linux: f.linux.value, mac: f.mac.value, changes: f.changes.value, seconds: f.seconds.value, aiAllowed: f.aiAllowed.checked };
        if (template) {
            const { aiAllowed, ...content } = values, r = await post('Command', { key: template.key, ...content }, '/templates');
            if (r.ok) { const next = after; after = null; edit.close(); reload(r.message, next ?? `${location.pathname}?templates`); }
            return;
        }
        // Ist der Befehl schon freigegeben und liest nur, zählt eine Änderung nicht als neue Freigabe. Wird aus „Ändert etwas“ aber „Nur lesen“, läuft er künftig ohne Rückfrage.
        const looser = current?.aiAllowed && current.changes && values.changes === 'false';
        if (values.aiAllowed && (!current?.aiAllowed || looser) && !await askRelease([{ name: values.name, changes: values.changes === 'true' }])) return;
        const r = current ? await post('Save', { id: current.id, ...values }) : await post('Create', values);
        if (r.ok) { edit.close(); reload(r.message); }
    });
    edit.querySelector('[data-close]').addEventListener('click', () => edit.close());
    // Kam jemand von der Seite „Vorlagen“, geht es dorthin zurück.
    edit.addEventListener('close', () => { if (after) location.href = after; });
    document.querySelector('[data-ac-new]')?.addEventListener('click', () => open(null));

    // ---- Zeilen ----
    const gone = list => list.some(tr => tr.dataset.ai === '1') ? 'Die KI kann danach nicht mehr darauf zugreifen. Frühere Ausführungen bleiben im Activity Feed.' : 'Frühere Ausführungen bleiben im Activity Feed.';
    const actions = {
        open: tr => open(commands.get(tr.dataset.id)),
        copy: tr => open(commands.get(tr.dataset.id), true),
        template: async tr => {
            const wanted = await bastionPrompt('Die Vorlage bekommt Skripte, Beschreibung und Höchstdauer, aber keine KI-Freigabe.', tr.dataset.name, { title: 'Als Vorlage speichern', ok: 'Speichern' });
            if (wanted == null) return;
            const r = await post('From', { kind: 'command', id: tr.dataset.id, name: wanted }, '/templates');
            if (r.ok) reload(r.message);
        },
        release: tr => release([tr], tr.dataset.ai !== '1'),
        delete: async tr => {
            if (!await bastionConfirm(gone([tr]), { title: `„${tr.dataset.name}“ löschen?`, ok: 'Löschen', danger: true })) return;
            const r = await post('Delete', { ids: tr.dataset.id });
            if (r.ok) reload(r.message);
        },
    };
    if (canManage) {
        const bulk = bastionBulk(table, {
            need: 'commands.manage.delete',
            one: 'KI-Befehl', many: 'KI-Befehle', text: gone, final: true, reload: true, remove: tr => post('Delete', { ids: tr.dataset.id }),
            actions: [{ label: 'Für die KI freigeben', need: 'commands.manage.share', run: list => release(list, true), when: list => list.some(tr => tr.dataset.ai !== '1') }, { label: 'KI-Freigabe ausschalten', need: 'commands.manage.share', run: list => release(list, false), when: list => list.some(tr => tr.dataset.ai === '1') }],
        });
        bastionFresh.each(body, 'tr[data-id]', tr => tr.prepend(bulk.cell(tr.dataset.id, tr.dataset.name, tr)));
    }
    table.addEventListener('click', e => { const b = e.target.closest('[data-ac-act]'); if (b) actions[b.dataset.acAct](b.closest('tr')); });
    table.addEventListener('change', e => { if (e.target.matches('[data-ac-ai]')) release([e.target.closest('tr')], e.target.checked); });
    table.addEventListener('contextmenu', e => {
        const tr = e.target.closest('tr[data-id]');
        if (!tr || e.shiftKey) return;
        e.preventDefault();
        const item = window.bastionMenu.item;
        window.bastionMenu(e.clientX, e.clientY, tr.dataset.name, [
            item('open', 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', may('edit') ? 'Bearbeiten' : 'Ansehen') + (may('edit') ? item('copy', 'M9 9h11v11H9zM5 15H4V4h11v1', 'Duplizieren') + item('template', 'M4 4h16v5H4zM4 13h7v7H4zM15 13h5v7h-5z', 'Als Vorlage speichern') : '') + (may('share') ? item('release', 'M12 3v9M6.500 6.500a8 8 0 1 0 11 0', tr.dataset.ai === '1' ? 'KI-Freigabe ausschalten' : 'Für die KI freigeben') : '') + window.bastionShare.item(),
            may('delete') ? item('delete', 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', 'Löschen', '', 'danger') : '',
        ], act => act === 'community' ? window.bastionShare('command', tr.dataset.id, tr.dataset.name) : actions[act](tr));
    });

    // ---- Vorlagen ----
    const pick = document.querySelector('[data-ac-pick]');
    if (pick) {
        const Os = { windows: 'Windows', linux: 'Linux', macos: 'macOS' }, templates = JSON.parse(document.getElementById('ai-templates').textContent);
        const list = pick.querySelector('[data-ac-list-templates]'), all = pick.querySelector('[data-ac-all]'), ok = pick.querySelector('[type=submit]'), note = pick.querySelector('[data-ac-picked]');
        const boxes = () => [...list.querySelectorAll('input:not(:disabled)')], chosen = () => boxes().filter(b => b.checked);
        // „Alle auswählen“ gilt für das, was die Suche gerade zeigt. Was vorher gewählt war, bleibt es.
        const seen = () => boxes().filter(b => !b.closest('.ac-template').hidden);
        const sync = () => {
            const n = chosen().length, of = seen(), on = of.filter(b => b.checked).length, away = n - on;
            ok.disabled = !n; note.textContent = away ? `${n} ausgewählt, ${away} davon gerade ausgeblendet` : n ? `${n} ausgewählt` : '';
            all.checked = on > 0 && on === of.length; all.indeterminate = on > 0 && on < of.length; all.disabled = !of.length;
        };
        // ---- Vorlagen ändern ----
        const back = `${location.pathname}?templates`, of = t => ({ kind: 'command', key: t.key });
        const change = async (handler, t) => { const r = await post(handler, of(t), '/templates'); if (r.ok) reload(r.message, back); };
        const editOne = (t, then) => { pick.close(); open(t, false, t, then); };
        const acts = t => t.gone ? [button('Wiederherstellen', 'secondary small', () => change('Reset', t))] : [
            iconButton('M4 20h4L19 9l-4-4L4 16zM13 7l4 4', 'Vorlage bearbeiten', () => editOne(t), 'small'),
            t.changed && iconButton('M3.5 12a8.5 8.5 0 1 0 2.6-6.1M3.5 4v4.5H8', 'Auf das Original zurücksetzen', async () => { if (await bastionConfirm('Deine Änderungen an dieser Vorlage gehen verloren.', { title: `„${t.name}“ zurücksetzen?`, ok: 'Zurücksetzen', danger: true })) change('Reset', t); }, 'small'),
            iconButton('M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', 'Vorlage löschen', async () => { if (await bastionConfirm('Was schon daraus angelegt wurde, bleibt.' + (t.builtIn ? ' Mitgelieferte Vorlagen lassen sich hier später wiederherstellen.' : ''), { title: `„${t.name}“ löschen?`, ok: 'Löschen', danger: true })) change('Delete', t); }, 'small danger'),
        ];
        pick.querySelector('[data-ac-template-new]').addEventListener('click', () => { pick.close(); open(null, false, {}); });
        const asked = new URLSearchParams(location.search), one = templates.find(t => t.key === asked.get('template') && !t.gone);
        if (asked.has('templates') || asked.has('template')) addEventListener('load', () => { history.replaceState(null, '', location.pathname); if (one) editOne(one, '/templates'); else showPick(); });

        const texts = new Map();
        for (const t of templates) {
            const box = el('input'), scriptOf = (name, text) => text && [el('small', 'muted', name), el('pre', 'ac-code', text)];
            box.type = 'checkbox'; box.value = t.key; box.disabled = t.known || t.gone;
            const more = el('details', null, el('summary', 'muted fine', 'Skript ansehen'), ...[scriptOf('Windows', t.windows), scriptOf('Linux', t.linux), scriptOf('macOS', t.mac)].flat());
            const row = el('div', 'ac-template' + (t.known || t.gone ? ' known' : ''), el('label', null, box, el('span', null, el('strong', null, t.name), el('small', 'muted', t.description))),
                el('span', 'ac-tags', t.gone ? el('span', 'badge', 'Gelöscht') : !t.builtIn ? el('span', 'badge brand', 'Eigene') : t.changed && el('span', 'badge warn', 'Angepasst'), t.known && !t.gone && el('span', 'badge', 'Schon da'), el('span', 'badge ' + (t.changes ? 'warn' : 'ok'), t.changes ? 'Ändert etwas' : 'Nur lesen'), ...t.platforms.map(p => el('span', 'badge ac-os', Os[p])), el('span', 'ac-acts', ...acts(t))), more);
            list.append(row);
            texts.set(row, [t.name, t.description, bastionSay(t.changes ? 'Ändert etwas' : 'Nur lesen'), bastionSay(t.gone ? 'Gelöscht' : !t.builtIn ? 'Eigene' : t.changed ? 'Angepasst' : 'Mitgeliefert'), ...t.platforms.map(p => Os[p]), t.windows, t.linux, t.mac].join('\n'));
        }
        const find = finder(list, { text: row => texts.get(row), change: sync });
        pick.querySelector('.ac-pick-bar').before(find.box);
        list.addEventListener('change', sync);
        all.addEventListener('change', () => { for (const b of seen()) b.checked = all.checked; sync(); });
        const showPick = () => { for (const b of boxes()) b.checked = false; find.clear(); pick.showModal(); };
        document.querySelector('[data-ac-templates]').addEventListener('click', showPick);
        pick.querySelector('[data-close]').addEventListener('click', () => pick.close());
        pick.querySelector('form').addEventListener('submit', async e => {
            e.preventDefault();
            const r = await post('Templates', { keys: chosen().map(b => b.value).join(',') });
            if (r.ok) { pick.close(); reload(r.message); }
        });
    }

    let saved = null;
    try { saved = sessionStorage.getItem(Saved); sessionStorage.removeItem(Saved); } catch { }
    if (saved) addEventListener('load', () => bastionToast(saved, 'ok'));
    apply();
    const wanted = commands.get(new URLSearchParams(location.search).get('open'));
    if (wanted) addEventListener('load', () => open(wanted));
    // Ein Skript aus dem KI-Chat oder aus der Bibliothek, siehe ai-chat.js und library-command.js.
    if (new URLSearchParams(location.search).get('new') === 'ai') {
        let given = null;
        try { given = JSON.parse(sessionStorage.getItem('bastion.command.new')); sessionStorage.removeItem('bastion.command.new'); } catch { /* dann eben leer */ }
        history.replaceState(null, '', location.pathname);
        if (given && may('edit')) addEventListener('load', () => { open({ description: '', seconds: 60, windows: '', linux: '', mac: '', changes: true, aiAllowed: false, ...given }, false, { key: null }); template = null; releaseRow.hidden = false; if (given.note) bastionToast(given.note, 'warn', 12000); edit.querySelector('[data-ac-title]').textContent = bastionSay('Neuer KI-Befehl'); });
    }
})();
