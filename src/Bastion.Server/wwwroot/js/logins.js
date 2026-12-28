// Anmeldeverlauf (ab 0.89.0): mehrere Einträge bestätigen oder löschen, Adresse sperren.
(() => {
    'use strict';
    const table = document.querySelector('[data-logins]');
    if (table?.tHead.querySelector('th.sel')) {
        const post = (form, body) => fetch(form.action, { method: 'POST', body, headers: { Accept: 'text/html' } });
        const fields = form => new URLSearchParams(new FormData(form));
        const bulk = window.bastionBulk(table, {
            one: 'Eintrag', many: 'Einträge', text: 'Im Activity Feed bleiben die Anmeldungen stehen.', reload: true,
            remove: async row => {
                const form = row.querySelector('form[data-delete]'), r = await post(form, fields(form));
                return { ok: r.ok && !/\/forbidden/i.test(r.url), message: r.ok ? '' : `Fehler ${r.status}` };
            },
            actions: [{
                label: 'Bestätigen', when: rows => rows.some(r => r.dataset.open),
                run: async rows => {
                    const open = rows.filter(r => r.dataset.open), form = open[0].querySelector('form'), body = fields(form);
                    body.delete('ids');
                    for (const r of open) body.append('ids', r.dataset.id);
                    try { await post(form, body); } catch { window.bastionToast('Der Server ist nicht erreichbar.', 'error'); return; }
                    location.reload();
                },
            }],
        });
        bastionFresh.each(table.tBodies[0], 'tr[data-id]', row => row.querySelector('.sel').replaceChildren(...bulk.cell(row.dataset.id, row.dataset.name, row).childNodes));
    }
    const dialog = document.querySelector('[data-block-dialog]');
    document.addEventListener('click', e => {
        const b = e.target.closest('[data-block-ip]');
        if (!b || !dialog) return;
        dialog.querySelector('[name="address"]').value = b.dataset.blockIp;
        dialog.querySelector('[data-block-text]').textContent = b.dataset.blockIp;
        dialog.showModal();
    });
    dialog?.addEventListener('click', e => { if (e.target.closest('[data-close]')) dialog.close(); });
})();
