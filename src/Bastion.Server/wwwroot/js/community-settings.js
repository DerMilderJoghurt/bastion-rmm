// Einstellungen „Community“ (ab 0.111.0): Konto verbinden und eigene Sammlungen.
(() => {
    'use strict';
    const Page = '/settings/community', { el, field, check, input } = window.bastionDom, K = window.bastionScripts, C = window.bastionCommunity, again = () => location.reload();
    const act = async (handler, values) => { const r = await C.post(handler, values, { page: Page }); if (!r.ok) bastionToast(r.message, 'error', 9000); else again(); };
    function source(row) {
        const f = K.dialog(row ? 'Sammlung bearbeiten' : 'Sammlung hinzufügen', 'lb-m'), d = row?.dataset ?? {}, name = input(d.name ?? '', { max: 100, placeholder: 'z. B. Unsere Sammlung' }), address = input(d.address ?? '', { max: 400, placeholder: 'firma/bastion-sammlung' }), branch = input(d.branch ?? '', { max: 200, placeholder: 'Standard des Repositorys' }), token = input('', { type: 'password', max: 300, placeholder: d.token ? 'Hinterlegt, leer lassen zum Behalten' : 'github_pat_…' }), remove = check('Hinterlegten Token entfernen');
        token.autocomplete = 'new-password'; token.dataset.noDraft = '';
        f.content.append(field('Repository oder Ordner darin', address), el('div', 'lb-2', field('Name', name), field('Branch', branch)), field('Lese-Token', token, 'Nur für ein privates Repository. Es reicht ein Token mit Leserecht auf „Contents“ für genau dieses Repository. Bastion speichert ihn verschlüsselt und zeigt ihn nie wieder an.'), d.token ? remove : '');
        f.ok.textContent = 'Speichern'; f.ok.onclick = () => f.busy(async () => { const r = await C.post('Source', { id: d.id, name: name.value, address: address.value, branch: branch.value, token: token.value, removeToken: remove.input.checked }, { page: Page }); if (!r.ok) { f.say(r.message); return; } f.d.close(); bastionToast(r.message, 'ok'); setTimeout(again, 900); });
    }
    const Acts = {
        connect: () => C.connect(Page, again),
        async disconnect() { if (await bastionConfirm('Bastion löscht die gespeicherten Zugangsdaten. Geteilte Einträge bleiben in der Community, ändern lassen sie sich erst wieder, wenn dasselbe Konto verbunden ist.', { title: 'GitHub-Konto trennen?', ok: 'Trennen', danger: true })) act('Disconnect'); },
        source: () => source(), edit: b => source(b.closest('tr')),
        async remove(b) { const r = b.closest('tr'); if (await bastionConfirm('Was du daraus übernommen hast, bleibt. Neue Fassungen zeigt Bastion dafür nicht mehr an.', { title: `„${r.dataset.name}“ entfernen?`, ok: 'Entfernen', danger: true })) act('DeleteSource', { id: r.dataset.id }); },
    };
    document.addEventListener('click', e => { const b = e.target.closest('[data-cms-act]'); if (b) Acts[b.dataset.cmsAct]?.(b); });
})();
