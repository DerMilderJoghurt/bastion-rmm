// „Gerät ersetzen“ (ab 0.114.0): Das neue Gerät übernimmt vom alten Tags, Felder, Notizen, Zuweisungen, Programme und mehr. Erst das alte Gerät wählen, dann was mitkommt.
(() => {
    'use strict';
    const { el, input, call, check, finds, button } = window.bastionDom;
    const Labels = {
        tags: 'Tags', fields: 'Eigene Felder', notes: 'Notizen', contact: 'Ansprechpartner und Links', assignments: 'Zuweisungen und Ausnahmen', jobs: 'Jobs', checks: 'Eigene Checks', monitor: 'Überwachung von Netzwerkgeräten', software: 'Programme',
    }, Few = 8, Many = 100;
    const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
    const day = at => new Date(at).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });

    /** Namen mit Komma, ab dem neunten hinter einem Knopf. */
    function names(list) {
        const p = raw('p', 'muted rep-names', list.slice(0, Few).join(', '));
        if (list.length <= Few) return p;
        const more = button(`${list.length - Few} weitere`, 'link small', () => p.replaceChildren(list.join(', ')));
        more.translate = true; p.append(' ', more);
        return p;
    }

    async function start(id, name) {
        const w = window.bastionDialog('Gerät ersetzen', 'wide rep'), url = `/devices/${id}`;
        w.ok.hidden = true;
        const say = text => w.content.replaceChildren(el('p', 'muted', text));
        say('Lade …');
        let list;
        try { list = (await call(`${url}?handler=Replace`)).devices; } catch (e) { say(e.message); return; }
        list.sort((a, b) => b.same - a.same);
        choose();

        // ---------- 1. Das alte Gerät ----------
        function choose() {
            const q = input('', { type: 'search', placeholder: 'Gerät suchen' }); q.className = 'rep-q'; const box = el('div', 'rep-devices');
            const draw = () => {
                const hits = list.filter(d => finds([d.name, d.site, d.user, d.system].join(' '), q.value));
                box.replaceChildren(...hits.slice(0, Many).map(d => {
                    const b = el('button', 'rep-device', el('span', null, raw('strong', null, d.name), raw('small', 'muted', [d.system, d.site, d.user].filter(Boolean).join(' · '))),
                        el('small', 'muted', d.online ? 'online' : d.seen ? `zuletzt am ${day(d.seen)}` : 'nie gemeldet'), d.archived && el('span', 'badge', 'Archiv'));
                    b.type = 'button'; b.addEventListener('click', () => plan(d));
                    return b;
                }), !hits.length && el('p', 'muted', list.length ? 'Nichts passt zur Suche.' : 'Bei diesem Kunden gibt es kein anderes Gerät.'), hits.length > Many && el('p', 'muted', 'Es gibt mehr Treffer. Bitte genauer suchen.'));
            };
            q.addEventListener('input', draw);
            w.ok.hidden = true;
            w.content.replaceChildren(el('p', null, 'Welches Gerät löst ', raw('strong', null, name), ' ab?'), q, box);
            draw(); q.focus();
        }

        // ---------- 2. Was mitkommt ----------
        async function plan(old) {
            say('Lade …');
            let p;
            try { p = await call(`${url}?` + new URLSearchParams({ handler: 'Replace', old: old.id })); if (!p.ok) throw new Error(p.message); } catch (e) { say(e.message); return; }
            const on = new Map(), some = p.programs.filter(x => !x.problem), chosen = new Set(some.filter(x => !x.system).map(x => x.id));
            // Auswahl der Programme, hängt unter der Zeile „Programme“.
            const q = input('', { type: 'search', placeholder: 'Programm suchen' }), count = el('span', 'muted'), body = el('ul');
            const mark = all => { chosen.clear(); if (all) for (const x of some) chosen.add(x.id); draw(); };
            const pick = el('div', 'rep-pick', el('div', 'rep-pick-head', q, count, button('Alle', 'link small', () => mark(true)), button('Keine', 'link small', () => mark(false))), body);
            q.addEventListener('input', () => draw());
            const rows = p.parts.map(part => {
                const n = part.names.length, free = !part.right && n > 0;
                if (free) on.set(part.key, part.key !== 'software' || chosen.size > 0);
                const c = check(Labels[part.key], !!on.get(part.key), v => { on.set(part.key, v); if (part.key === 'software') pick.hidden = !v; go(); });
                c.input.disabled = !free;
                const row = el('li', free ? null : 'off', c, n > 0 && el('span', 'badge', n));
                if (part.right && n > 0) row.append(el('p', 'muted', 'Dafür fehlt das Recht „', el('span', null, part.right), '“.'));
                else if (!n) row.append(el('p', 'muted', part.key === 'software' && p.noSoftware ? 'Die Programme des alten Geräts sind nicht bekannt, oder die Betriebssysteme passen nicht zusammen.' : 'Nichts zu übernehmen.'));
                else { if (part.key !== 'software') row.append(names(part.names)); if (part.hint) row.append(el('p', 'muted', part.hint)); }
                if (part.key === 'software' && free) row.append(pick);
                return row;
            });
            const archive = check('Das alte Gerät danach archivieren', p.archive === '', null, p.archive === 'done' ? 'Es liegt schon im Archiv.' : p.archive === 'denied' ? 'Dafür fehlt dir das Recht.' : p.archive === 'online' ? 'Es ist gerade online. Archivieren geht unter „Alte Geräte“, sobald es aus ist.'
                : 'Es verschwindet aus Listen und Alarmen und lässt sich jederzeit zurückholen.');
            archive.input.disabled = p.archive !== ''; archive.input.addEventListener('change', go);
            const back = button('Anderes Gerät', 'link small', choose);
            w.content.replaceChildren(...[el('p', null, raw('strong', null, name), ' übernimmt von ', raw('strong', null, old.name), ' ', back), el('ul', 'rep-parts', ...rows),
                p.byHand.length > 0 && el('details', 'rep-hand', el('summary', null, p.byHand.length === 1 ? '1 Programm gibt es in keiner Paketquelle' : `${p.byHand.length} Programme gibt es in keiner Paketquelle`), el('p', 'muted', 'Diese installierst du selbst:'), raw('p', null, p.byHand.join(', '))),
                p.workflows > 0 && el('p', 'muted', p.workflows === 1 ? 'Ein Workflow nennt das alte Gerät namentlich. Das änderst du dort selbst.' : `${p.workflows} Workflows nennen das alte Gerät namentlich. Das änderst du dort selbst.`),
                archive, el('p', 'muted', 'Verlauf, gespeicherte Zugänge, Admin-Kennwörter und BitLocker-Schlüssel bleiben beim alten Gerät.')].filter(Boolean));
            draw(); w.ok.textContent = 'Übernehmen'; w.ok.hidden = false; go();
            w.ok.onclick = async () => {
                w.ok.disabled = true;
                let r;
                try { r = await call(`${url}?handler=Replace`, { old: old.id, parts: [...on].filter(x => x[1]).map(x => x[0]).join(','), packages: on.get('software') ? [...chosen].join('\n') : '', archive: archive.input.checked && !archive.input.disabled }); }
                catch (e) { r = { ok: false, message: e.message }; }
                if (!r.ok) { window.bastionToast(r.message, 'error', 9000); w.ok.disabled = false; return; }
                // Die Meldung zeigt bulk.js nach dem Laden.
                w.d.close();
                try { sessionStorage.setItem('bastion.bulk.done', JSON.stringify([[r.message, 'ok']])); } catch { }
                location.reload();
            };

            function go() { w.ok.disabled = ![...on.values()].some(Boolean) && !(archive.input.checked && !archive.input.disabled); }

            function draw() {
                const show = p.programs.filter(x => finds(x.name, q.value));
                count.textContent = `${chosen.size} von ${some.length} ausgewählt`;
                body.replaceChildren(...show.slice(0, 300).map(x => {
                    const c = check('', chosen.has(x.id), v => { if (v) chosen.add(x.id); else chosen.delete(x.id); count.textContent = `${chosen.size} von ${some.length} ausgewählt`; });
                    c.input.disabled = !!x.problem; c.append(raw('span', null, x.name), ' ', raw('small', 'muted', x.version));
                    return el('li', x.problem ? 'off' : null, c, el('small', 'muted', x.problem ?? x.source));
                }), ...(show.length > 300 ? [el('li', 'muted', 'Es gibt mehr Treffer. Bitte genauer suchen.')] : []));
            }
        }
    }

    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-replace-device]');
        if (!b) return;
        b.closest('details')?.removeAttribute('open');
        start(b.dataset.replaceDevice, document.querySelector('[data-recent-device]').dataset.name);
    });
})();
