// Rollen & Rechte (ab 0.46.0): Tabelle Bereich × Rolle mit aufklappbaren Bereichen.
(() => {
    'use strict';
    const dialog = document.getElementById('role-new');
    document.querySelector('[data-role-new]')?.addEventListener('click', () => { dialog.querySelector('form').reset(); dialog.showModal(); dialog.querySelector('[name=name]').focus(); });
    dialog?.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => dialog.close()));

    const root = document.querySelector('[data-matrix]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const heads = [...root.querySelectorAll('th[data-role]')], areas = [...root.querySelectorAll('[data-area]')];
    const cell = (tr, i) => tr.cells[i + 1].firstElementChild;
    // Je Rolle ihre Kästchen (alle Bereiche) und der gespeicherte Stand.
    const roles = heads.map((th, i) => {
        const boxes = [...root.querySelectorAll('.matrix-perm')].map(tr => cell(tr, i));
        return { id: th.dataset.role, name: th.dataset.name, system: 'system' in th.dataset, boxes, saved: new Set(boxes.filter(b => b.checked).map(b => b.dataset.perm)) };
    });
    const checked = r => r.boxes.filter(b => b.checked).map(b => b.dataset.perm);
    let ready = false;
    const changed = r => { const now = checked(r); return now.length !== r.saved.size || now.some(p => !r.saved.has(p)); };

    function set(role, box, on) {
        box.checked = on;
        // Ein Recht schließt andere ein: beim Einschalten kommen sie dazu, beim Ausschalten fallen die weg, die es brauchen.
        for (const other of role.boxes)
            if (on ? box.dataset.implies.split(' ').includes(other.dataset.perm) : other.dataset.implies.split(' ').includes(box.dataset.perm)) other.checked = on;
    }
    function sync() {
        for (const area of areas) {
            const perms = [...area.querySelectorAll('.matrix-perm')];
            roles.forEach((r, i) => {
                const all = cell(area.rows[0], i), n = perms.filter(tr => cell(tr, i).checked).length;
                all.checked = n === perms.length; all.indeterminate = n > 0 && n < perms.length;
            });
        }
        const dirty = roles.filter(changed);
        if (ready) draft.changed();
        heads.forEach((th, i) => th.classList.toggle('chg', dirty.includes(roles[i])));
        document.dispatchEvent(new Event('bastion:dirty'));
    }
    root.addEventListener('change', e => {
        const box = e.target;
        if (!(box instanceof HTMLInputElement)) return;
        const role = roles[box.closest('td').cellIndex - 1];
        if ('all' in box.dataset) {
            const on = box.checked;
            for (const tr of box.closest('tbody').querySelectorAll('.matrix-perm')) set(role, cell(tr, roles.indexOf(role)), on);
        } else set(role, box, box.checked);
        sync();
    });
    root.querySelectorAll('.matrix-head').forEach(tr => tr.querySelector('.matrix-toggle').addEventListener('click', () => {
        const b = tr.querySelector('.matrix-toggle'), open = b.getAttribute('aria-expanded') !== 'true';
        b.setAttribute('aria-expanded', String(open));
        tr.parentElement.querySelectorAll('.matrix-perm').forEach(x => { x.hidden = !open; });
    }));

    // „⋮“ je Rolle.
    const menu = $('[data-matrix-menu]');
    let current = null;
    root.querySelectorAll('[data-role-menu]').forEach(b => b.addEventListener('click', e => {
        e.stopPropagation();
        const role = roles[heads.indexOf(b.closest('th'))];
        if (!menu.hidden && current === role) { menu.hidden = true; return; }
        current = role; menu.hidden = false;
        const rect = b.getBoundingClientRect();
        menu.style.left = Math.max(4, Math.min(rect.left, innerWidth - menu.offsetWidth - 4)) + 'px';
        menu.style.top = Math.max(4, Math.min(rect.bottom + 4, innerHeight - menu.offsetHeight - 4)) + 'px';
    }));
    menu.addEventListener('click', e => {
        const act = e.target.closest('[data-act]')?.dataset.act;
        if (!act) return;
        menu.hidden = true;
        if (act === 'edit' || act === 'scoped') { location.href = `/settings/roles/${current.id}${act === 'scoped' ? '#rechte' : ''}`; return; }
        current.boxes.forEach(b => { b.checked = act === 'all'; });
        sync();
    });
    document.addEventListener('click', e => { if (!menu.contains(e.target)) menu.hidden = true; });
    document.addEventListener('keydown', e => { if (e.key === 'Escape') menu.hidden = true; });
    addEventListener('scroll', () => { menu.hidden = true; }, true);

    /** Für die Speicherleiste der Seite (set-page.js). Eine Änderung je Rolle. */
    async function save() {
        const dirty = roles.filter(changed);
        let r;
        try {
            const res = await fetch('/settings/roles?handler=Matrix', {
                method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: $('input[name="__RequestVerificationToken"]').value },
                body: JSON.stringify(Object.fromEntries(dirty.map(x => [x.id, checked(x)]))),
            });
            r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Der Server antwortet nicht.' }; }
        if (!r.ok) { window.bastionToast(r.message, 'error', 8000); return null; }
        dirty.forEach(x => { x.saved = new Set(checked(x)); }); draft.saved(roles.map(x => [x.id, [...x.saved]])); sync();
        return { ok: true, text: r.message, kind: 'ok' };
    }
    (window.bastionSaves ||= []).push({ count: () => roles.filter(changed).length, save, discard: () => { roles.forEach(r => r.boxes.forEach(b => { b.checked = r.saved.has(b.dataset.perm); })); draft.saved(); } });
    const draft = window.bastionDraft({
        key: '/settings/roles#rechte', base: roles.map(r => [r.id, checked(r)]), isDirty: () => roles.some(changed), before: root,
        read: () => Object.fromEntries(roles.filter(changed).map(r => [r.id, checked(r)])),
        apply(data) {
            roles.forEach(r => { if (Array.isArray(data[r.id])) r.boxes.forEach(b => { if (!b.disabled) b.checked = data[r.id].includes(b.dataset.perm); }); });
            sync();
        },
    });
    sync();
    draft.offer();
    ready = true;
})();
