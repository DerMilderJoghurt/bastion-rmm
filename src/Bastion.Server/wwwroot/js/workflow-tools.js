// Workflows: Testlauf, Rückschau, Fassungen und Webadresse. Den Editor dazu zeichnet workflow-edit.js.
//   bastionWorkflowTools({ page, payload, name, saved, reload, load })
(() => {
    'use strict';
    const { el, icon, button, copy, field, input, select, check } = window.bastionDom, K = window.bastionScripts, { raw, badge, when, withIcon, code } = K, W = window.bastionWorkflows, { Icons } = W;
    window.bastionWorkflowTools = ({ page, payload, data, isDirty, load }) => {
        const post = (handler, values, o) => W.post(handler, values, { page, json: true, ...o });
        const device = r => el('td', null, raw('strong', null, r.name), raw('small', 'muted block', r.place));

        function test() {
            const f = K.dialog('Testlauf', 'wf-wide'), tabs = el('div', 'tabs'), out = el('div', 'wf-test'); f.content.classList.add('wf'); f.cancel.textContent = 'Schließen'; f.ok.hidden = true;
            const chosen = new Map(); let only = false;
            const T = [['now', 'Geräte von jetzt', now], ['past', 'Letzte 30 Tage', past]].map(([key, text, run]) => { const b = button(text, '', () => { for (const x of T) x.classList.toggle('active', x === b); run(); }); b.className = 'tab'; tabs.append(b); return b; });
            f.content.append(el('p', 'notice info-box', el('strong', null, 'Es passiert nichts.'), ' ', el('span', null, 'Bastion zeigt nur, was der Workflow machen würde, auch mit Änderungen, die du noch nicht gespeichert hast.')), tabs, out);
            const wait = () => out.replaceChildren(el('p', 'muted', 'Wird berechnet …'));
            async function now() {
                f.ok.hidden = true; wait();
                const r = await post('Test', { name: payload().name, definition: payload().definition, devices: only && chosen.size ? [...chosen.keys()] : null });
                if (!r.ok) { out.replaceChildren(el('p', 'av-error', r.message)); return; }
                const which = select([['', 'Alle passenden Geräte'], ['pick', 'Nur bestimmte Geräte …']], only ? 'pick' : ''); which.addEventListener('change', () => { only = !!which.value; if (only) choose(); else now(); });
                const lines = s => el('div', 'wf-would' + (s.bad ? ' bad' : ''), el('span', null, `${s.number}. `, el('b', null, s.title)), s.text && el('span', null, ' ', s.text), s.note && el('small', s.bad ? 'r' : 'muted', s.note));
                out.replaceChildren(el('div', 'wf-row', which, el('span', 'muted', r.total === 0 ? 'Keine Geräte' : `${r.then} von ${r.total} Geräten im Zweig „Dann“, ${data.block || !payload().definition.else.length ? 'bei den anderen passiert nichts' : `${r.else} im Zweig „Sonst“`}`)),
                    r.rows.length ? el('div', 'table-scroll', (() => { const t = el('table', 'devices'), h = el('tr', null, el('th', null, 'Gerät'), el('th', null, 'Zweig'), el('th', null, 'Was passieren würde')); t.append(el('thead', null, h), el('tbody', null, ...r.rows.map(x => el('tr', null, (() => { const d = device(x); if (!x.online) d.firstChild.after(' ', badge('warn', 'Offline')); return d; })(), el('td', null, x.branch ? badge(x.branch === 'then' ? 'ok' : 'warn', x.branch === 'then' ? 'Dann' : 'Sonst') : badge('outline', 'Nichts'), x.why && el('small', 'muted block', x.why)), el('td', null, ...(x.steps.length ? x.steps.map(lines) : [el('span', 'muted', 'Nichts zu tun')])))))); t.dataset.noFit = ''; return t; })()) : el('p', 'muted', 'Auf kein Gerät trifft der Workflow gerade zu.'),
                    r.rows.length >= 200 && el('p', 'muted', 'Mehr als 200 Geräte zeigt der Testlauf nicht.'));
                const hits = r.rows.filter(x => x.branch);
                f.ok.hidden = !data.id || !data.may.run || !hits.length || data.state.unchecked; f.ok.textContent = 'Jetzt wirklich ausführen …';
                f.ok.onclick = () => { if (isDirty()) { f.say('Speichere zuerst, ausgeführt wird immer die gespeicherte Fassung.'); return; } f.d.close(); W.start({ id: data.id, devices: hits.map(x => ({ id: x.id, name: x.name })) }); };
            }
            function choose() {
                const go = button('Diese Geräte prüfen', 'small', now); out.replaceChildren(W.devicePick(chosen, () => { go.disabled = !chosen.size; }), go); go.disabled = !chosen.size;
            }
            async function past() {
                f.ok.hidden = true; wait(); const r = await post('Past', { name: payload().name, definition: payload().definition, days: 30 });
                if (!r.ok) { out.replaceChildren(el('p', 'av-error', r.message)); return; }
                out.replaceChildren(...[
                    el('p', null, el('strong', null, r.runs === 0 ? 'Er wäre kein einziges Mal gelaufen.' : r.runs === 1 ? 'Er wäre einmal gelaufen.' : `Er wäre ${r.runs}-mal gelaufen, auf ${r.devices === 1 ? 'einem Gerät' : `${r.devices} Geräten`}.`), ' ', el('span', 'muted', 'Die Bedingungen prüft Bastion mit den Daten von heute.')),
                    r.unknown.length > 0 && el('p', 'notice', `Nicht nachsehen lässt sich: ${r.unknown.map(t => bastionSay(t)).join(', ')}`),
                    r.rows.length > 0 && el('div', 'table-scroll', (() => { const t = el('table', 'devices'); t.append(el('thead', null, el('tr', null, el('th', null, 'Wann'), el('th', null, 'Gerät'), el('th', null, 'Auslöser'), el('th', null, 'Zweig'))), el('tbody', null, ...r.rows.map(x => el('tr', null, el('td', null, when(x.at)), device(x), el('td', null, x.reason), el('td', null, badge(x.hit ? 'ok' : 'warn', x.hit ? 'Dann' : 'Sonst')))))); t.dataset.noFit = ''; return t; })()),
                    r.runs > r.rows.length && el('p', 'muted', `Gezeigt sind die letzten ${r.rows.length}.`),
                ].filter(Boolean));
            }
            T[0].click();
        }

        async function versions() {
            const f = K.dialog('Fassungen', 'lb-m'), list = el('div', 'wf-kids'); f.content.classList.add('wf'); f.content.append(list); f.ok.hidden = true; f.cancel.textContent = 'Schließen';
            let r; try { r = await window.bastionDom.call(W.url('Versions', {}, page)); } catch (e) { f.say(e.message); return; }
            list.replaceChildren(...r.versions.map(v => {
                const back = !v.current && data.canEdit && button('Zurückholen', 'secondary small', async () => {
                    if (!await bastionConfirm(`Der jetzige Stand bleibt als Fassung erhalten.${isDirty() ? ` ${bastionSay('Was du noch nicht gespeichert hast, geht verloren.')}` : ''}`, { title: `Fassung ${v.number} zurückholen?`, ok: 'Zurückholen' })) return;
                    const a = await W.act('Restore', { version: v.id }, { page }); if (a.ok) load();
                });
                return el('div', 'wf-line', el('div', null, el('strong', null, `Fassung ${v.number}`), ' ', v.current && badge('ok', 'Aktuell'), el('small', 'muted block', `${when(v.saved)}, ${v.by}`), v.note && el('small', 'block', v.note), el('small', 'muted block', v.words)), back || '');
            }));
        }

        async function hook() {
            const old = data.state.hook, warn = old ? 'Die bisherige Adresse gilt danach sofort nicht mehr.' : 'Wer die Adresse kennt, kann den Workflow starten. Behandle sie wie ein Kennwort.';
            if (!await bastionConfirm(warn, { title: old ? 'Neue Webadresse erstellen?' : 'Webadresse erstellen?', ok: 'Erstellen' })) return;
            const r = await W.post('Hook', {}, { page }); if (!r.ok) { bastionToast(r.message, 'error', 9000); return; }
            data.state.hook = Date.now();
            const f = K.dialog('Webadresse', 'lb-m'), address = location.origin + r.extra.path, a = input(address, { mono: true }); a.readOnly = true; f.d.dataset.noDraft = ''; f.content.classList.add('wf'); f.ok.hidden = true; f.cancel.textContent = 'Schließen';
            const named = payload().definition.triggers.find(t => t.kind === 'hook')?.with?.device !== 'false', body = JSON.stringify({ ...(named ? { device: 'PC-01' } : {}), ...Object.fromEntries(payload().definition.questions.map(q => [q.key, '…'])) });
            f.content.append(el('p', 'notice warn-box', el('strong', null, 'Bastion zeigt die Adresse nur dieses eine Mal.'), ' ', el('span', null, 'Kopiere sie jetzt. Verlierst du sie, erstelle eine neue.')), field('Adresse, mit POST aufrufen', a), withIcon(Icons.copy, 'Adresse kopieren', 'secondary', () => copy(address)),
                el('h4', null, 'Beispiel'), raw('pre', 'wf-code', `curl -X POST '${address}' \\\n  -H 'Content-Type: application/json' \\\n  -d '${body}'`), el('p', 'muted', 'Werte aus dem Inhalt stehen in den Schritten als {Eingabe.name} bereit.'));
        }
        return { test, versions, hook };
    };
})();
