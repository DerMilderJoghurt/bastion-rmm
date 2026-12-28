// Automatische Sicherung von Bastion (ab 0.108.0): Zeitplan, Kennwort und Speicherorte auf der Seite „Wartung“.
// Die Schalter und Auswahlfelder speichert die Leiste unten, siehe set-page.js. Braucht dom.js, patch-kit.js und store-form.js.
(() => {
    'use strict';
    const Kinds = JSON.parse(document.currentScript.dataset.kinds), { el, button, iconButton, field, input, select } = window.bastionDom;
    const { get, post, menu, errorLine, say } = window.bastionPatchKit('/settings/maintenance');
    const plan = document.querySelector('[data-up-plan]'), $ = s => document.querySelector(s);
    const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'], EveryDay = 127, Day = 1440, Steps = [60, 120, 180, 240, 360, 480, 720], MaxTimes = 12;
    const Names = { s3: 'Cloud', smb: 'NAS Büro', nfs: 'NFS-Server', sftp: 'Archiv', ftps: 'Webspace', webdav: 'Nextcloud', local: 'Zweite Festplatte' };
    const Icons = { test: 'M5 12l5 5 9-10', edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3' };
    const kindOf = key => Kinds.find(k => k.key === key), clock = m => `${String(Math.floor(m / 60)).padStart(2, '0')}:${String(m % 60).padStart(2, '0')}`;
    const read = async () => { const a = await get('Automatic'); if (a && !a.ok) bastionToast(a.message, 'error'); return a?.ok ? a : null; };

    // ---------- Zeitplan ----------
    const hours = n => n === 60 ? 'Jede Stunde' : `Alle ${n / 60} Stunden`;
    const spaced = n => n % Day === 0 ? n === Day ? 'Jeden Tag' : `Alle ${n / Day} Tage` : n % 60 === 0 ? hours(n) : `Alle ${n} Minuten`;
    const listed = all => all.length < 2 ? all.join('') : `${all.slice(0, -1).join(', ')} ${bastionSay('und')} ${all.at(-1)}`;
    /** Wann die Sicherung läuft, in einem Satz. */
    function sentence(kind, times, every, days) {
        const on = days === EveryDay ? '' : listed(Days.filter((_, i) => days & 1 << i).map(d => bastionSay(d)));
        if (kind === 'timed') { const at = listed([...times].sort()); return on ? `Läuft ${on} um ${at} Uhr.` : `Läuft jeden Tag um ${at} Uhr.`; }
        const runs = every <= Day ? Array.from({ length: Math.ceil(Day / every) }, (_, i) => clock(i * every)) : [];
        const text = runs.length && runs.length <= 8 ? `Läuft um ${listed(runs)} Uhr.` : `${bastionSay(spaced(every))}${bastionSay(', gezählt ab Mitternacht.')}`;
        return on ? `${bastionSay(text)} ${bastionSay(`Nur ${on}.`)}` : text;
    }
    async function schedule() {
        const p = await read();
        if (!p) return;
        const f = bastionDialog('Zeitplan', 'pm-dialog'), error = errorLine(), info = el('div', 'notice info-box'), body = el('div', 'pm-stack');
        let kind = p.schedule === 'timed' ? 'timed' : Steps.includes(p.every) ? 'every' : 'own', times = p.times.map(t => { const [h, m] = t.split(':').map(Number); return h * 60 + m; }), days = p.days;
        f.d.dataset.noDraft = '';
        f.head.parentElement.append(iconButton('M6 6l12 12M18 6L6 18', 'Schließen', () => f.cancel.click()));
        const choices = el('div', 'pm-choices', ...[['timed', 'Feste Uhrzeit', 'Eine oder mehrere Uhrzeiten am Tag'], ['every', 'Alle x Stunden', 'In festem Abstand über den Tag'], ['own', 'Benutzerdefiniert', 'Eigener Abstand in Minuten, Stunden oder Tagen']].map(([key, title, hint]) => {
            const r = el('input'); Object.assign(r, { type: 'radio', name: 'bk-kind', checked: key === kind });
            r.addEventListener('change', () => { kind = key; draw(); });
            return el('label', 'pm-choice', r, el('span', null, el('strong', null, title), el('small', 'muted', hint)));
        }));
        const step = select(Steps.map(n => [n, hours(n)]), Steps.includes(p.every) ? p.every : 360);
        const [unit0, amount0] = p.every % Day === 0 ? [Day, p.every / Day] : p.every % 60 === 0 ? [60, p.every / 60] : [1, p.every];
        const amount = input(amount0, { type: 'number' }), unit = select([[1, 'Minuten'], [60, 'Stunden'], [Day, 'Tage']], unit0);
        Object.assign(amount, { min: 1, max: 9999, step: 1 });
        const every = () => kind === 'every' ? Number(step.value) : Math.round(Number(amount.value) * Number(unit.value));
        const clocks = el('div', 'up-times'), label = el('span');
        function drawTimes() {
            label.textContent = times.length > 1 ? 'Uhrzeiten' : 'Uhrzeit';
            clocks.replaceChildren(...times.map((t, i) => {
                const c = input(clock(t), { type: 'time' });
                c.required = true; c.setAttribute('aria-label', 'Uhrzeit');
                c.addEventListener('input', () => { const [h, m] = c.value.split(':').map(Number); times[i] = c.value ? h * 60 + m : null; tell(); });
                return el('span', 'up-time', c, times.length > 1 && iconButton('M6 6l12 12M18 6L6 18', 'Uhrzeit entfernen', () => { times.splice(i, 1); drawTimes(); tell(); }));
            }), ...times.length < MaxTimes ? [button('Weitere Uhrzeit', 'secondary small', () => { const last = times.at(-1) ?? 0; let next = (last + 720) % Day; while (times.includes(next)) next = (next + 60) % Day; times.push(next); drawTimes(); tell(); clocks.querySelectorAll('input')[times.length - 1].focus(); })] : []);
        }
        const week = el('div', 'field', el('span', null, 'Wochentage'), el('div', 'mt-days', ...Days.map((d, i) => {
            const c = el('input'); c.type = 'checkbox'; c.checked = !!(days & 1 << i);
            c.addEventListener('change', () => { days = c.checked ? days | 1 << i : days & ~(1 << i); tell(); });
            return el('label', 'mt-day', c, el('span', null, d));
        })));
        function tell() {
            say(error, '');
            const n = every(), bad = !days ? 'Wähl mindestens einen Wochentag.' : kind === 'timed' ? times.some(t => t === null) ? 'Gib eine Uhrzeit an.' : new Set(times).size < times.length ? 'Jede Uhrzeit darf nur einmal vorkommen.' : null : !(n >= 15 && n <= 31 * Day) ? 'Der Abstand liegt zwischen 15 Minuten und 31 Tagen.' : null;
            f.ok.disabled = !!bad;
            info.className = `notice ${bad ? 'warn-box' : 'info-box'}`;
            info.textContent = bad ?? sentence(kind, kind === 'timed' ? times.map(clock) : [], n, days);
        }
        function draw() {
            body.replaceChildren(kind === 'timed' ? el('div', 'field', label, clocks) : kind === 'every' ? field('Abstand', step) : el('div', 'field', el('span', null, 'Abstand'), el('div', 'form-row', amount, unit)));
            amount.setAttribute('aria-label', 'Abstand'); unit.setAttribute('aria-label', 'Einheit');
            if (kind === 'timed') drawTimes();
            tell();
        }
        for (const x of [step, amount, unit]) x.addEventListener(x === amount ? 'input' : 'change', tell);
        f.content.append(choices, body, week, info, error);
        f.ok.textContent = 'Übernehmen'; f.ok.type = 'submit';
        f.d.querySelector('form').addEventListener('submit', async () => {
            f.ok.disabled = true;
            const a = await post('Schedule', { schedule: kind === 'timed' ? 'timed' : 'every', times: kind === 'timed' ? times.map(clock).join(',') : '', every: kind === 'timed' ? '' : every(), days });
            f.ok.disabled = false;
            if (!a.ok) return say(error, a.message);
            f.d.close(); bastionToast(a.message, 'ok'); bastionFresh.now();
        });
        draw();
    }

    // ---------- Kennwort ----------
    const lock = $('[data-up-dialog="password"]'), lockForm = lock.querySelector('form'), lockError = lock.querySelector('.error'), enabled = plan.elements.enabled;
    let turning = false;
    function password(forSwitch) { turning = forSwitch; lockForm.reset(); lockError.hidden = true; lock.showModal(); }
    // Ohne Kennwort läuft keine automatische Sicherung. Deshalb fragt der Schalter gleich danach.
    enabled.addEventListener('change', () => { if (enabled.checked && !plan.dataset.password) password(true); });
    lock.addEventListener('close', () => {
        if (!turning) return;
        turning = false; enabled.checked = false;
        for (const t of ['input', 'change']) enabled.dispatchEvent(new Event(t, { bubbles: true }));
    });
    lockForm.addEventListener('submit', async e => {
        e.preventDefault();
        const ok = lockForm.querySelector('[type=submit]'), v = lockForm.elements;
        ok.disabled = true;
        const a = await post('Password', { password: v.password.value, password2: v.password2.value, kept: v.kept.checked });
        ok.disabled = false;
        if (!a.ok) { lockError.textContent = bastionSay(a.message); lockError.hidden = false; return; }
        turning = false; plan.dataset.password = '1'; lockForm.reset(); lock.close();
        bastionToast(a.message, 'ok'); bastionFresh.now();
    });

    // ---------- Speicherorte ----------
    const of = e => e.closest('[data-up-stores] > li');
    const edit = (s, kind) => bastionStoreDialog(s, { what: 'backups', kind, kinds: Kinds.filter(k => !s || k.key === kind).map(k => [k.key, k.label]), names: Names, post, test: 'StoreTry', save: 'StoreSave', done: () => bastionFresh.now() });
    const add = () => bastionStoreKinds(Kinds, key => key === 'local' && !!$('[data-up-stores] > li[data-kind="local"]'), kind => edit(null, kind));
    async function open(li) { const s = (await read())?.stores.find(x => x.id === li.dataset.store); if (s) edit(s, s.kind); }
    async function test(li) {
        const b = li.querySelector('[data-up-store-test]');
        b.disabled = true;
        const t = await post('StoreTest', { id: li.dataset.store });
        b.disabled = false;
        bastionToast(t.help ? `${t.message} ${t.help}` : t.message, t.ok ? 'ok' : 'error'); bastionFresh.now();
    }
    async function remove(li) {
        if (!await bastionConfirm(`Speicherort „${li.dataset.name}“ entfernen? Die Sicherungen dort bleiben liegen, Bastion legt nur keine neuen mehr ab.`, { ok: 'Entfernen', danger: true })) return;
        const a = await post('StoreDelete', { id: li.dataset.store });
        bastionToast(a.message, a.ok ? 'ok' : 'error'); bastionFresh.now();
    }
    const Runs = { upSchedule: schedule, upPassword: () => password(false), upStoreNew: add, upStoreTest: test, upStoreEdit: open, upStoreDelete: remove };
    // An der Karte, damit es auch nach dem Aktualisieren im Hintergrund noch geht.
    plan.addEventListener('click', e => {
        const b = e.target.closest('button'), key = b && Object.keys(Runs).find(k => k in b.dataset);
        if (!key) return;
        b.closest('details')?.removeAttribute('open'); Runs[key](of(b));
    });
    bastionFresh.each('[data-up-stores] > li', li => { if (window.bastionMay('system.maintain.automatic')) menu(li, li.dataset.name, () => [[[Icons.test, 'Verbindung testen', () => test(li)], [Icons.edit, 'Ändern', () => open(li)]], [[Icons.bin, 'Entfernen', () => remove(li), null, true]]]); });
})();
