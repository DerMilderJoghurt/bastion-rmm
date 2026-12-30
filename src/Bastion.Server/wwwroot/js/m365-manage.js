// Ein Microsoft 365 verwalten (ab 0.116.0): Benutzer, Lizenzen, Gruppen, Postfächer und Geräte. Gehört zu m365.js.
//   const act = bastionM365Manage({ kit, can, head, changed })
//   act.on()                       ist „Verwalten“ hier an und darf man etwas?
//   act.rows(art, einträge)        Einträge fürs Rechtsklickmenü als { groups, run(was) }, null = nichts
//   act.bulk(art)                  Knöpfe für mehrere markierte Zeilen
//   act.create(), act.templates()  Neuer Mitarbeiter und die Vorlagen dafür
//   act.safety                     Sicherheit und Alltag aus m365-safety.js
// Jede Änderung antwortet mit ihren Schritten. Kennwörter stehen nur im Fenster und in der einen Anfrage.
(() => {
    'use strict';
    const { el, icon, button, iconButton, check, input, select, field, copy, finds } = window.bastionDom, K = window.bastionScripts;
    const Signs = { open: 'M12 7v5l3 2', running: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', ok: 'M5 12l5 5 9-10', failed: 'M6 6l12 12M18 6L6 18', skipped: 'M5 12h14' };
    const States = { running: ['Läuft', 'info'], ok: ['Fertig', 'ok'], partly: ['Teilweise', 'warn'], failed: ['Fehlgeschlagen', 'bad'] };
    const Demo = 'In der Demo geht das nicht';

    window.bastionM365Manage = ({ kit, can, head, changed }) => {
        const { raw, badge, swatch, item, I, notice } = kit, on = () => head().manage, demo = () => head().demo;
        const list = rows => rows.map(r => r.id).join(','), who = rows => rows.length === 1 ? `„${rows[0].name}“` : `${rows.length} Benutzer`;
        const dialog = (title, cls = '') => { const f = K.dialog(title, 'cm-connect m3-manage ' + cls); f.d.dataset.noDraft = ''; return f; };

        // ---- Eine Änderung und ihre Schritte ----
        const step = s => el('li', s.state, el('span', 'm3-sign', icon(Signs[s.state])), el('div', null, el('span', null, s.text), s.note && el('small', s.state === 'failed' ? 'm3-bad' : 'muted', s.note), s.detail && el('small', 'muted', el('span', null, 'Microsoft sagt:'), ' ', raw('span', null, s.detail))));
        const steps = run => el('ul', 'm3-steps', ...run.steps.map(step));
        const state = run => badge({ text: States[run.state][0], tone: States[run.state][1] });
        /** Zeigt den Ablauf. Was in ein, zwei Schritten geklappt hat, braucht kein Fenster. */
        async function follow(r, extra) {
            let run = r.run;
            if (run.state === 'ok' && !extra && run.steps.length < 3 && !run.steps.some(s => s.note)) { window.bastionToast(run.title, 'ok'); changed(); return; }
            const f = dialog(run.title), top = el('p', null), box = el('div'); f.d.dataset.noDirty = '';
            const draw = () => { top.replaceChildren(raw('strong', null, run.subject), ' ', state(run)); box.replaceChildren(steps(run)); f.ok.textContent = run.state === 'running' ? 'Im Hintergrund weiter' : 'Fertig'; };
            f.content.append(top, box); if (extra) f.content.append(extra); f.cancel.remove(); f.ok.onclick = () => f.d.close(); draw(); changed();
            while (run.state === 'running' && f.d.isConnected) {
                await new Promise(go => setTimeout(go, 2000)); if (!f.d.isConnected) break;
                const a = await kit.ask('Run', { run: run.id }); if (a.ok) { run = a.run; draw(); }
            }
            changed();
        }
        /** Schickt eine Änderung. Mit f bleibt das Fenster offen, bis der Server sie annimmt. */
        async function send(handler, values, f, extra) {
            const r = await kit.post(handler, values);
            if (!r.ok) { if (f) f.say(r.message); else window.bastionToast(r.message, 'error'); return false; }
            if (f) { f.d.dataset.noDirty = ''; f.d.close(); }
            follow(r, extra); return true;
        }
        const sure = (title, text, ok, rows) => window.bastionConfirm(text, { title, ok, danger: true, items: rows?.length > 1 ? rows.map(r => r.name) : [] });

        // ---- Bausteine ----
        let known = null;
        async function choices(f) {
            const r = known ?? await kit.ask('Choices'); if (r.ok) known = r;
            if (!r.ok) { f.content.replaceChildren(el('p', 'av-error', r.message)); return null; }
            return f.d.isConnected ? r : null;
        }
        /** Liste zum Ankreuzen mit Suche. locked = { kennung: warum sich das hier nicht ändern lässt }. */
        function picks(options, { on: start = [], locked = {}, none = 'Hier gibt es nichts zur Auswahl.', find = 'Suchen …' } = {}) {
            const chosen = new Set(start), rows = options.map(o => {
                const l = check('', chosen.has(o.id) || !!locked[o.id], v => { if (v) chosen.add(o.id); else chosen.delete(o.id); count(); }); l.classList.add('m3-line');
                l.lastElementChild.replaceChildren(raw('span', null, o.name), el('small', 'muted', locked[o.id] ?? o.note ?? '')); if (locked[o.id]) l.input.disabled = true;
                l.option = o; return l;
            });
            const sum = el('small', 'muted'), count = () => { sum.textContent = chosen.size === 1 ? '1 ausgewählt' : `${chosen.size} ausgewählt`; };
            const box = el('div', 'm3-choose', ...rows.length ? rows : [el('p', 'muted', none)]), search = options.length > 8 ? kit.finder(find, q => { for (const l of rows) l.hidden = !finds(l.option.name, q); }) : null;
            count(); return { box: el('div', 'm3-side', search, box, sum), chosen, put(ids) { chosen.clear(); for (const l of rows) if (!l.input.disabled) { l.input.checked = ids.includes(l.option.id); if (l.input.checked) chosen.add(l.option.id); } count(); } };
        }
        const skuNote = s => s.gratis ? 'Kostenlos' : s.free === 0 ? 'keine frei' : s.free === 1 ? '1 frei' : `${s.free} frei`;
        const Kinds = { m365: 'Microsoft 365', security: 'Sicherheit', mail: 'Sicherheit mit E-Mail', list: 'Verteiler' };
        const skusOf = c => c.skus.map(s => ({ id: s.id, name: s.name, note: skuNote(s) })), groupsOf = c => c.groups.map(g => ({ id: g.id, name: g.name, note: g.team ? 'Team' : Kinds[g.type] }));
        const land = value => { const i = input(value ?? '', { max: 2 }); i.className = 'm3-land'; i.addEventListener('input', () => { i.value = i.value.toUpperCase(); }); return i; };
        const block = (title, ...kids) => el('section', 'm3-block', el('h3', null, title), ...kids.filter(Boolean));
        function modes(all, start) {
            const bar = el('div', 'm3-modes'), show = key => { for (const [k, , node] of all) node.hidden = k !== key; for (const b of bar.children) b.setAttribute('aria-pressed', b.dataset.mode === key); bar.value = key; };
            for (const [key, text] of all) { const b = button(text, 'secondary small', () => show(key)); b.dataset.mode = key; bar.append(b); }
            show(start ?? all[0][0]); return bar;
        }
        /** Feld für ein neues Kennwort, mit Vorschlag. */
        function secret() {
            const i = input('', { type: 'text', max: 256 }), eye = iconButton(I.eye, 'Verbergen', () => { i.type = i.type === 'password' ? 'text' : 'password'; eye.dataset.tip = i.type === 'text' ? 'Verbergen' : 'Anzeigen'; eye.setAttribute('aria-label', eye.dataset.tip); }), fresh = () => { i.value = window.bastionInvent(16); };
            i.autocomplete = 'new-password'; i.name = 'new-password'; i.dataset.noDraft = i.dataset.noDirty = i.dataset.secret = ''; i.setAttribute('aria-label', 'Kennwort'); fresh();
            const box = el('div', 'field secret-field', el('span', null, 'Kennwort'), el('span', 'ad-pw', i, eye, iconButton(I.copy, 'Kopieren', () => copy(i.value, 'Kennwort kopiert.')), iconButton(I.again, 'Neu erzeugen', fresh)), el('small', 'muted', 'Bastion speichert es nicht. Gib es dem Benutzer jetzt weiter.'));
            return { box, input: i, get wrong() { return i.value.length < 8 ? 'Das Kennwort braucht mindestens 8 Zeichen.' : ''; } };
        }
        /** Anmeldename und Kennwort zum Weitergeben, solange das Fenster offen ist. */
        const pass = (upn, password) => el('dl', 'ad-kv m3-pass', el('div', null, el('dt', null, 'Anmeldename'), el('dd', null, raw('span', 'mono', upn), iconButton(I.copy, 'Kopieren', () => copy(upn)))), el('div', null, el('dt', null, 'Kennwort'), el('dd', null, raw('span', 'mono', password), iconButton(I.copy, 'Kopieren', () => copy(password, 'Kennwort kopiert.')))));
        const people = (c, without) => c.people.filter(u => u.id !== without).map(u => [u.id, `${u.name} (${u.upn})`]);
        const person = (value, options) => { const s = select([['', 'Niemand'], ...options], value ?? ''); s.translate = false; s.options[0].text = bastionSay('Niemand'); return s; };

        // ---- Benutzer ----
        async function password(u) {
            const f = dialog('Kennwort zurücksetzen'), p = secret(), must = swatch('Bei der nächsten Anmeldung ändern', null, true);
            if (u.synced) {
                f.content.append(el('p', 'muted', 'Lade …')); f.ok.disabled = true; const { ad, why } = await directory(u); if (!f.d.isConnected) return; f.content.replaceChildren();
                if (!ad?.can.password || why) { f.content.append(notice('warn', 'Dieses Konto kommt aus dem Active Directory', why || 'Dafür fehlt dir das Recht, dort Kennwörter zu ändern.')); f.ok.hidden = true; f.cancel.textContent = 'Schließen'; f.d.dataset.noDirty = ''; return; }
                f.ok.disabled = false; f.content.append(notice('info', null, 'Bastion ändert es im Active Directory auf ', raw('strong', null, ad.server.name), '. In Microsoft 365 gilt es wenige Minuten später.'));
            }
            f.content.append(el('p', null, 'Neues Kennwort für ', raw('strong', null, u.name), raw('span', 'muted', ` (${u.upn})`), '.'), p.box, el('div', 'ad-sws', must), notice('info', null, 'Der Benutzer ist danach überall abgemeldet.'));
            f.ok.textContent = 'Zurücksetzen'; f.ok.onclick = () => f.busy(async () => { if (p.wrong) { f.say(p.wrong); return; } const text = p.input.value; await send('UserPassword', { user: u.id, password: text, must: must.input.checked }, f, pass(u.upn, text)); });
        }
        /** Das Konto im Active Directory, wenn Bastion dessen Domänencontroller kennt. why = warum dort gerade nichts geht. */
        async function directory(u) {
            const r = await kit.ask('Links', { user: u.id }), ad = r.ok ? r.ad : null;
            return { ad, why: !r.ok ? r.message : !ad ? 'Bastion findet es dort nicht. Dafür braucht der Domänencontroller einen Agent, und du brauchst das Recht für das Active Directory.' : !ad.server.online ? `Der Domänencontroller ${ad.server.name} ist gerade offline.` : ad.admin ? 'Es ist dort ein Administrator. Solche Konten darfst du nicht ändern.' : '' };
        }
        async function block_(rows, block) {
            if (rows.some(x => x.synced) && can.directory) {
                const f = dialog(block ? `${who(rows)} sperren?` : `${who(rows)} entsperren?`), there = swatch(block ? 'Auch im Active Directory sperren' : 'Auch im Active Directory entsperren', 'Sonst gilt beim nächsten Abgleich wieder, was dort steht.', true); f.d.dataset.noDirty = '';
                f.content.append(el('p', null, block ? 'Mit einem gesperrten Konto kann sich niemand mehr anmelden, und Bastion meldet es überall ab. E-Mails kommen weiter an, und die Lizenz bleibt.' : 'Danach kann sich der Benutzer wieder anmelden.'), ...rows.length > 1 ? [el('ul', 'nt-list', ...rows.map(x => raw('li', null, x.name)))] : [], el('div', 'ad-sws', there));
                f.ok.textContent = block ? 'Sperren' : 'Entsperren'; if (block) f.ok.classList.add('danger'); f.ok.onclick = () => f.busy(() => send('UserBlock', { users: list(rows), block, directory: there.input.checked }, f)); return;
            }
            if (block && !await sure(rows.length === 1 ? `${who(rows)} sperren?` : `${who(rows)} sperren?`, `${bastionSay('Mit einem gesperrten Konto kann sich niemand mehr anmelden, und Bastion meldet es überall ab. E-Mails kommen weiter an, und die Lizenz bleibt.')}${rows.some(x => x.synced) ? ' ' + bastionSay('Konten aus dem Active Directory sperrst du auch dort, sonst gibt der nächste Abgleich sie wieder frei.') : ''}`, 'Sperren', rows)) return;
            send('UserBlock', { users: list(rows), block });
        }
        async function signOut(rows) { if (await sure(`${who(rows)} überall abmelden?`, 'Auf jedem Gerät und in jeder App ist danach eine neue Anmeldung nötig. Bis es überall wirkt, kann es eine Stunde dauern.', 'Abmelden', rows)) send('UserSignOut', { users: list(rows) }); }
        async function mfa(rows) { if (await sure(`Mehrfaktor von ${who(rows)} zurücksetzen?`, 'Bastion entfernt Telefon, Authenticator und Codes aus Apps. Bei der nächsten Anmeldung richtet der Benutzer Mehrfaktor neu ein. Sicherheitsschlüssel und Windows Hello bleiben.', 'Zurücksetzen', rows)) send('UserMfa', { users: list(rows) }); }

        /** Lizenzen oder Gruppen. Bei einem Benutzer zeigt das Fenster, was er hat, bei mehreren kommt etwas dazu oder weg. */
        async function assign(rows, what) {
            const skus = what === 'licenses', f = dialog(skus ? `Lizenzen von ${who(rows)}` : `Gruppen von ${who(rows)}`), one = rows.length === 1; f.content.append(el('p', 'muted', 'Lade …')); f.ok.textContent = 'Speichern'; f.ok.disabled = true;
            const [c, p] = await Promise.all([choices(f), one ? kit.ask('Person', { user: rows[0].id }) : null]); if (!c || !f.d.isConnected) return;
            if (p && !p.ok) { f.content.replaceChildren(el('p', 'av-error', p.message)); return; }
            const options = skus ? skusOf(c) : groupsOf(c), country = land(c.location), handler = skus ? 'UserLicenses' : 'UserGroups';
            if (one) {
                const mine = skus ? p.person.licenses : p.person.groups, direct = mine.filter(m => !skus || m.direct).map(m => m.id), locked = Object.fromEntries((skus ? mine.filter(m => !m.direct) : mine.filter(g => !options.some(o => o.id === g.id))).map(m => [m.id, skus ? 'Kommt über eine Gruppe' : 'Lässt sich hier nicht ändern']));
                for (const m of mine) if (!options.some(o => o.id === m.id)) options.push({ id: m.id, name: m.name ?? m.id });
                options.sort((a, b) => mine.some(m => m.id === b.id) - mine.some(m => m.id === a.id));
                const list_ = picks(options, { on: direct.filter(d => !locked[d]), locked }), need = skus && !p.person.location;
                f.content.replaceChildren(...[list_.box, need && field('Land', country, 'Ohne Land vergibt Microsoft keine Lizenz. Zwei Buchstaben, zum Beispiel DE.')].filter(Boolean)); f.ok.disabled = false;
                f.ok.onclick = () => f.busy(async () => {
                    const add = [...list_.chosen].filter(x => !direct.includes(x)), remove = direct.filter(x => !locked[x] && !list_.chosen.has(x)); if (!add.length && !remove.length) { f.d.close(); return; }
                    if (skus && remove.length && !await sure('Lizenz entziehen?', 'Daten aus Diensten, die danach keine Lizenz mehr haben, löscht Microsoft nach 30 Tagen. Das gilt auch für das Postfach.', 'Entziehen')) return;
                    await send(handler, { users: rows[0].id, add: add.join(','), remove: remove.join(','), location: country.value }, f);
                });
            } else {
                const add = picks(options), remove = picks(options), plus = el('div', null, add.box, skus && field('Land', country, 'Für Konten, bei denen noch keins eingetragen ist.')), minus = el('div', null, remove.box), bar = modes([['add', skus ? 'Zuweisen' : 'Aufnehmen', plus], ['remove', skus ? 'Entziehen' : 'Herausnehmen', minus]]);
                f.content.replaceChildren(bar, plus, minus); f.ok.disabled = false;
                f.ok.onclick = () => f.busy(async () => {
                    const adding = bar.value === 'add', chosen = [...(adding ? add : remove).chosen]; if (!chosen.length) { f.say(skus ? 'Wähle zuerst eine Lizenz.' : 'Wähle zuerst eine Gruppe.'); return; }
                    if (skus && !adding && !await sure('Lizenz entziehen?', 'Daten aus Diensten, die danach keine Lizenz mehr haben, löscht Microsoft nach 30 Tagen. Das gilt auch für das Postfach.', 'Entziehen', rows)) return;
                    await send(handler, { users: list(rows), [adding ? 'add' : 'remove']: chosen.join(','), location: country.value }, f);
                });
            }
        }

        // ---- Neuer Mitarbeiter und Vorlagen ----
        const ascii = text => text.toLowerCase().replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss').normalize('NFD').replace(/[^a-z0-9.-]/g, '');
        async function create() {
            const f = dialog('Neuer Mitarbeiter'); f.content.append(el('p', 'muted', 'Lade …')); f.ok.textContent = 'Anlegen'; f.ok.disabled = true;
            const c = await choices(f); if (!c) return;
            const first = input('', { max: 64 }), last = input('', { max: 64 }), name = input('', { max: 256 }), login = input('', { max: 64 }), domain = select(c.domains.map(d => [d, d])), p = secret(), must = swatch('Bei der nächsten Anmeldung ändern', null, true);
            const department = input('', { max: 64 }), title = input('', { max: 128 }), country = land(c.location), skus = can.licenses && picks(skusOf(c), { none: 'Hier sind keine Lizenzen gebucht.' }), groups = can.licenses && picks(groupsOf(c), { none: 'Es gibt keine Gruppen.', find: 'Gruppe suchen …' });
            domain.translate = false; let own = false, ownName = false;
            const guess = () => { if (!ownName) name.value = [first.value.trim(), last.value.trim()].filter(Boolean).join(' '); if (!own) login.value = [ascii(first.value.trim()), ascii(last.value.trim())].filter(Boolean).join('.'); };
            first.addEventListener('input', guess); last.addEventListener('input', guess); login.addEventListener('input', () => { own = !!login.value; }); name.addEventListener('input', () => { ownName = !!name.value; });
            const template = c.templates.length ? select([['', 'Ohne Vorlage'], ...c.templates.map(t => [t.id, t.name])]) : null;
            template?.addEventListener('change', () => { const t = c.templates.find(x => x.id === template.value)?.data; if (!t) return; department.value = t.department; title.value = t.title; if (t.location) country.value = t.location; if (c.domains.includes(t.domain)) { domain.value = t.domain; domain.dispatchEvent(new Event('change', { bubbles: true })); } skus?.put(t.skus); groups?.put(t.groups); });
            f.content.replaceChildren(...[template && field('Vorlage', template), el('div', 'm3-two', field('Vorname', first), field('Nachname', last)), field('Anzeigename', name), el('div', 'field', el('span', null, 'Anmeldename'), el('span', 'm3-login', login, el('span', 'muted', '@'), domain)), p.box, el('div', 'ad-sws', must), el('div', 'm3-two', field('Abteilung', department), field('Position', title)), field('Land', country, 'Zwei Buchstaben, zum Beispiel DE. Microsoft braucht es für die Lizenzen.'),
                skus ? block('Lizenzen', skus.box) : null, groups ? block('Gruppen', groups.box) : null].filter(Boolean));
            login.setAttribute('aria-label', 'Anmeldename'); domain.setAttribute('aria-label', 'Domain');
            if (can.templates) f.left(button('Als Vorlage speichern', 'secondary', () => { f.d.dataset.noDirty = ''; f.d.close(); template_({ id: null, name: department.value.trim(), data: { skus: [...skus?.chosen ?? []], groups: [...groups?.chosen ?? []], department: department.value, title: title.value, domain: domain.value, location: country.value } }); }));
            f.ok.disabled = false; f.ok.onclick = () => f.busy(async () => {
                if (!name.value.trim() || !login.value.trim()) { f.say('Bitte Name und Anmeldename angeben.'); return; } if (p.wrong) { f.say(p.wrong); return; }
                const upn = `${login.value.trim()}@${domain.value}`, text = p.input.value;
                await send('UserCreate', { name: name.value.trim(), first: first.value.trim(), last: last.value.trim(), upn, password: text, must: must.input.checked, department: department.value.trim(), title: title.value.trim(), location: country.value, skus: [...skus?.chosen ?? []].join(','), groups: [...groups?.chosen ?? []].join(',') }, f, pass(upn, text));
            });
            first.focus();
        }
        async function template_(t) {
            const f = dialog(t.id ? 'Vorlage bearbeiten' : 'Neue Vorlage'); f.content.append(el('p', 'muted', 'Lade …')); f.ok.textContent = 'Speichern'; f.ok.disabled = true;
            const c = await choices(f); if (!c) return;
            const d = t.data, name = input(t.name, { max: 100, placeholder: 'Zum Beispiel „Büro“ oder „Lager“' }), department = input(d.department, { max: 64 }), title = input(d.title, { max: 128 }), country = land(d.location || c.location), domain = select([['', 'Standard'], ...c.domains.map(x => [x, x])], c.domains.includes(d.domain) ? d.domain : ''), skus = picks(skusOf(c), { on: d.skus.filter(s => c.skus.some(x => x.id === s)) }), groups = picks(groupsOf(c), { on: d.groups.filter(g => c.groups.some(x => x.id === g)), find: 'Gruppe suchen …' });
            f.content.replaceChildren(field('Name der Vorlage', name), block('Lizenzen', skus.box), block('Gruppen', groups.box), el('div', 'm3-two', field('Abteilung', department), field('Position', title)), el('div', 'm3-two', field('Domain', domain), field('Land', country)));
            f.ok.disabled = false; f.ok.onclick = () => f.busy(async () => {
                const r = await kit.post('TemplateSave', { template: t.id, name: name.value, department: department.value, title: title.value, domain: domain.value, location: country.value, skus: [...skus.chosen].join(','), groups: [...groups.chosen].join(',') });
                if (!r.ok) { f.say(r.message); return; } known = null; f.d.dataset.noDirty = ''; f.d.close(); window.bastionToast(r.message, 'ok'); templates();
            });
        }
        async function templates() {
            const f = dialog('Vorlagen für neue Mitarbeiter'), Empty = { skus: [], groups: [], department: '', title: '', domain: '', location: '' }; f.d.dataset.noDirty = ''; f.content.append(el('p', 'muted', 'Lade …')); f.ok.textContent = 'Fertig'; f.ok.onclick = () => f.d.close(); f.cancel.remove();
            f.left(button('Neue Vorlage', 'secondary', () => { f.d.close(); template_({ id: null, name: '', data: Empty }); }));
            const c = await choices(f); if (!c) return;
            const names = (all, ids) => ids.map(i => all.find(x => x.id === i)?.name).filter(Boolean).join(', ');
            f.content.replaceChildren(el('p', 'muted', 'Eine Vorlage füllt Lizenzen, Gruppen, Abteilung und Position aus, wenn du einen Mitarbeiter anlegst. Sie gilt nur für dieses Microsoft 365.'), ...c.templates.length ? c.templates.map(t => el('div', 'm3-row', el('div', null, raw('strong', null, t.name), raw('small', 'muted', [names(c.skus, t.data.skus), names(c.groups, t.data.groups)].filter(Boolean).join(' · '))),
                iconButton(I.pen, 'Bearbeiten', () => { f.d.close(); template_(t); }), iconButton(I.bin, 'Löschen', async () => { if (!await sure(`Vorlage „${t.name}“ löschen?`, 'Schon angelegte Benutzer ändern sich nicht.', 'Löschen')) return; if (await kit.run('TemplateDelete', { template: t.id })) { known = null; f.d.close(); templates(); } }))) : [el('p', 'muted', 'Es gibt noch keine Vorlage.')]);
        }

        // ---- Mitarbeiter geht ----
        async function leave(u) {
            const f = dialog(`„${u.name}“ geht`), lic = can.licenses, box = can.mailboxes; f.content.append(el('p', 'muted', 'Lade …')); f.ok.textContent = 'Ausführen …'; f.ok.classList.add('danger'); f.ok.disabled = true;
            const [c, there] = await Promise.all([choices(f), u.synced ? directory(u) : {}]); if (!c || !f.d.isConnected) return; const all = people(c, u.id), inAd = there.ad?.can.leave && !there.why, adOff = swatch('Konto dort deaktivieren', 'Das Kennwort ersetzt Bastion durch ein zufälliges.', true), adQuit = swatch('Dort aus allen Gruppen nehmen', null, true);
            const stop = swatch('Anmeldung sperren', null, true), out = swatch('Überall abmelden', null, true), shared = swatch('Postfach in ein freigegebenes umwandeln', 'Die E-Mails bleiben erhalten, auch ohne Lizenz. Bis 50 GB.', true), to = input('', { type: 'email', max: 254, placeholder: 'kollegin@firma.de' }), keep = check('Eine Kopie bleibt im Postfach', true), heir = person('', all), reply = input('', { lines: 3, max: 8000 });
            const groups = swatch('Aus allen Gruppen nehmen', 'Auch aus Teams und Verteilern.', false), free = swatch('Lizenzen freigeben', 'Erst wenn das Postfach umgewandelt ist, sonst würde Microsoft es löschen.', true);
            f.content.replaceChildren(...[el('p', 'muted', 'Bastion geht das der Reihe nach durch und zeigt, was geklappt hat. Das Konto selbst bleibt bestehen.'), el('div', 'ad-sws', stop, out), u.synced && block('Active Directory', inAd ? el('p', 'muted', 'Das Konto liegt auf ', raw('span', null, there.ad.server.name), ' in ', raw('span', null, there.ad.place ?? ''), '.') : notice('warn', 'Dort geht es gerade nicht.', there.why || 'Dafür fehlt dir das Recht „Mitarbeiter ausscheiden lassen“ im Active Directory.', ' ', 'Deaktiviere das Konto dort von Hand, sonst gibt der nächste Abgleich es wieder frei.'), inAd && el('div', 'ad-sws', adOff, adQuit)), box && block('Postfach', el('div', 'ad-sws', shared), field('Zugriff bekommt', heir, 'Kann das Postfach öffnen und in seinem Namen senden.'), field('Neue E-Mails weiterleiten an', to, 'Leer lassen, wenn nichts weitergeleitet werden soll.'), keep, field('Abwesenheit', reply, 'Diese Antwort bekommt jeder, der schreibt. Leer lassen, wenn keine kommen soll.')), lic && block('Lizenzen und Gruppen', el('div', 'ad-sws', free, groups))].filter(Boolean));
            f.ok.disabled = false; f.ok.onclick = () => f.busy(async () => {
                const v = { user: u.id, block: stop.input.checked, signOut: out.input.checked, shared: box && shared.input.checked, forward: box ? to.value.trim() : '', keep: keep.input.checked, access: box ? heir.value || null : null, reply: box ? reply.value.trim() : '', groups: lic && groups.input.checked, licenses: lic && free.input.checked, directory: !!inAd && adOff.input.checked, directoryGroups: !!inAd && adQuit.input.checked };
                if (!await sure(`„${u.name}“ geht wirklich?`, 'Danach kann sich der Benutzer nicht mehr anmelden. Entsperren und die Lizenz wieder zuweisen geht später einzeln.', 'Ausführen')) return;
                await send('UserLeave', v, f);
            });
        }

        // ---- Postfach ----
        async function mailbox(b, start) {
            const f = dialog(`Postfach „${b.name}“`), key = b.id ?? b.upn; f.content.append(el('p', 'muted', 'Lade …')); f.ok.textContent = 'Speichern'; f.ok.disabled = true;
            const [c, r] = await Promise.all([choices(f), kit.ask('Mailbox', { user: key })]); if (!c || !f.d.isConnected) return; if (!r.ok) { f.content.replaceChildren(el('p', 'av-error', r.message)); return; }
            const m = r.mailbox, a = m.reply ?? { on: false, audience: 'all', inside: '', outside: '' }, local = v => { if (!v) return ''; const d = new Date(v); return new Date(d - d.getTimezoneOffset() * 6e4).toISOString().slice(0, 16); };
            // Abwesenheit
            const same = a.inside === a.outside || !a.outside, on_ = swatch('Abwesenheit ist an', null, a.on), inside = input(a.inside, { lines: 4, max: 8000 }), other = check('Leute außerhalb bekommen einen anderen Text', !same, v => { outBox.hidden = !v; }), outside = input(same ? '' : a.outside, { lines: 4, max: 8000 }), outBox = field('Text für alle außerhalb', outside), audience = select([['all', 'Alle'], ['contactsOnly', 'Nur Kontakte des Benutzers'], ['none', 'Niemand']], a.audience);
            const plan = check('Nur in einem Zeitraum', a.planned, v => { span.hidden = !v; }), from = input(local(a.from), { type: 'datetime-local' }), until = input(local(a.until), { type: 'datetime-local' }), span = el('div', 'm3-two', field('Von', from), field('Bis', until)); outBox.hidden = same; span.hidden = !a.planned;
            const replyBox = el('div', null, m.reply ? null : notice('warn', null, 'Microsoft zeigt die jetzige Abwesenheit nicht. Speichern überschreibt sie.'), el('div', 'ad-sws', on_), field('Text', inside), other, outBox, field('Außerhalb der Firma antworten', audience), plan, span);
            // Weiterleitung
            const to = input(m.forward, { type: 'email', max: 254, placeholder: 'kollegin@firma.de' }), keep = check('Eine Kopie bleibt im Postfach', m.forward ? m.keep : true), forwardBox = el('div', null, field('Neue E-Mails weiterleiten an', to, 'Leer lassen, um die Weiterleitung zu beenden.'), keep, el('p', 'muted fine', 'Nach außen blockiert Microsoft das ab Werk. Dann muss ein Administrator es im Defender-Portal unter „Ausgehender Spam“ erlauben.'));
            // Zugriff
            const heir = person('', people(c, m.id)), full = check('Öffnen und verwalten', true), as = check('Im Namen des Postfachs senden', false), map = check('In Outlook von selbst anzeigen', true), seen = el('div', 'm3-rows');
            const rights = x => [x.full && 'Öffnen und verwalten', x.send && 'Senden als'].filter(Boolean).map(bastionSay).join(', ');
            seen.append(...!m.readable ? [el('p', 'muted', 'Wer Zugriff hat, gibt Exchange gerade nicht heraus.')] : m.access.length ? m.access.map(x => el('div', 'm3-row', el('div', null, raw('strong', null, x.user), raw('small', 'muted', rights(x))), iconButton(I.bin, 'Zugriff entfernen', async () => { if (await sure('Zugriff entfernen?', `„${x.user}“ kommt danach nicht mehr in dieses Postfach.`, 'Entfernen')) await send('MailAccess', { user: key, who: x.user, full: x.full ? false : null, send: x.send ? false : null }, f); }))) : [el('p', 'muted', 'Außer dem Benutzer selbst hat niemand Zugriff.')]);
            const accessBox = el('div', null, seen, block('Zugriff geben', field('Wer', heir), full, as, map));
            const bar = modes([['reply', 'Abwesenheit', replyBox], ['forward', 'Weiterleitung', forwardBox], ['access', 'Zugriff', accessBox]], start);
            f.content.replaceChildren(bar, replyBox, forwardBox, accessBox); f.ok.disabled = false;
            f.ok.onclick = () => f.busy(async () => {
                const iso = i => i.value ? new Date(i.value).toISOString() : null;
                if (bar.value === 'reply') {
                    if (on_.input.checked && !inside.value.trim()) { f.say('Schreib einen Text für die Abwesenheit.'); return; }
                    await send('MailReply', { user: key, on: on_.input.checked, inside: inside.value, outside: other.input.checked ? outside.value : inside.value, audience: audience.value, from: plan.input.checked ? iso(from) : null, until: plan.input.checked ? iso(until) : null }, f);
                } else if (bar.value === 'forward') await send('MailForward', { user: key, to: to.value.trim(), keep: keep.input.checked }, f);
                else if (!heir.value) f.say('Wähle, wer Zugriff bekommt.');
                else if (!full.input.checked && !as.input.checked) f.say('Wähle, was passieren soll.');
                else await send('MailAccess', { user: key, who: c.people.find(u => u.id === heir.value)?.upn ?? heir.value, full: full.input.checked ? true : null, send: as.input.checked ? true : null, map: map.input.checked }, f);
            });
        }
        async function convert(b, shared) {
            if (await sure(shared ? `„${b.name}“ in ein freigegebenes Postfach umwandeln?` : `„${b.name}“ in ein eigenes Postfach umwandeln?`, shared ? 'Der Inhalt bleibt. Anmelden kann sich daran niemand mehr direkt, Zugriff bekommen andere Benutzer. Bis 50 GB braucht es keine Lizenz.' : 'Ein eigenes Postfach braucht eine Lizenz. Ohne sie löscht Microsoft es nach 30 Tagen.', 'Umwandeln')) send('MailType', { user: b.id ?? b.upn, shared });
        }

        // ---- Geräte ----
        async function device(rows, action) {
            const r = rows[0], many = rows.length > 1, name = many ? `${rows.length} Geräte` : `„${r.name}“`;
            if (action === 'lock' && !await sure(`${name} sperren?`, 'Der Bildschirm geht sofort zu. Zum Entsperren reicht der Code des Geräts. An Windows gibt es das nicht, dort lehnt Intune es ab.', 'Sperren', rows)) return;
            if (action === 'retire' && !await sure(`Firmendaten von ${name} entfernen?`, 'Intune entfernt Konten, Apps und Einstellungen der Firma und gibt das Gerät frei. Private Daten bleiben. Danach verwaltet Intune es nicht mehr.', 'Entfernen')) return;
            if (action === 'wipe') {
                const typed = await window.bastionPrompt('Intune löscht alles auf dem Gerät und setzt es auf Werkseinstellungen zurück, auch private Daten. Das lässt sich nicht rückgängig machen. Gib zur Sicherheit den Namen des Geräts ein.', '', { title: `${name} zurücksetzen?`, ok: 'Zurücksetzen', danger: true });
                if (typed === null || typed === undefined) return; if (typed.trim().toLowerCase() !== r.name.toLowerCase()) { window.bastionToast('Der Name stimmt nicht. Es ist nichts passiert.', 'error'); return; }
            }
            send('Device', { devices: rows.map(x => x.intune).join(','), action });
        }

        // ---- Für die Tabellen ----
        const off = why => window.bastionMenu.off(why);
        function rowsOf(kind, rows) {
            const one = rows.length === 1, r = rows[0], d = demo() ? Demo : '', go = {}, add = (key, sign, text, run, why, cls) => { go[key] = run; return item(key, sign, text, off(d || why || ''), cls); }, groups = [];
            // Diese Wege ändern bei Microsoft nichts und gehen auch ohne „Verwalten“.
            if (kind === 'admins' && can.protect && one && r.kind === 'user') { groups.push(r.emergency ? add('spare', I.star, 'Kein Notfall-Admin mehr …', () => emergency(r, false)) : add('spare', I.star, 'Als Notfall-Admin markieren …', () => emergency(r, true))); return { groups, run: go }; }
            if (!on()) return null;
            const admin = kind !== 'boxes' && rows.some(x => x.roles?.length || x.admin) ? 'Konten mit Admin-Rolle ändert Bastion nicht' : '';
            if (kind === 'users' || kind === 'mfa' || kind === 'idle') {
                const all = kind === 'users', noId = rows.some(x => !x.id) ? 'Lies zuerst neu' : '';
                groups.push((can.passwords && one && all ? add('password', I.key, 'Kennwort zurücksetzen …', () => password(r), admin) : '') + (can.passwords && kind !== 'idle' ? add('mfa', I.again, 'Mehrfaktor zurücksetzen …', () => mfa(rows), admin) : ''));
                groups.push((can.licenses ? add('licenses', I.doc, 'Lizenzen …', () => assign(rows, 'licenses'), noId) + (all ? add('groups', I.group, 'Gruppen …', () => assign(rows, 'groups')) : '') : '') + (can.mailboxes && one && all && !r.guest ? add('mail', I.mail, 'Postfach …', () => mailbox(r)) : ''));
                if (can.users && kind !== 'idle') groups.push(add('signout', I.exit, 'Überall abmelden …', () => signOut(rows)) + (rows.some(x => x.enabled) ? add('block', I.off, 'Sperren …', () => block_(rows.filter(x => x.enabled), true), admin, 'danger') : '') + (rows.some(x => !x.enabled) ? add('unblock', I.on, 'Entsperren', () => block_(rows.filter(x => !x.enabled), false), admin) : '') + (one && all && !r.guest ? add('leave', I.move, 'Mitarbeiter geht …', () => leave(r), admin, 'danger') : ''));
                if (can.users && one && all && !r.guest) groups.push(add('hacked', I.warn, 'Konto gehackt …', () => safety.hacked(r), admin, 'danger'));
            } else if (kind === 'cleanup') {
                const no = rows.some(x => x.what === 'group') ? 'Nur für Konten' : '', dead = rows.some(x => x.enabled && !x.guest) ? 'Sperre das Konto zuerst' : '';
                groups.push((can.users && rows.some(x => x.enabled || x.what === 'group') ? add('block', I.off, 'Sperren …', () => block_(rows, true), no || admin) : '') + (can.remove ? add('remove', I.bin, 'Löschen …', () => safety.remove(rows), no || admin || dead || (rows.some(x => x.synced) ? 'Dieses Konto löschst du im Active Directory' : ''), 'danger') : ''));
            } else if (kind === 'rules' && can.mailboxes) {
                groups.push((rows.some(x => x.enabled) ? add('ruleoff', I.off, 'Ausschalten …', () => safety.ruleOff(rows.filter(x => x.enabled))) : '') + add('ruledel', I.bin, 'Löschen …', () => safety.ruleDelete(rows), '', 'danger'));
                if (one && can.users) groups.push(add('hacked', I.warn, 'Konto gehackt …', () => safety.hacked({ id: r.user, name: r.name, upn: r.upn, synced: r.synced }), '', 'danger'));
            } else if (kind === 'boxes' && can.mailboxes && one) {
                const hidden = /@/.test(r.upn) ? '' : 'Microsoft nennt hier nur Platzhalter';
                groups.push(add('reply', I.mail, 'Abwesenheit …', () => mailbox(r, 'reply'), hidden) + add('forward', I.go, 'Weiterleitung …', () => mailbox(r, 'forward'), hidden) + add('access', I.group, 'Zugriff …', () => mailbox(r, 'access'), hidden));
                if (r.kind === 'user' || r.kind === 'shared') groups.push(r.kind === 'user' ? add('shared', I.sync, 'In ein freigegebenes umwandeln …', () => convert(r, true), hidden) : add('own', I.sync, 'In ein eigenes umwandeln …', () => convert(r, false), hidden));
            } else if (kind === 'forwards' && can.mailboxes && one && r.from === 'mailbox') groups.push(add('forward', I.go, 'Weiterleitung ändern …', () => mailbox(r, 'forward')) + add('stop', I.bin, 'Weiterleitung beenden …', async () => { if (await sure('Weiterleitung beenden?', `Neue E-Mails an „${r.name}“ gehen dann nicht mehr an ${r.to}.`, 'Beenden')) send('MailForward', { user: r.upn, to: '', keep: false }); }, '', 'danger'));
            else if (kind === 'devices' && can.intune) {
                const none = rows.some(x => !x.intune) ? 'Nur für Geräte in Intune' : '';
                groups.push(add('sync', I.sync, 'Jetzt mit Intune abgleichen', () => device(rows, 'sync'), none) + add('lock', I.lock, 'Bildschirm sperren …', () => device(rows, 'lock'), none));
                if (one) groups.push(add('retire', I.exit, 'Firmendaten entfernen …', () => device(rows, 'retire'), none, 'danger') + add('wipe', I.bin, 'Auf Werkseinstellungen zurücksetzen …', () => device(rows, 'wipe'), none, 'danger'));
            }
            const full = groups.filter(Boolean); return full.length ? { groups: full, run: go } : null;
        }
        function bulk(kind) {
            if (!on() || demo()) return null;
            const all = [], free = rows => !rows.some(x => x.roles?.length || x.admin);
            if (kind === 'users' || kind === 'mfa') {
                if (can.licenses && kind === 'users') all.push({ label: 'Lizenzen …', run: rows => assign(rows, 'licenses') }, { label: 'Gruppen …', run: rows => assign(rows, 'groups') });
                if (can.users) all.push({ label: 'Abmelden …', run: signOut }, { label: 'Sperren …', run: rows => block_(rows, true), when: rows => rows.every(x => x.enabled) && free(rows) }, { label: 'Entsperren', run: rows => block_(rows, false), when: rows => rows.every(x => !x.enabled) && free(rows) });
                if (can.passwords) all.push({ label: 'Mehrfaktor zurücksetzen …', run: mfa, when: rows => !rows.some(x => x.roles?.length || x.admin) });
            } else if (kind === 'cleanup') {
                if (can.users) all.push({ label: 'Sperren …', run: rows => block_(rows, true), when: rows => rows.every(x => x.what !== 'group' && x.enabled) && free(rows) });
                if (can.remove) all.push({ label: 'Löschen …', run: safety.remove, when: rows => rows.every(x => x.what !== 'group' && !x.synced && (x.guest || !x.enabled)) && free(rows) });
            } else if (kind === 'rules' && can.mailboxes) all.push({ label: 'Ausschalten …', run: safety.ruleOff, when: rows => rows.every(x => x.enabled) }, { label: 'Löschen …', run: safety.ruleDelete });
            else if (kind === 'devices' && can.intune) all.push({ label: 'Mit Intune abgleichen', run: rows => device(rows, 'sync'), when: rows => rows.every(x => x.intune) }, { label: 'Bildschirm sperren …', run: rows => device(rows, 'lock'), when: rows => rows.every(x => x.intune) });
            return all.length ? all : null;
        }
        const any = () => on() && ['users', 'passwords', 'licenses', 'mailboxes', 'intune', 'templates', 'remove'].some(k => can[k]);
        const safety = window.bastionM365Safety({ kit, can, demo, dialog, send, sure, secret, block, pass, Demo }), emergency = async (r, on_) => { if (await safety.emergency(r, on_)) changed(); };
        return { on: any, safety, leave, rows: rowsOf, bulk, create, templates, steps, state, forget() { known = null; }, demo };
    };
})();
