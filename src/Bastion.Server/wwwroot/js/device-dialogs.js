// Dialoge für ein oder mehrere Geräte, von jeder Seite aus nutzbar (ab 0.46.0):
// bastionMove([{ id, name, site }], fertig) = zu anderem Kunden verschieben; dazu das Feld „Bis zu einem Zeitpunkt“ im Wartungsdialog.
(() => {
    'use strict';
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const Swap = 'M4 8h14M14 4l4 4-4 4M20 16H6M10 12l-4 4 4 4';
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    let dialog = null;

    function build() {
        dialog = document.createElement('dialog');
        dialog.className = 'modal move-modal';
        dialog.setAttribute('aria-labelledby', 'move-title');
        dialog.innerHTML = `<form method="dialog" class="modal-body">
            <div class="modal-head"><h2 id="move-title">Geräte zu anderem Kunden verschieben</h2><button type="button" class="icon-button" data-close aria-label="Schließen">${ico('M6 6l12 12M18 6L6 18')}</button></div>
            <label class="field"><strong>Ziel-Kunde</strong><select data-customer aria-label="Ziel-Kunde"></select></label>
            <label class="field"><span><strong>Ziel-Standort (optional)</strong> <span class="hint" data-tip="Ohne Auswahl kommt das Gerät an den Hauptsitz des Kunden.">i</span></span><select data-site aria-label="Ziel-Standort"></select></label>
            <div class="move-list"><strong data-count></strong><ul></ul></div>
            <div class="modal-actions"><button type="button" class="button secondary" data-close>Abbrechen</button><button type="submit" class="button" data-go disabled>${ico(Swap)} Verschieben</button></div>
        </form>`;
        document.body.append(dialog);
        dialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
    }

    window.bastionMove = async (devices, done) => {
        if (!devices.length) return;
        if (!dialog) build();
        const q = s => dialog.querySelector(s);
        const customer = q('[data-customer]'), site = q('[data-site]'), go = q('[data-go]');
        let targets;
        try {
            const r = await fetch('/?handler=MoveTargets', { cache: 'no-store', headers: { Accept: 'application/json' } });
            if (!r.ok) throw new Error();
            targets = await r.json();
        } catch { window.bastionToast('Die Kundenliste konnte nicht geladen werden.', 'error'); return; }
        const option = (v, t) => `<option value="${esc(v)}">${esc(t)}</option>`;
        customer.innerHTML = option('', 'Kunde wählen …') + (targets.unassign ? option('none', 'Nicht zugeordnet') : '') + targets.customers.map(c => option(c.id, c.name)).join('');
        const sites = () => {
            const c = targets.customers.find(x => x.id === customer.value);
            site.innerHTML = option('', 'Standort wählen …') + (c?.sites || []).map(s => option(s.id, s.name + (s.main ? ' (Hauptsitz)' : ''))).join('');
            site.disabled = !c?.sites.length;
            go.disabled = !customer.value;
        };
        customer.onchange = sites;
        customer.value = '';
        sites();
        q('[data-count]').textContent = `${devices.length} ${devices.length === 1 ? 'Gerät' : 'Geräte'} ausgewählt`;
        q('ul').innerHTML = devices.map(d => `<li>${ico('M3 4h18v12H3zM8 20h8M12 16v4')}<strong>${esc(d.name)}</strong>${d.site ? `<span>· ${esc(d.site)}</span>` : ''}</li>`).join('');
        q('form').onsubmit = async e => {
            e.preventDefault();
            go.disabled = true;
            let r;
            try {
                const body = new URLSearchParams({ op: 'site', ids: devices.map(d => d.id).join(',') });
                if (customer.value === 'none') body.set('site', 'none');
                else { body.set('customer', customer.value); if (site.value) body.set('site', site.value); }
                const res = await fetch('/?handler=Bulk', { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token() }, body });
                r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
            } catch { r = { ok: false, message: 'Der Server antwortet nicht.' }; }
            window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 8000, { title: devices.length === 1 ? devices[0].name : 'Geräte' });
            if (!r.ok) { go.disabled = false; return; }
            dialog.close();
            if (done) await done(); else setTimeout(() => location.reload(), 900);
        };
        dialog.showModal();
    };
    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-move-device]');
        if (!b) return;
        const d = document.querySelector('[data-recent-device]').dataset;
        b.closest('details')?.removeAttribute('open');
        window.bastionMove([{ id: d.id, name: d.name, site: d.site }]);
    });

    // Wartungsdialog: Zeitpunkt nur bei passender Dauer abfragen, vorbelegt mit morgen 8 Uhr.
    const hours = s => {
        const box = s.closest('form').querySelector('[data-maint-until]'), input = box.querySelector('input'), on = s.value === '-2';
        box.hidden = !on; input.disabled = !on; input.required = on;
        if (on && !input.value) {
            const t = new Date(); t.setDate(t.getDate() + 1);
            input.value = `${t.getFullYear()}-${String(t.getMonth() + 1).padStart(2, '0')}-${String(t.getDate()).padStart(2, '0')}T08:00`;
        }
    };
    document.addEventListener('change', e => { if (e.target.matches?.('[data-maint-hours]')) hours(e.target); });
    document.addEventListener('reset', e => { const s = e.target.querySelector?.('[data-maint-hours]'); if (s) setTimeout(() => hours(s)); });

    // Kachel „Agent“: „Läuft“ in Blau, solange inventarisiert wird, auch wenn jemand anderes es angestoßen hat (ab 0.58.0).
    // Das Skript lädt vor dem Inhalt der Seite, die Kachel gibt es also erst danach.
    const whenReady = go => document.readyState === 'loading' ? document.addEventListener('DOMContentLoaded', go) : go();
    whenReady(() => {
        const badge = document.querySelector('[data-inventory-badge]');
        if (!badge) return;
        let own = false;
        const show = running => {
            badge.textContent = running ? 'Läuft' : badge.dataset.text;
            badge.className = 'badge ' + (running ? 'info' : badge.dataset.inventoryBadge);
        };
        const check = async () => {
            const s = await fetch(badge.dataset.stateUrl, { headers: { Accept: 'application/json' }, cache: 'no-store' }).then(r => r.ok ? r.json() : null).catch(() => null);
            if (!s) return false;
            if (s.at && Date.parse(s.at) > Date.parse(badge.dataset.at || 0)) {
                // Ein Lauf von selbst kann kürzer sein als der Abstand der Abfragen. Dann steht „Läuft“ trotzdem kurz da.
                if (!own && !s.running && !badge.classList.contains('info')) { show(true); await new Promise(ok => setTimeout(ok, 2000)); }
                badge.dataset.at = s.at; badge.dataset.text = 'Bereit'; badge.dataset.inventoryBadge = 'ok';
                const last = document.querySelector('[data-inventory-last]');
                if (last) { last.textContent = 'Letzter Lauf ' + new Date(s.at).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' }).replace(',', ''); last.title = 'gerade eben'; }
            }
            show(own || s.running);
            return s.running;
        };
        document.addEventListener('bastion:inventory', e => { own = !e.detail.done; own ? show(true) : check(); });
        const loop = async running => {
            await new Promise(ok => setTimeout(ok, running ? 2000 : 4000));
            loop(document.hidden ? running : await check());
        };
        loop(badge.dataset.running === '1');
    });

    // Eigener Name (ab 0.70.2): Leer oder der Computername heißt wieder automatisch.
    document.addEventListener('submit', async e => {
        const form = e.target.closest?.('[data-rename]');
        if (!form || form.elements.name.value) return;
        e.preventDefault();
        const { rename: old, computer, max } = form.dataset;
        const name = (await window.bastionPrompt(`Gerät umbenennen? Der Name gilt nur in Bastion, am Gerät selbst bleibt der Computername ${computer}.`, old, { label: 'Name in Bastion', placeholder: computer, maxLength: +max }))?.trim();
        if (name == null || name === old) return;
        form.elements.name.value = name || computer;
        form.requestSubmit();
    });

    // „Jetzt inventarisieren“ (ab 0.46.0): Die Seite bleibt stehen, die Einträge werden erst ersetzt, wenn das neue Inventar da ist.
    document.addEventListener('submit', async e => {
        const form = e.target.closest?.('[data-inventory]');
        if (!form) return;
        e.preventDefault();
        form.closest('details')?.removeAttribute('open');
        const button = form.querySelector('button'), title = { title: form.dataset.inventory };
        if (button.disabled) return;
        button.disabled = true;
        const state = new URL(form.action); state.search = '?handler=InventoryState';
        const signal = done => document.dispatchEvent(new CustomEvent('bastion:inventory', { detail: { done }, cancelable: true }));
        try {
            const res = await fetch(form.action, { method: 'POST', headers: { Accept: 'application/json' }, body: new FormData(form) });
            const r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
            window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 8000, title);
            if (!r.ok || r.waiting) return;
            signal(false);
            for (let i = 0; i < 100; i++) {
                await new Promise(ok => setTimeout(ok, i < 10 ? 1500 : 3000));
                const now = await fetch(state, { headers: { Accept: 'application/json' }, cache: 'no-store' }).then(x => x.ok ? x.json() : null).catch(() => null);
                if (!now?.at || now.at === r.at) continue;
                window.bastionToast('Inventarisierung abgeschlossen.', 'ok', 5000, title);
                // Reiter mit eigener Liste laden selbst nach; die übrigen Seiten einmal neu, wenn gerade nichts bearbeitet wird.
                if (signal(true) && document.querySelector('[data-inventory-page]') && !document.querySelector('dialog[open]') && !document.activeElement?.matches('input, textarea')) location.reload();
                return;
            }
            signal(true);
            window.bastionToast('Vom Gerät kam noch kein neues Inventar. Die bisherigen Einträge bleiben stehen.', 'error', 8000, title);
        } catch { signal(true); window.bastionToast('Der Server antwortet nicht.', 'error', 8000, title); }
        finally { button.disabled = false; }
    });
})();
