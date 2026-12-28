// Kunden und Standorte löschen, auch mit Geräten darin (ab 0.98.0).
// form[data-place-delete] schickt das Löschen ab. Vorher fragt die Seite den Server, was darin steckt: Sind es Geräte, zeigt die Rückfrage alle Namen,
// fragt nach dem Weg (warten oder sofort) und will das Wort „entfernen“ sehen, wie beim Entfernen eines Geräts.
//   data-place-delete="now"   „Sofort löschen“ ist vorgewählt
// bastionPlaceDelete(formulare) stellt dieselbe Rückfrage für mehrere auf einmal (bulk.js) und ergibt die Angaben fürs Abschicken oder null.
(() => {
    'use strict';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

    async function preview(form) {
        const r = await fetch(form.action.replace(/handler=Delete\b/i, 'handler=DeletePreview'), { headers: { Accept: 'application/json' } });
        if (r.redirected || r.status === 404) throw new Error('Den Eintrag gibt es nicht mehr. Lade die Seite neu.');
        if (r.status === 403) throw new Error('Du darfst Kunden und Standorte nicht löschen.');
        if (!r.ok) throw new Error(`Der Server antwortet mit Fehler ${r.status}. Versuch es gleich noch einmal.`);
        return r.json();
    }

    /** Leere Einträge brauchen nur die einfache Rückfrage. */
    function simple(places) {
        const final = 'Das lässt sich nicht rückgängig machen.', [one] = places;
        if (places.length > 1) return window.bastionConfirm(final, { title: `${places.length} Standorte löschen?`, ok: 'Löschen', danger: true, items: places.map(p => p.name) });
        const sites = one.sites.length ? { items: one.sites } : {};
        const text = one.sites.length === 0 ? final : `${one.sites.length === 1 ? 'Auch sein Standort wird gelöscht.' : `Auch seine ${one.sites.length} Standorte werden gelöscht.`} ${final}`;
        return window.bastionConfirm(text, { title: one.site ? `Standort „${one.name}“ löschen?` : `Kunden „${one.name}“ löschen?`, ok: 'Löschen', danger: true, ...sites });
    }

    function full(places, now) {
        const [one] = places, single = places.length === 1, all = places.flatMap(p => p.devices.map(d => ({ ...d, place: single ? d.site : p.name })));
        const agents = all.filter(d => !d.network && !d.gone), nets = all.filter(d => d.network).length, away = agents.filter(d => !d.online).length, sites = single && !one.site ? one.sites.length : 0;
        const d = el('dialog', 'modal place-delete');
        d.innerHTML = '<form method="dialog" class="modal-body"><div class="modal-head"><svg class="modal-icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3l10 18H2zM12 10v5M12 18v.01" /></svg><h2></h2></div><p data-intro></p><ul class="place-devices" tabindex="0"></ul><p class="place-away" data-away hidden></p><fieldset class="ask-choices" hidden></fieldset><label class="confirm"><span></span><input autocomplete="off" spellcheck="false" /></label><div class="modal-actions"><button type="button" class="button secondary" data-cancel></button><button type="submit" class="button danger-solid" value="ok" disabled></button></div></form>';
        const at = s => d.querySelector(s);
        at('h2').textContent = !single ? `${places.length} Standorte löschen` : one.site ? `Standort „${one.name}“ löschen` : `Kunden „${one.name}“ löschen`;
        at('[data-intro]').append(...[
            all.length === 1 ? (!single ? 'Darin ist noch 1 Gerät.' : one.site ? 'Am Standort ist noch 1 Gerät.' : 'Beim Kunden ist noch 1 Gerät.')
                : !single ? `Darin sind noch ${all.length} Geräte.` : one.site ? `Am Standort sind noch ${all.length} Geräte.` : `Beim Kunden sind noch ${all.length} Geräte.`,
            agents.length === 0 ? (nets === 0 ? 'Der Agent ist dort schon weg.' : nets === 1 ? 'Das Netzwerkgerät verschwindet nur aus Bastion.' : 'Die Netzwerkgeräte verschwinden nur aus Bastion.')
                : all.length === 1 ? 'Der RMM-Agent darauf wird deinstalliert.'
                    : agents.length === all.length ? 'Auf allen wird der RMM-Agent deinstalliert.'
                        : [agents.length === 1 ? 'Auf einem davon wird der RMM-Agent deinstalliert.' : `Auf ${agents.length} davon wird der RMM-Agent deinstalliert.`,
                            nets === 0 ? '' : nets === 1 ? 'Das Netzwerkgerät verschwindet nur aus Bastion.' : 'Die Netzwerkgeräte verschwinden nur aus Bastion.'].join(' ').trim(),
            sites === 1 ? 'Auch der Standort wird gelöscht.' : sites ? `Auch die ${sites} Standorte werden gelöscht.` : '',
            'Das lässt sich nicht rückgängig machen.',
        ].filter(Boolean).flatMap((t, i) => { const s = el(i === 1 && agents.length ? 'strong' : 'span', '', t); return i ? [' ', s] : [s]; }));
        at('.place-devices').append(...all.map(x => {
            const li = el('li'), name = el('span', 'place-device', x.name);
            if (x.place) name.append(el('span', 'muted', ` · ${x.place}`));
            li.append(name);
            if (x.state) li.append(el('span', `status removing ${x.stateKey}`, x.state));
            else if (x.network) li.append(el('span', 'badge', 'Netzwerkgerät'));
            else if (!x.online) li.append(el('span', 'status offline', 'Offline'));
            return li;
        }));
        if (away) {
            at('[data-away]').hidden = false;
            at('[data-away]').textContent = away === 1 ? '1 Gerät ist gerade offline. Sein Agent deinstalliert sich, sobald es sich wieder meldet.' : `${away} Geräte sind gerade offline. Ihre Agents deinstallieren sich, sobald sie sich wieder melden.`;
        }
        if (agents.length) {
            const set = at('fieldset');
            set.hidden = false;
            for (const [value, label, hint] of [
                ['wait', 'Warten, bis alle Agents weg sind', 'Der Eintrag bleibt als „Wird gelöscht“ stehen, bis jedes Gerät bestätigt hat. Klappt etwas nicht, siehst du den Grund. Bis dahin kannst du noch abbrechen.'],
                ['now', 'Sofort löschen', 'Alles verschwindet gleich aus Bastion. Jeder Agent deinstalliert sich, sobald er sich das nächste Mal meldet. Ob das geklappt hat, steht nur noch im Activity Feed.'],
            ]) {
                const choice = el('label', 'ask-choice' + (value === 'now' ? ' danger' : '')), radio = el('input'), box = el('span');
                radio.type = 'radio'; radio.name = 'way'; radio.value = value; radio.checked = (value === 'now') === now;
                box.append(el('strong', '', label), el('span', 'muted fine', hint));
                choice.append(radio, box); set.append(choice);
            }
        }
        const input = at('.confirm input'), ok = at('button[type="submit"]');
        at('.confirm span').textContent = `Zum Bestätigen „${one.word}“ eintippen`;
        input.placeholder = one.word;
        input.addEventListener('input', () => { ok.disabled = input.value.trim().toLowerCase() !== one.word.toLowerCase(); });
        at('[data-cancel]').textContent = 'Abbrechen';
        ok.textContent = 'Endgültig löschen';
        return new Promise(resolve => {
            at('[data-cancel]').addEventListener('click', () => d.close(''));
            d.addEventListener('close', () => {
                const yes = d.returnValue === 'ok';
                const fields = { withDevices: 'true', now: String(!agents.length || at('input[value="now"]').checked), confirm: input.value.trim() };
                d.remove();
                resolve(yes ? fields : null);
            });
            document.body.append(d);
            d.showModal();
            input.focus();
        });
    }

    window.bastionPlaceDelete = async (forms, now = false) => {
        let places;
        try { places = await Promise.all(forms.map(preview)); }
        catch (e) { await window.bastionAlert(e instanceof TypeError ? 'Der Server ist nicht erreichbar.' : e.message, { title: 'Löschen geht gerade nicht' }); return null; }
        const denied = places.find(p => p.denied);
        if (denied) { await window.bastionAlert(denied.denied, { title: 'Löschen geht nicht' }); return null; }
        return places.some(p => p.devices.length) ? full(places, now) : await simple(places) ? {} : null;
    };

    let busy = false;
    document.addEventListener('submit', async e => {
        const form = e.target;
        if (!(form instanceof HTMLFormElement) || form.dataset.placeDelete === undefined || form.placeAsked) return;
        e.preventDefault();
        if (busy) return;
        busy = true;
        try {
            const fields = await window.bastionPlaceDelete([form], form.dataset.placeDelete === 'now');
            if (!fields) return;
            for (const [name, value] of Object.entries(fields)) { const i = el('input'); i.type = 'hidden'; i.name = name; i.value = value; form.append(i); }
            form.placeAsked = true;
            form.requestSubmit();
        } finally { busy = false; }
    });
})();
