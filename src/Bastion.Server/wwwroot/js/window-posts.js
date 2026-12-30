// Bastion RMM – Hinweise und Links im Agent-Fenster (ab 0.113.0), „Einstellungen“, „Agent-Oberfläche“.
(() => {
    'use strict';
    const root = document.querySelector('[data-window-posts]'); if (!root) return;
    const { el, call, field, input, select } = window.bastionDom, customers = JSON.parse(root.querySelector('[data-post-customers]').textContent);
    function edit(kind, p) {
        const note = kind === 'note', f = bastionDialog(p ? note ? 'Hinweis bearbeiten' : 'Link bearbeiten' : note ? 'Neuer Hinweis' : 'Neuer Link', 'pm-dialog');
        const title = input(p?.title, { max: 100 }), text = note ? input(p?.text, { lines: 5, max: 1000 }) : input(p?.text, { max: 1000 }), who = select([['', 'Alle Kunden']], '');
        for (const c of customers) { const o = new Option(c.name, c.id); o.translate = false; who.add(o); }
        who.dataset.search = ''; who.value = p?.customer ?? '';
        const level = select([['info', 'Normal'], ['warn', 'Wichtig, steht oben und ist farbig']], p?.level ?? 'info'), from = input(p?.from, { type: 'datetime-local' }), until = input(p?.until, { type: 'datetime-local' });
        if (!note) text.placeholder = 'https://hilfe.example.de';
        f.content.append(field(note ? 'Überschrift' : 'Beschriftung', title), note ? field('Text', text) : field('Adresse', text, 'https, http, mailto oder tel. Eine E-Mail-Adresse geht auch ohne „mailto:“.'), field('Gilt für', who),
            ...(note ? [field('Wichtigkeit', level), el('div', 'post-times', field('Sichtbar ab', from, 'Leer = sofort'), field('Sichtbar bis', until, 'Leer = bis du ihn löschst'))] : []));
        const error = el('p', 'av-error'); error.hidden = true; error.setAttribute('role', 'alert'); f.actions.before(error);
        f.ok.textContent = 'Speichern';
        f.ok.addEventListener('click', async () => {
            f.ok.disabled = true; error.hidden = true;
            try {
                const r = await call('/settings/agent-interface?handler=Post', { id: p?.id, kind, customer: who.value || null, title: title.value, text: text.value, level: level.value, from: from.value || null, until: until.value || null });
                if (!r.ok) throw new Error(r.message);
                window.bastionDialogSaved?.(f.d); f.d.close(); bastionToast(r.message, 'ok');
                const at = new URL(location); at.searchParams.set('tab', 'hinweise'); setTimeout(() => location.replace(at), 700);
            } catch (x) { error.textContent = bastionSay(x.message); error.hidden = false; f.ok.disabled = false; }
        });
        title.focus();
    }
    document.addEventListener('click', e => {
        const add = e.target.closest('[data-post-new]'), row = e.target.closest('[data-post-edit]')?.closest('tr');
        if (add) edit(add.dataset.postNew);
        else if (row) { const p = JSON.parse(row.dataset.post); edit(p.kind, p); }
    });
})();
