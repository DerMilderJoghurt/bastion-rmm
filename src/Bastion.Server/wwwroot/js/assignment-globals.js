// Einstellungen → Zuweisungen (ab 0.70.2): Ausnahmen für alle Zuweisungen und Check-Pakete, je Ausnahme mit zwei Schaltern (ab 0.77.0).
(() => {
    'use strict';
    const box = document.querySelector('[data-asg-global]'), { post, toast, esc, count, dialog, exceptions } = window.bastionAssignments;
    const data = JSON.parse(box.querySelector('[data-asg-data]').textContent), save = box.querySelector('[data-save]');
    let list = data.list, dirty = false;
    const draft = window.bastionDraft({ key: location.pathname, base: structuredClone(list), isDirty: () => dirty, read: () => list, before: box, apply(d) { list = d; draw(); changed(); } });
    function changed() { dirty = true; save.disabled = false; draft.changed(); }
    const draw = () => exceptions(box.querySelector('[data-list]'), { list, items: data.items, canEdit: true, onChange: changed, switches: true });
    draw();
    draft.offer();
    save.addEventListener('click', async () => {
        save.disabled = true;
        const offline = { ok: false, message: 'Keine Verbindung zum Server.' }, p = await post('Preview', list, true).catch(() => offline);
        save.disabled = false;
        if (!p.ok) { toast(p.message, 'error'); return; }
        if (p.rules.length) {
            const part = r => [r.gone ? `${count(r.gone, 'Gerät fällt', 'Geräte fallen')} weg` : '', r.new ? `${count(r.new, 'Gerät kommt', 'Geräte kommen')} dazu` : ''].filter(Boolean).join(', ');
            const d = dialog(`<form method="dialog" class="modal-body"><div class="modal-head"><h2>Globale Ausnahmen speichern?</h2></div><p>Das ändert etwas auf ${count(p.devices, 'Gerät', 'Geräten')}:</p>
                <ul class="asg-devlist asg-remove-list">${p.rules.map(r => `<li><a href="${esc(r.href)}">${esc(r.name)}</a> <span class="muted">${part(r)}</span></li>`).join('')}</ul>
                <div class="modal-actions"><button type="button" class="button secondary" data-cancel>Abbrechen</button><button type="submit" class="button" value="ok">Speichern</button></div></form>`, 'modal');
            await new Promise(done => d.addEventListener('close', done, { once: true }));
            if (d.returnValue !== 'ok') return;
        }
        const r = await post('Save', list, true).catch(() => offline);
        toast(r.message, r.ok ? 'ok' : 'error');
        if (!r.ok) return;
        dirty = false; save.disabled = true;
        draft.saved(structuredClone(list));
    });
})();
