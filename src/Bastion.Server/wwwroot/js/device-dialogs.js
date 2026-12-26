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
            const r = await fetch('/devices?handler=MoveTargets', { cache: 'no-store', headers: { Accept: 'application/json' } });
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
                const res = await fetch('/devices?handler=Bulk', { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token() }, body });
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
    // „Angefordert“, bis der Agent den Beginn gemeldet hat (ab 0.84.3).
    // Das Skript lädt vor dem Inhalt der Seite, die Kachel gibt es also erst danach.
    const whenReady = go => document.readyState === 'loading' ? document.addEventListener('DOMContentLoaded', go) : go();
    whenReady(() => {
        const badge = document.querySelector('[data-inventory-badge]');
        if (!badge) return;
        let state = badge.dataset.state || null;
        const show = next => {
            state = next;
            badge.textContent = next === 'running' ? 'Läuft' : next ? 'Angefordert' : badge.dataset.text;
            badge.className = 'badge ' + (next === 'running' ? 'info' : next ? '' : badge.dataset.inventoryBadge);
        };
        const check = async () => {
            const s = await fetch(badge.dataset.stateUrl, { headers: { Accept: 'application/json' }, cache: 'no-store' }).then(r => r.ok ? r.json() : null).catch(() => null);
            if (!s) return;
            if (s.at && Date.parse(s.at) > Date.parse(badge.dataset.at || 0)) {
                // Ein Lauf von selbst kann kürzer sein als der Abstand der Abfragen. Dann steht „Läuft“ trotzdem kurz da.
                if (!state && !s.state) { show('running'); await new Promise(ok => setTimeout(ok, 2000)); }
                badge.dataset.at = s.at; badge.dataset.text = 'Bereit'; badge.dataset.inventoryBadge = 'ok';
                const last = document.querySelector('[data-inventory-last]');
                if (last) { last.textContent = 'Letzter Lauf ' + new Date(s.at).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit' }).replace(',', ''); last.title = 'gerade eben'; }
            }
            show(s.state);
        };
        document.addEventListener('bastion:inventory', e => { e.detail.done ? check() : show(e.detail.state); });
        const loop = async () => {
            await new Promise(ok => setTimeout(ok, state ? 2000 : 4000));
            if (!document.hidden) await check();
            loop();
        };
        loop();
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

    // Computername im Betriebssystem ändern (ab 0.78.0), unabhängig vom Namen in Bastion.
    document.addEventListener('click', async e => {
        const b = e.target.closest?.('[data-computer-name]');
        if (!b) return;
        b.closest('details')?.removeAttribute('open');
        const { el, iconButton, button, token, check } = window.bastionDom, url = b.dataset.computerName;
        const r = await fetch(url + '?handler=ComputerName', { cache: 'no-store' }).then(x => x.ok && !x.redirected ? x.json() : null, () => null);
        if (!r) { window.bastionToast('Das lässt sich gerade nicht laden.', 'error'); return; }
        const dialog = el('dialog', 'modal'), form = el('form', 'modal-body'), input = el('input'), blocked = r.risks.some(x => x.blocks);
        const field = (label, node, hint) => { const f = el('label', 'field', label, node); if (hint) f.append(el('span', 'muted fine', hint)); return f; };
        input.name = 'name'; input.value = r.name; input.maxLength = r.max; input.required = true; input.autocomplete = 'off'; input.spellcheck = false; input.pattern = '(?!-)(?!.*-$)(?![0-9]+$)[A-Za-z0-9\\-]+'; input.title = 'Buchstaben ohne Umlaute, Ziffern und Bindestriche';
        form.append(el('div', 'modal-head', el('h2', null, 'Computername ändern'), iconButton('M6 6l12 12M18 6L6 18', 'Schließen', () => dialog.close())),
            el('p', 'muted', r.own ? `Das ändert den Namen im Betriebssystem. In Bastion hat das Gerät einen eigenen Namen, „${r.own}“, und der bleibt.` : 'Das ändert den Namen im Betriebssystem. Bastion zeigt ihn danach von selbst.'));
        if (r.risks.length) form.append(el('div', 'notice ' + (blocked ? 'error-box' : 'warn-box'), el('strong', null, blocked ? 'Dieses Gerät lässt sich so nicht umbenennen.' : 'Bitte vorher prüfen'), el('ul', 'cn-risks', ...r.risks.filter(x => !blocked || x.blocks).map(x => el('li', null, x.text)))));
        const ok = button(r.windows ? 'Ändern' : 'Jetzt ändern', ''), error = el('p', 'av-error');
        ok.type = 'submit'; error.hidden = true; error.setAttribute('role', 'alert');
        let restart, account, password, sure = true;
        if (!blocked) {
            form.append(field('Neuer Name', input, r.windows ? `Höchstens ${r.max} Zeichen, ohne Umlaute und Leerzeichen` : 'Ohne Umlaute und Leerzeichen'));
            if (r.domain) {
                account = el('input'); password = el('input'); account.autocomplete = 'off'; password.type = 'password'; password.autocomplete = 'new-password'; account.placeholder = 'DOMÄNE\\Konto';
                form.append(el('div', 'form-row', field('Domänenkonto', account), field('Kennwort', password)), el('p', 'muted fine', 'Es braucht das Recht, Computerkonten zu ändern. Bastion gibt es nur an das Gerät weiter und speichert es nicht. Ohne Angabe versucht es der Computer mit seinem eigenen Konto.'));
            }
            if (r.windows && r.mayRestart) {
                restart = el('select');
                for (const [v, t] of [['-1', 'Später, ich starte selbst neu'], ['300', 'In 5 Minuten, Benutzer werden gewarnt'], ['0', 'Sofort']]) { const o = el('option', null, t); o.value = v; restart.append(o); }
                Object.assign(restart.dataset, { duration: 'seconds', min: 10, max: 86400 });
                form.append(field('Neustart', restart));
            }
            form.append(el('p', 'muted fine', r.windows ? 'Windows verwendet den neuen Namen erst nach einem Neustart.' : 'Der Name gilt sofort. Offene Programme zeigen bis zu ihrem Neustart den alten.'));
            if (r.risks.length) { sure = false; form.append(check('Ich habe die Hinweise gelesen', false, on => { sure = on; ok.disabled = !on; })); ok.disabled = true; }
            form.append(error);
        }
        form.append(el('div', 'modal-actions', button(blocked ? 'Schließen' : 'Abbrechen', 'secondary', () => dialog.close()), !blocked && ok));
        dialog.append(form);
        form.addEventListener('submit', async ev => {
            ev.preventDefault();
            if (!sure) return;
            ok.disabled = true; error.hidden = true;
            const body = new URLSearchParams({ name: input.value.trim(), restart: restart?.value ?? '-1' });
            if (account?.value.trim()) { body.set('account', account.value.trim()); body.set('password', password.value); }
            const a = await fetch(url + '?handler=ComputerName', { method: 'POST', headers: { RequestVerificationToken: token() }, body })
                .then(x => x.ok && !x.redirected ? x.json() : { ok: false, message: x.status === 403 ? 'Dafür fehlt dir das Recht.' : `Fehler ${x.status}` }, () => ({ ok: false, message: 'Keine Verbindung zum Server.' }));
            if (!a.ok) { error.textContent = a.message; error.hidden = false; ok.disabled = false; return; }
            dialog.close();
            window.bastionToast(a.message, 'ok', 8000);
            setTimeout(() => location.reload(), 2500);
        });
        dialog.addEventListener('close', () => dialog.remove());
        document.body.append(dialog); dialog.showModal(); if (!blocked) { input.focus(); input.select(); }
    });

    // Wartet auf das angeforderte Inventar. „seen“ bekommt „requested“ und, sobald der Agent begonnen hat, „running“.
    // true: neues Inventar da; false: „alive“ sagt, dass niemand mehr wartet. Kommt nichts mehr, steht der Grund im Fehler.
    window.bastionAwaitInventory = async (url, at, seen, alive = () => true) => {
        let last = 'requested', quiet = 0;
        for (let i = 0; ; i++) {
            await new Promise(ok => setTimeout(ok, i < 10 ? 1000 : 3000));
            if (!alive()) return false;
            const now = await fetch(url, { headers: { Accept: 'application/json' }, cache: 'no-store' }).then(x => x.ok && !x.redirected ? x.json() : null).catch(() => null);
            if (now?.at && now.at !== at) return true;
            if (now?.state) { quiet = 0; if (now.state !== last) seen(last = now.state); continue; }
            // Kurze Aussetzer übergehen, etwa wenn sich der Agent gerade neu verbindet.
            if (++quiet < (now ? 3 : 10)) continue;
            throw new Error(!now ? 'Der Server antwortet nicht.'
                : !now.online ? 'Das Gerät ist inzwischen offline. Sobald es sich meldet, inventarisiert es sich von selbst.'
                : last === 'running' ? 'Vom Gerät kam noch kein neues Inventar. Die bisherigen Einträge bleiben stehen.'
                : 'Das Gerät hat auf die Anforderung nicht geantwortet. Die bisherigen Einträge bleiben stehen.');
        }
    };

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
        const signal = state => document.dispatchEvent(new CustomEvent('bastion:inventory', { detail: { state, done: !state }, cancelable: true }));
        try {
            const res = await fetch(form.action, { method: 'POST', headers: { Accept: 'application/json' }, body: new FormData(form) });
            const r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
            window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 8000, title);
            if (!r.ok || r.waiting) return;
            signal('requested');
            try {
                await window.bastionAwaitInventory(state, r.at, signal);
                window.bastionToast('Inventarisierung abgeschlossen.', 'ok', 5000, title);
                // Reiter mit eigener Liste laden selbst nach; die übrigen Seiten einmal neu, wenn gerade nichts bearbeitet wird.
                if (signal(null) && document.querySelector('[data-inventory-page]') && !document.querySelector('dialog[open]') && !document.activeElement?.matches('input, textarea')) location.reload();
            } catch (x) { signal(null); window.bastionToast(x.message, 'error', 8000, title); }
        } catch { window.bastionToast('Der Server antwortet nicht.', 'error', 8000, title); }
        finally { button.disabled = false; }
    });
})();
