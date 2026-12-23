// Bastion RMM – Einstellungen „Erweiterungen“ (ab 0.68.5): Dialoge, Datei prüfen und hochladen.
(() => {
    'use strict';
    const dialog = document.querySelector('[data-ext-upload-dialog]'), form = dialog.querySelector('form');
    const $ = s => dialog.querySelector(s);
    const list = $('[data-ext-result]'), about = $('[data-ext-about]'), refused = $('[data-ext-refused]'), submit = $('[type="submit"]'), input = form.elements.file;
    const token = document.querySelector('input[name="__RequestVerificationToken"]').value;
    let turn = 0;

    document.addEventListener('click', e => {
        const open = e.target.closest('[data-ext-open]');
        if (open) document.getElementById(open.dataset.extOpen).showModal();
        if (e.target.closest('[data-close]')) e.target.closest('dialog')?.close();
    });
    document.querySelector('[data-ext-upload]').addEventListener('click', () => { form.reset(); clear(); dialog.showModal(); });

    function clear() { turn++; list.hidden = about.hidden = refused.hidden = true; submit.disabled = true; }
    function line(text, ok) {
        const li = document.createElement('li'), span = document.createElement('span');
        li.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${ok ? 'M5 12l5 5L20 7' : 'M6 6l12 12M18 6L6 18'}"/></svg>`;
        if (!ok) li.className = 'no';
        span.textContent = text;
        li.append(span);
        return li;
    }
    function refuse(text) { list.replaceChildren(line(text, false)); list.hidden = refused.hidden = false; about.hidden = true; submit.disabled = true; }
    async function send(handler) {
        try {
            const r = await fetch('?handler=' + handler, { method: 'POST', headers: { RequestVerificationToken: token, 'Content-Type': 'application/octet-stream' }, body: input.files[0] });
            if (r.ok && !r.redirected) return await r.json();
            return { ok: false, message: r.status === 413 ? 'Die Datei ist zu groß für eine Erweiterung.' : r.redirected ? 'Bitte neu anmelden.' : `Fehler ${r.status}` };
        } catch { return { ok: false, message: 'Der Server ist gerade nicht erreichbar.' }; }
    }
    input.addEventListener('change', async () => {
        clear();
        const mine = turn;
        if (!input.files[0]) return;
        const r = await send('CheckFile');
        if (mine !== turn) return;
        if (!r.ok) { refuse(r.message); return; }
        list.replaceChildren(line('Vom Herausgeber von Bastion signiert', true), line('Inhalt unverändert', true), line(`Passt zu Bastion ${r.server}`, true));
        const name = document.createElement('strong');
        name.textContent = `${r.name} ${r.version}`;
        about.replaceChildren(name, r.old ? ` ersetzt die vorhandene Version ${r.old}.` : '. Nach dem Hinzufügen ist die Erweiterung noch ausgeschaltet.');
        list.hidden = about.hidden = false;
        submit.disabled = false;
    });
    form.addEventListener('submit', async e => {
        e.preventDefault();
        submit.disabled = true;
        const r = await send('Upload');
        if (r.ok) location.reload(); else refuse(r.message);
    });
})();
