// Reiter „Wartung“ (ab 0.75.0): Sicherungen, Updates und Neustart von Bastion.
(() => {
    'use strict';
    const up = window.bastionUpkeep('/api/maintenance'), Said = 'bastion.maintenance';
    const $ = s => document.querySelector(s), dialog = name => $(`[data-up-dialog="${name}"]`);
    const card = $('[data-up-job]'), line = card.querySelector('.up-bar'), text = card.querySelector('p');
    const demo = !!$('[data-demo-reset]');
    // Was fertig ist, zeigt der Server. Die Meldung soll das Neuladen überstehen.
    const reload = message => { try { sessionStorage.setItem(Said, message); } catch { } location.reload(); };
    addEventListener('DOMContentLoaded', () => { try { const said = sessionStorage.getItem(Said); sessionStorage.removeItem(Said); if (said) window.bastionToast(said, 'ok'); } catch { } });

    const follow = (t, percent) => { card.hidden = false; text.textContent = bastionSay(t); up.bar(line, percent); };
    async function watch(kind) {
        if (kind === 'update') { up.leave('update'); return; }
        follow(kind === 'create' ? 'Datenbank' : 'Sicherung wird geprüft', null);
        const j = await up.job(follow);
        card.hidden = true;
        if (j.error) window.bastionToast(j.error, 'error', 15000);
        else if (j.restarts) up.leave('restore', j.file);
        else if (kind === 'create') reload('Die Sicherung ist fertig und geprüft. Lade sie herunter und heb sie an einem anderen Ort auf.');
    }

    // ---- Fenster ----
    document.querySelectorAll('[data-up-dialog]').forEach(d => d.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => d.close())));
    const open = d => { d.querySelector('form')?.reset(); const e = d.querySelector('form .error'); if (e) e.hidden = true; d.showModal(); };
    function form(d, send) {
        d?.querySelector('form').addEventListener('submit', async e => {
            e.preventDefault();
            const f = e.target, error = f.querySelector('.error'), button = f.querySelector('button[type=submit]');
            if (!button) return;
            button.disabled = true;
            const a = await send(f);
            button.disabled = false;
            if (!a.ok) { error.textContent = bastionSay(a.message); error.hidden = false; return; }
            f.reset(); d.close(); watch(a.job.kind);
        });
    }
    $('[data-up-create]').addEventListener('click', () => open(dialog('create')));
    form(dialog('create'), f => up.post('/backups', { password: f.elements.password.value, password2: f.elements.password2.value }));
    $('[data-up-install]')?.addEventListener('click', () => open(dialog('update')));
    form(dialog('update'), f => up.post('/update', { version: f.dataset.version, password: f.elements.password.value, password2: f.elements.password2.value, replaceBuilt: !!f.elements.built?.checked }));

    // ---- Einspielen ----
    const restoring = dialog('restore'), steps = up.restore(restoring.querySelector('[data-restore]'));
    // Während etwas läuft, soll ein Klick daneben das Fenster nicht schließen.
    restoring.addEventListener('cancel', e => { if (steps.busy()) e.preventDefault(); });
    restoring.querySelector('[data-restore]').addEventListener('restore:back', () => restoring.close());
    $('[data-up-restore]').addEventListener('click', () => { steps.reset(); restoring.showModal(); });

    // ---- Liste ----
    const table = $('table[data-cols="upkeep-backups"]');
    if (table) {
        const remove = name => up.post('/backups/delete', { names: [name] });
        const bulk = window.bastionBulk(table, { one: 'Sicherung', many: 'Sicherungen', remove, done: () => location.reload() });
        for (const tr of table.tBodies[0].rows) {
            const { upFile: name, at, version, size } = tr.dataset;
            tr.querySelector('.sel').replaceWith(bulk.cell(name, at, name));
            tr.querySelector('[data-up-use]')?.addEventListener('click', () => { steps.use(name, `Sicherung vom ${at}, Bastion ${version}, ${up.size(Number(size))}`); restoring.showModal(); });
            tr.querySelector('[data-up-delete]').addEventListener('click', async () => {
                if (!await window.bastionConfirm(`Sicherung vom ${at} löschen? Das lässt sich nicht rückgängig machen.`)) return;
                const a = await remove(name);
                if (a.ok) reload('Die Sicherung ist gelöscht.'); else window.bastionToast(a.message, demo ? 'info' : 'error');
            });
        }
    }

    // ---- Suche und Neustart ----
    const search = $('[data-up-search]');
    search.addEventListener('click', async () => {
        search.disabled = true; follow('Bastion sucht nach Updates', null);
        const a = await up.post('/check-updates');
        if (a.ok) { reload('Die Suche nach Updates ist fertig.'); return; }
        search.disabled = false; card.hidden = true; window.bastionToast(a.message, demo ? 'info' : 'error');
    });
    $('[data-up-restart]').addEventListener('click', async () => {
        if (!await window.bastionConfirm('Bastion neu starten? Alle Benutzer melden sich danach neu an, offene Fernwartungen brechen ab. Die Agents verbinden sich von selbst wieder.')) return;
        const a = await up.post('/restart');
        if (a.ok) up.leave('restart'); else window.bastionToast(a.message, demo ? 'info' : 'error');
    });

    // Solange Bastion Daten lädt, holt sich die Tabelle den Stand selbst.
    const loading = () => [...document.querySelectorAll('[data-up-row][data-state="loading"]')];
    async function refresh() {
        if (!document.hidden) try {
            const r = await fetch(location.pathname, { cache: 'no-store' });
            if (r.ok && !r.redirected) {
                const page = new DOMParser().parseFromString(await r.text(), 'text/html');
                for (const tr of loading()) {
                    const now = page.querySelector(`[data-up-row="${tr.dataset.upRow}"]`);
                    if (!now || now.cells.length !== tr.cells.length) continue;
                    tr.dataset.state = now.dataset.state;
                    [...tr.cells].forEach((cell, i) => { if (cell.innerHTML !== now.cells[i].innerHTML) cell.innerHTML = now.cells[i].innerHTML; });
                }
            }
        } catch { /* beim nächsten Mal */ }
        if (loading().length) setTimeout(refresh, 10000);
    }
    if (loading().length) setTimeout(refresh, 5000);

    // Läuft schon etwas, zum Beispiel nach dem Neuladen der Seite oder von jemand anderem gestartet.
    if (!demo) fetch('/api/maintenance/', { cache: 'no-store' }).then(r => r.ok ? r.json() : null).then(a => { if (a?.job && !a.job.done) watch(a.job.kind); }, () => { });
})();
