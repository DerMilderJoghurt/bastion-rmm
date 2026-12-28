// Bastion sichern, einspielen und neu starten (ab 0.75.0), gemeinsam für den Reiter „Wartung“ und die Ersteinrichtung.
//   const up = bastionUpkeep(base, headers)      base: /api/maintenance oder /api/setup, headers(): zusätzliche Kopfzeilen
//   up.post(path, body) → { ok, message, … }     wirft nie
//   up.job(show) → fertiger Auftrag              show(text, percent) läuft mit
//   up.leave(kind, id)                           wartet unter einem Fenster, bis Bastion wieder da ist, und geht dann zur Anmeldung
//   up.restore(root) → { start(file), use(name, text), fetch(speicherort, name, text), reset(), busy() }   braucht store-form.js
(() => {
    'use strict';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const wait = ms => new Promise(r => setTimeout(r, ms));
    const Gone = 'Bastion ist nicht erreichbar.';
    /** Ohne Anmeldung kommt 401 oder die Anmeldeseite. */
    const signedOut = r => r.status === 401 || r.redirected;
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]').value;
    const size = n => { let i = 0; while (n >= 1000 && i < 4) { n /= 1024; i++; } return `${n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: i && n < 100 ? 1 : 0 })} ${['Byte', 'KB', 'MB', 'GB', 'TB'][i]}`; };
    const date = t => new Date(t).toLocaleString(bastionLang.dates, { dateStyle: 'medium', timeStyle: 'short' });
    const bar = (root, percent) => { root.classList.toggle('open-end', percent == null); root.firstElementChild.style.width = percent == null ? '' : `${percent}%`; };

    window.bastionUpkeep = (base, headers = () => ({})) => {
        const sent = extra => ({ RequestVerificationToken: token(), ...headers(), ...extra });
        async function answer(r) {
            if (r.status === 429) return { ok: false, message: 'Zu viele Versuche. Warte eine Minute.' };
            if (signedOut(r)) return { ok: false, message: 'Du bist nicht mehr angemeldet. Lade die Seite neu.' };
            return r.ok ? r.json() : { ok: false, message: `Fehler ${r.status}` };
        }
        async function post(path, body) {
            try { return await answer(await fetch(base + path, { method: 'POST', headers: sent({ 'Content-Type': 'application/json' }), body: JSON.stringify(body ?? {}) })); }
            catch { return { ok: false, message: Gone }; }
        }
        const read = () => fetch(`${base}/`, { headers: headers(), cache: 'no-store' });

        async function job(show) {
            for (let lost = 0; ;) {
                let j = null;
                try { const r = await read(); if (signedOut(r)) return { done: true, error: 'Du bist nicht mehr angemeldet. Lade die Seite neu.' }; if (r.ok) j = (await r.json()).job; lost = 0; }
                catch { if (++lost > 10) return { done: true, error: Gone }; }
                if (j) show(j.text, j.percent);
                if (j?.done) return j;
                await wait(700);
            }
        }

        /** Der alte Server kennt die Anmeldung noch, der neue nicht mehr: Verlangt er sie, ist er wieder da. */
        async function leave(kind, id) {
            window.bastionLeaving = true;
            const Titles = { restore: 'Die Sicherung wird eingespielt', update: 'Bastion wird aktualisiert', restart: 'Bastion startet neu' };
            const d = el('dialog', 'modal up-wait'), body = el('div', 'modal-body'), title = el('h2', '', bastionSay(Titles[kind])), text = el('p', '', kind === 'restart' ? 'Das dauert meist unter einer Minute.' : 'Lass diese Seite offen, es geht von selbst weiter.'), line = el('div', 'upd-bar up-bar');
            const head = el('div', 'modal-head');
            line.append(el('span')); head.append(title); body.append(head, text, line); d.append(body);
            d.dataset.noDirty = '';
            d.addEventListener('cancel', e => e.preventDefault());
            document.querySelectorAll('dialog[open]').forEach(o => o.close());
            document.body.append(d); d.showModal(); bar(line, null);
            const stop = (heading, message, label, go) => {
                title.textContent = heading; text.textContent = message; line.remove();
                const actions = el('div', 'modal-actions'), b = el('button', 'button', label);
                b.type = 'button'; b.addEventListener('click', go); actions.append(b); body.append(actions); b.focus();
            };
            for (const start = Date.now(); ;) {
                await wait(1000);
                let r = null;
                try { r = await read(); } catch { }
                if (r && signedOut(r)) break;
                const a = r && /json/.test(r.headers.get('content-type') || '') ? await r.json().catch(() => null) : null;
                if (r?.ok && a?.job?.done && a.job.error) { window.bastionLeaving = false; stop('Das hat nicht geklappt', a.job.error, 'Seite neu laden', () => location.reload()); return; }
                // Während des Einspielens antwortet nur eine kleine Seite.
                if (a?.restoring) { text.textContent = 'Daten werden zurückgeschrieben. Lass diese Seite offen, es geht von selbst weiter.'; bar(line, a.percent); }
                else if (r?.ok && a?.job && !a.job.done) { text.textContent = bastionSay(a.job.text); bar(line, a.job.percent); }
                else if (!r?.ok) { text.textContent = Date.now() - start > 300000 ? 'Das dauert länger als sonst. Schau auf dem Server ins Log: docker compose logs server' : 'Bastion startet neu …'; bar(line, null); }
            }
            if (id) {
                let end = null;
                try { const r = await fetch(`/api/restore/${id}`, { cache: 'no-store' }); if (r.ok) end = await r.json(); } catch { }
                if (end && !end.ok) { stop('Die Sicherung wurde nicht eingespielt', `${bastionSay(end.message)}\n${bastionSay('Es gilt der Stand von vorher.')}`, 'Weiter', () => { location.href = '/login'; }); return; }
            }
            const back = location.pathname.startsWith('/settings') ? `&returnUrl=${encodeURIComponent('/settings/maintenance')}` : '';
            location.href = `/login?why=${{ restore: 'restored', update: 'updated', restart: 'restarted' }[kind]}${back}`;
        }

        function send(file, show) {
            return new Promise(resolve => {
                const x = new XMLHttpRequest();
                x.open('POST', `${base}/upload`);
                for (const [k, v] of Object.entries(sent({ 'Content-Type': 'application/octet-stream' }))) x.setRequestHeader(k, v);
                x.upload.addEventListener('progress', e => { if (e.lengthComputable) show(Math.floor(e.loaded / e.total * 100)); });
                x.addEventListener('load', () => { try { resolve(x.status === 200 ? JSON.parse(x.responseText) : { ok: false, message: x.status === 413 ? 'Die Datei ist zu groß für den Reverse Proxy vor Bastion.' : x.status === 429 ? 'Zu viele Versuche. Warte eine Minute.' : `Fehler ${x.status}` }); } catch { resolve({ ok: false, message: Gone }); } });
                x.addEventListener('error', () => resolve({ ok: false, message: 'Die Übertragung ist abgebrochen.' }));
                x.send(file);
            });
        }

        function restore(root) {
            const $ = n => root.querySelector(`[data-rs-${n}]`), panes = [...root.querySelectorAll('[data-rs]')], error = $('error'), password = $('password'), line = root.querySelector('.up-bar'), picker = el('input');
            const lock = $('password2'), kinds = JSON.parse(root.dataset.kinds), saved = JSON.parse(root.dataset.stores), ways = [...root.querySelectorAll('[data-rs-way]')], tabs = [...root.querySelectorAll('[data-rs-from]')];
            // Vom Speicherort: place = Angaben dorthin, wanted = gewählte Sicherung, loaded = liegt nach dem ersten Laden schon auf dem Server.
            let source = null, check = null, busy = false, stored = false, place = null, wanted = null, loaded = null, form = null;
            picker.type = 'file'; picker.hidden = true; picker.accept = '.bastion-backup'; root.append(picker);
            const show = name => { for (const p of panes) p.hidden = p.dataset.rs !== name; if (name === 'password') password.focus(); if (name === 'list') lock.focus(); };
            const fail = text => { error.textContent = bastionSay(text || ''); error.hidden = !text; };
            const working = (text, percent) => { show('busy'); $('text').textContent = bastionSay(text); bar(line, percent); };
            const ask = text => { $('which').textContent = text; password.value = ''; show('password'); };
            function reset() { source = check = place = wanted = loaded = null; stored = false; fail(); password.value = lock.value = ''; from('file'); show('file'); }

            // ---- Vom Speicherort ----
            function from(way) {
                for (const w of ways) w.hidden = w.dataset.rsWay !== way;
                for (const t of tabs) t.setAttribute('aria-pressed', String(t.dataset.rsFrom === way));
                if (way === 'store') { if (!form) fields(); } else if (form) { form = null; root.querySelector('[data-rs-way="store"]').replaceChildren(); }
            }
            function fields() {
                const D = window.bastionDom, box = root.querySelector('[data-rs-way="store"]'), kind = D.select(kinds, 'smb'), which = saved.length ? D.select([...saved.map(s => [s.id, s.name]), ['', bastionSay('Anderer Speicherort')]], saved[0].id) : null, own = el('div', 'pm-stack');
                if (which) which.translate = false;
                form = window.bastionStoreForm(null, { what: 'backups' });
                own.append(D.field('Art', kind), form.box, el('p', 'muted fine', 'Die Zugangsdaten nimmt Bastion nur für dieses Einspielen. Danach gelten wieder die aus der Sicherung.'));
                const actions = el('div', 'modal-actions'), leave = D.button('Zurück', 'secondary', () => root.dispatchEvent(new Event('restore:back'))), go = D.button('Verbinden', '', connect);
                const turn = () => { own.hidden = !!which?.value; form.result.hidden = true; };
                async function connect() {
                    if (busy) return;
                    fail(); go.disabled = true; busy = true;
                    form.notice('info-box', 'Verbindung wird aufgebaut …');
                    const values = which?.value ? { id: which.value } : form.values();
                    if ('port' in values) values.port = Number(values.port) || null;
                    const a = await post('/store/list', values);
                    go.disabled = busy = false; form.result.hidden = true;
                    if (!a.ok) { form.show(a, connect); return; }
                    form.remember(a.fingerprint);
                    if (!a.count) { form.notice('warn-box', 'Dort liegt keine Sicherung von Bastion. Prüfe den Ordner.'); return; }
                    place = { ...values, fingerprint: a.fingerprint }; listed(a);
                }
                kind.addEventListener('change', () => form.draw(kind.value)); which?.addEventListener('change', turn);
                // Eingabetaste verbindet, statt das Formular dahinter abzuschicken.
                box.addEventListener('keydown', e => { if (e.key === 'Enter' && e.target.matches('input')) { e.preventDefault(); connect(); } });
                actions.append(leave, go);
                box.replaceChildren(...which ? [D.field('Speicherort', which)] : [], own, form.result, actions);
                form.draw(kind.value); turn();
            }
            function listed(a) {
                $('count').textContent = `${bastionSay('Auf dem Speicherort gefunden')}: ${a.count.toLocaleString(bastionLang.numbers)}`;
                wanted = a.backups[0]; loaded = null; lock.value = '';
                $('found').replaceChildren(...a.backups.map((b, i) => {
                    const card = el('label', 'rs-pick'), radio = el('input'), words = el('span');
                    Object.assign(radio, { type: 'radio', name: 'rs-found', checked: i === 0 });
                    radio.addEventListener('change', () => { wanted = b; loaded = null; });
                    // Die Zeit im Namen ist die Ortszeit des alten Servers, deshalb nicht umrechnen.
                    words.append(el('strong', '', new Date(b.at).toLocaleString(bastionLang.dates, { dateStyle: 'medium', timeStyle: 'short' })), el('small', 'muted', `${bastionSay(b.reason)} · Bastion ${b.version} · ${size(b.size)}`));
                    card.append(radio, words); return card;
                }));
                show('list');
            }
            /** Lädt die gewählte Sicherung auf den Server und prüft sie dort. Beim zweiten Versuch mit anderem Kennwort liegt sie schon da. */
            async function load(field, pane) {
                if (busy) return;
                busy = true; fail(); working('Die Sicherung wird geladen', null);
                let a = await post('/store/fetch', { ...place, name: wanted.name, backupPassword: field.value, upload: loaded });
                if (a.ok) { loaded = a.upload; a = await finished(); }
                busy = false;
                if (!a.ok) { show(pane); field.select(); fail(a.message); return; }
                field.value = ''; ready(a.summary);
            }

            async function start(file) {
                if (busy || !file) return;
                busy = true; fail(); working('Die Datei wird hochgeladen', 0);
                const a = await send(file, p => working('Die Datei wird hochgeladen', p));
                busy = false;
                if (!a.ok) { show('file'); fail(a.message); return; }
                source = { upload: a.upload };
                ask(`Sicherung vom ${date(a.createdUtc)}, Bastion ${a.version}, ${size(file.size)}`);
            }
            async function finished() { const j = await job(working); return j.error ? { ok: false, message: j.error } : { ok: true, summary: j.summary }; }
            async function verify() {
                if (busy) return;
                if (place) return load(password, 'password');
                busy = true; fail(); working('Sicherung wird geprüft', null);
                let a = await post('/check', { ...source, password: password.value });
                if (a.ok) a = await finished();
                busy = false;
                if (!a.ok) { show('password'); password.select(); fail(a.message); return; }
                password.value = ''; ready(a.summary);
            }
            function ready(s) {
                const facts = [['Erstellt', date(s.createdUtc)], ['Version', `Bastion ${s.version}`], ['Größe', size(s.size)], ['Geräte', s.devices], ['Kunden', s.customers], ['Benutzerkonten', s.users], ['Dateien', s.files]];
                check = s.check;
                $('facts').replaceChildren(...facts.flatMap(([k, v]) => [el('dt', '', bastionSay(k)), el('dd', '', typeof v === 'number' ? v.toLocaleString(bastionLang.numbers) : v)]));
                const missing = $('missing');
                missing.hidden = !s.missingCount;
                if (s.missingCount) {
                    const names = s.missing.join(', ') + (s.missingCount > s.missing.length ? ` … (${s.missingCount})` : '');
                    missing.replaceChildren(el('strong', '', s.missingCount === 1 ? 'Dieses Gerät kam erst nach der Sicherung dazu:' : 'Diese Geräte kamen erst nach der Sicherung dazu:'), ` ${names}. `, el('span', '', 'Bastion kennt sie danach nicht mehr. Installiere dort den Agent neu.'));
                }
                show('ready'); $('go').focus();
            }
            async function go() {
                if (busy) return;
                busy = true; fail(); working('Bastion startet neu …', null);
                let a = await post('/restore', { check, safety: !!$('safety')?.checked });
                if (a.ok) { const j = await job(working); if (!j.error) { leave('restore', j.file); return; } a = { message: j.error }; }
                busy = false; show('ready'); fail(a.message);
            }

            $('pick').addEventListener('click', () => picker.click());
            picker.addEventListener('change', () => { start(picker.files[0]); picker.value = ''; });
            tabs.forEach(t => t.addEventListener('click', () => { if (!busy) { fail(); from(t.dataset.rsFrom); } }));
            $('again').addEventListener('click', () => { fail(); show('file'); });
            $('load').addEventListener('click', () => load(lock, 'list'));
            lock.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); load(lock, 'list'); } });
            $('check').addEventListener('click', verify);
            password.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); verify(); } });
            $('go').addEventListener('click', go);
            root.querySelectorAll('[data-rs-back]').forEach(b => b.addEventListener('click', () => { if (stored) root.dispatchEvent(new Event('restore:back')); else if (place) { fail(); show('list'); } else reset(); }));
            const files = e => e.dataTransfer?.types.includes('Files'), over = on => $('pick').classList.toggle('over', on);
            root.addEventListener('dragover', e => { if (files(e)) { e.preventDefault(); over(true); } });
            root.addEventListener('dragleave', () => over(false));
            root.addEventListener('drop', e => { if (!files(e)) return; e.preventDefault(); over(false); start(e.dataTransfer.files[0]); });
            return { start, reset, busy: () => busy, use(name, text) { reset(); source = { name }; stored = true; ask(text); },
                fetch(store, name, text) { reset(); place = { id: store }; wanted = { name }; stored = true; ask(text); } };
        }
        return { post, job, leave, restore, bar, size };
    };
})();
