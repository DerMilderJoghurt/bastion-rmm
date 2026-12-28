// Zuweisungen → Globale Ausnahmen (ab 0.70.2, bis 0.97.2 in den Einstellungen): Ausnahmen für alle Zuweisungen und Check-Pakete, je Ausnahme mit zwei Schaltern (ab 0.77.0).
// Gespeichert wird mit der Leiste unten (set-page.js).
(() => {
    'use strict';
    const box = document.querySelector('[data-asg-global]'), { post, toast, dialog, exceptions, changeList } = window.bastionAssignments;
    const data = JSON.parse(box.querySelector('[data-asg-data]').textContent), idOf = e => `${e.kind}:${e.kind === 'tag' ? e.tag.toLowerCase() : e.id}`;
    let list = data.list, saved = structuredClone(list);
    /** Wie viele Ausnahmen neu, geändert oder entfernt sind. */
    function count() {
        const before = new Map(saved.map(e => [idOf(e), JSON.stringify(e)])), now = new Map(list.map(e => [idOf(e), JSON.stringify(e)]));
        return [...now].filter(([k, v]) => before.get(k) !== v).length + [...before.keys()].filter(k => !now.has(k)).length;
    }
    const draft = window.bastionDraft({ key: location.pathname, base: structuredClone(list), isDirty: () => count() > 0, read: () => list, before: box, apply(d) { list = d; draw(); changed(); } });
    function changed() { draft.changed(); document.dispatchEvent(new Event('bastion:dirty')); }
    const draw = () => exceptions(box.querySelector('[data-list]'), { list, items: data.items, canEdit: true, onChange: changed, switches: true });
    draw();
    draft.offer();
    async function save() {
        const offline = { ok: false, message: 'Keine Verbindung zum Server.' }, p = await post('Preview', list, true).catch(() => offline);
        if (!p.ok) { toast(p.message, 'error'); return null; }
        if (p.rules.length) {
            const d = dialog(`<form method="dialog" class="modal-body"><div class="modal-head"><h2>Globale Ausnahmen speichern?</h2></div>${changeList(p)}
                <div class="modal-actions"><button type="button" class="button secondary" data-cancel>Abbrechen</button><button type="submit" class="button" value="ok">Speichern</button></div></form>`, 'modal');
            await new Promise(done => d.addEventListener('close', done, { once: true }));
            if (d.returnValue !== 'ok') return null;
        }
        const r = await post('Save', list, true).catch(() => offline);
        if (!r.ok) { toast(r.message, 'error'); return null; }
        saved = structuredClone(list);
        draft.saved(structuredClone(list));
        return { ok: true, text: r.message, kind: 'ok' };
    }
    (window.bastionSaves ||= []).push({ count, save, discard() { list = structuredClone(saved); draw(); draft.saved(); } });
})();
