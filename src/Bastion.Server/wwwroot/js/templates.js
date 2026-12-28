// Vorlagen für Zuweisungen, Check-Pakete (ab 0.83.0) und KI-Befehle (ab 0.97.2). Den Inhalt ändern deren Editoren selbst.
(() => {
    'use strict';
    const table = document.querySelector('[data-tpl-list]');
    if (!table) return;
    const post = (handler, data) => window.bastionChecks.post('/templates?handler=' + handler, data);
    const rows = [...table.tBodies[0].querySelectorAll('tr[data-id]')], of = tr => ({ kind: tr.dataset.kind, key: tr.dataset.key }), own = tr => tr.dataset.builtin !== '1';
    const reload = text => { if (text) try { sessionStorage.setItem('bastion-saved:' + location.pathname, text); } catch { } location.reload(); };
    const say = r => { if (r.ok) reload(r.message); else bastionToast(r.message, 'error'); };
    const gone = list => 'Was schon daraus angelegt wurde, bleibt.' + (list.some(tr => !own(tr)) ? ' Mitgelieferte Vorlagen lassen sich hier später wiederherstellen.' : '');

    const dialog = document.querySelector('[data-tpl-dialog]'), form = dialog.querySelector('form'), kind = dialog.querySelector('[data-tpl-kind]'), several = !kind.hidden;
    let edited = null;
    function open(tr) {
        form.reset();
        edited = tr || null;
        kind.hidden = !several || !!tr;
        dialog.querySelector('[data-tpl-note]').hidden = !!tr;
        dialog.querySelector('[data-tpl-title]').textContent = tr ? 'Name und Beschreibung' : 'Neue Vorlage';
        dialog.querySelector('[data-tpl-ok]').textContent = tr ? 'Speichern' : 'Anlegen';
        if (tr) { form.elements.name.value = tr.dataset.name; form.elements.hint.value = tr.dataset.hint; }
        dialog.showModal(); form.elements.name.select();
    }
    document.querySelector('[data-tpl-new]').addEventListener('click', () => open());
    dialog.querySelector('[data-close]').addEventListener('click', () => dialog.close());
    form.addEventListener('submit', async e => {
        e.preventDefault();
        const text = { name: form.elements.name.value, hint: form.elements.hint.value };
        if (edited) { say(await post('Rename', { ...of(edited), ...text })); return; }
        const r = await post('Create', { kind: form.elements.kind.value, ...text });
        if (r.ok) location.href = r.extra.href; else bastionToast(r.message, 'error');
    });

    const actions = {
        rename: open,
        copy: async tr => { const r = await post('Duplicate', of(tr)); if (r.ok) location.href = r.extra.href; else bastionToast(r.message, 'error'); },
        reset: async tr => { if (tr.dataset.gone === '1' || await bastionConfirm('Deine Änderungen an dieser Vorlage gehen verloren.', { title: `„${tr.dataset.name}“ zurücksetzen?`, ok: 'Zurücksetzen', danger: true })) say(await post('Reset', of(tr))); },
        delete: async tr => { if (await bastionConfirm(gone([tr]), { title: `„${tr.dataset.name}“ löschen?`, ok: 'Löschen', danger: true })) say(await post('Delete', of(tr))); },
    };
    table.addEventListener('click', e => { const b = e.target.closest('[data-tpl-act]'); if (b) actions[b.dataset.tplAct](b.closest('tr')); });
    const bulk = bastionBulk(table, { one: 'Vorlage', many: 'Vorlagen', text: gone, final: false, reload: true, remove: tr => post('Delete', of(tr)) });
    for (const tr of rows) if (tr.dataset.gone === '1') tr.insertCell(0); else tr.prepend(bulk.cell(tr.dataset.id, tr.dataset.name, tr));

    // Gesucht wird in Name, Beschreibung und „Für“, so wie es dasteht.
    const search = document.querySelector('[data-tpl-q]'), empty = table.querySelector('[data-tpl-empty]'), total = document.querySelector('[data-tpl-count]');
    const text = tr => `${tr.dataset.name}\n${tr.dataset.hint}\n${bastionSay(tr.dataset.label)}`;
    let all = total.textContent;
    bastionFresh.on('[data-tpl-count]', e => { all = e.textContent; });
    function apply() {
        for (const tr of rows) tr.hidden = !window.bastionDom.finds(text(tr), search.value);
        // Gelöschte mitgelieferte stehen in der Liste, zählen unten aber nicht mit.
        const there = rows.filter(tr => tr.dataset.gone !== '1'), shown = there.filter(tr => !tr.hidden).length;
        empty.hidden = !rows.length || rows.some(tr => !tr.hidden);
        total.textContent = shown === there.length ? all : `${shown} von ${there.length}`;
    }
    search.addEventListener('input', apply);
    apply();

    // „Neue Vorlage“ in der Auswahl beim Anlegen führt hierher und nennt die Art.
    const fresh = new URLSearchParams(location.search).get('new');
    if (fresh !== null && form.elements.kind.options.length) addEventListener('load', () => { history.replaceState(null, '', location.pathname); open(); const s = form.elements.kind; if ([...s.options].some(o => o.value === fresh)) { if (s.bastionSet) s.bastionSet(fresh); else s.value = fresh; } });

    let saved = null;
    try { saved = sessionStorage.getItem('bastion-saved:' + location.pathname); sessionStorage.removeItem('bastion-saved:' + location.pathname); } catch { }
    if (saved) addEventListener('load', () => bastionToast(saved, 'ok'));
})();
