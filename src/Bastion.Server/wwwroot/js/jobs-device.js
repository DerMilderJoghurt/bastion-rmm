// Der Reiter „Jobs“ am Gerät (ab 0.100.0): Jobs aus Zuweisungen, Jobs nur für dieses Gerät und der Verlauf. Fenster und Aufträge stehen in jobs.js, das Formular in jobs-form.js.
//   /devices/Kennung?tab=jobs&new=1   neuer Job nur für dieses Gerät, zum Beispiel aus dem Menü „…“
(() => {
    'use strict';
    const root = document.querySelector('[data-jd]');
    if (!root) return;
    const { el, icon, button, iconButton } = window.bastionDom, J = window.bastionJobs, { Icons, KindIcons, Dash, raw, link, cell, when, badge, status } = J;
    const me = { id: root.dataset.jd, name: root.dataset.name }, $ = s => root.querySelector(s), Days = 90;
    const off = $('[data-jd-off]'), add = $('[data-jd-new]');
    let rows = null, zone = null, choices = null;
    const by = id => rows?.find(j => j.id === id);
    const named = j => el('span', 'jb-name', el('span', 'jb-i', icon(KindIcons[j.kind] ?? Icons.job)), link(`/jobs?open=${j.job ?? j.id}`, j.jobName ?? j.name, 'host-link'));
    const mark = (td, filter, sort) => { if (filter !== undefined) td.dataset.filter = filter; if (sort !== undefined) td.dataset.sort = sort; return td; };

    /** Eine der drei Tabellen mit Filter, Sortieren und Seiten. */
    function table(key, none, items, row, some = () => items().length) {
        const t = $(`[data-jd-table="${key}"]`), part = $(`[data-jd-part="${key}"]`), foot = bastionPaging.footerAfter(t.closest('.table-scroll'), 'device-jobs-' + key, () => draw());
        const filter = bastionFilter.attach(t, { items, row, change: () => { foot.reset(); draw(); } });
        function draw(fresh) {
            if (fresh) filter.refresh();
            // Wo nichts ist, stört der Bereich nur.
            part.hidden = !some(); $('[data-jd-nothing]').hidden = !!root.querySelector('.jb-card:not([hidden])');
            const all = items(), page = foot.slice(filter.apply(all)), out = page.map(row);
            if (!out.length) { const td = el('td', 'empty-row', all.length ? 'Nichts passt zum Filter.' : typeof none === 'function' ? none() : none); td.colSpan = t.tHead.rows[0].cells.length; out.push(el('tr', null, td)); }
            t.tBodies[0].replaceChildren(...out);
        }
        return draw;
    }

    // ---------- Jobs ----------
    /** Abgebrochene bleiben immer sichtbar, sie sagen, was aus dem Job wurde. */
    const shown = own => () => (rows ?? []).filter(j => j.own === own && (j.enabled || j.cancelled || off.checked));
    const hidden = own => (rows ?? []).some(j => j.own === own && !j.enabled && !j.cancelled) && !off.checked;
    /** Was gerade gilt: abgebrochen oder ausgeschaltet geht vor dem letzten Lauf. */
    const state = j => j.cancelled ? badge('cancelled', 'Abgebrochen') : !j.enabled ? badge('', 'Ausgeschaltet') : status(j.last);
    const stateText = j => bastionSay(j.cancelled ? 'Abgebrochen' : !j.enabled ? 'Ausgeschaltet' : j.last?.stateText ?? 'Noch nicht gelaufen');
    const times = j => {
        const n = j.enabled ? j.next : {}, at = r => r && (r.started ?? r.slot);
        return [mark(cell('nowrap', n.at ? when(n.at, zone) : n.text && el('span', ['missed', 'empty'].includes(n.state) ? 'pm-cause' : 'muted', n.text)), undefined, n.at ?? 0), mark(cell('nowrap', at(j.last) && when(at(j.last), zone)), undefined, at(j.last) ?? 0)];
    };
    const some = own => () => (rows ?? []).some(j => j.own === own);
    /** Kästchen vor den Zeilen, gelöscht wird alles mit einer Rückfrage und einer Anfrage. */
    const Final = 'Das lässt sich nicht rückgängig machen.', picker = (key, one, many, run) => { const t = $(`[data-jd-table="${key}"]`); return t && window.bastionBulk(t, { one, many, actions: [{ label: 'Löschen …', run }] }); };
    async function forget(what, n, all) {
        const text = `${all ? 'Ergebnisse und Ausgaben aller Läufe auf diesem Gerät verschwinden, auch ältere, die hier nicht stehen.' : 'Ergebnis und Ausgabe verschwinden.'}\n\nDer Zeitplan bleibt, und nichts davon läuft noch einmal. Was gerade läuft, bleibt stehen. ${Final}`;
        if (await bastionConfirm(text, { title: all ? 'Ganzen Verlauf löschen?' : n === 1 ? 'Diesen Lauf löschen?' : `${n} Läufe löschen?`, ok: 'Löschen', danger: true }) && await J.act('Forget', { device: me.id, ...what })) load();
    }
    const ownPick = picker('own', 'Job', 'Jobs', async list => {
        if (await bastionConfirm(`Alle Läufe und offenen Alarme dieser Jobs verschwinden mit. ${Final}`, { title: list.length === 1 ? '1 Job löschen?' : `${list.length} Jobs löschen?`, ok: 'Löschen', danger: true, items: list.map(j => j.name) }) && await J.act('Delete', { jobs: list.map(j => j.id).join(',') })) load();
    });
    const runPick = picker('runs', 'Lauf', 'Läufe', list => forget({ runs: list.map(r => r.id).join(',') }, list.length));
    const scriptPick = picker('scripts', 'Lauf', 'Läufe', list => forget({ scripts: list.map(r => r.id).join(',') }, list.length));
    let mayForget = false;
    const closed = r => !['running', 'waiting'].includes(r.state);
    for (const b of root.querySelectorAll('[data-jd-clear]')) b.addEventListener('click', () => forget({ all: b.dataset.jdClear === 'runs' ? 'jobs' : 'scripts' }, 0, true));
    const play = j => { const b = iconButton(Icons.run, 'Jetzt hier ausführen', () => J.run(j, { only: me, done: load }), 'ck-run'); b.disabled = !j.run; return b; };
    const hist = j => iconButton(Icons.hist, 'Verlauf', () => J.history(j.id, me.id, load));
    function line(j, ...cells) {
        const tr = el('tr', j.enabled || j.cancelled ? null : 'faded', j.own && (j.manage && window.bastionMay('jobs.manage.delete') ? ownPick.cell(j.id, j.name, j) : ownPick.cell()), mark(el('td', 'host', named(j)), j.name), mark(el('td', null, state(j)), stateText(j)), el('td', null, j.kindText), ...cells);
        tr.sortItem = j;
        tr.addEventListener('contextmenu', e => { if (e.shiftKey) return; e.preventDefault(); menu(j, e.clientX, e.clientY); });
        return tr;
    }
    const dots = j => { const b = iconButton(Icons.dots, 'Weitere Aktionen', () => { const r = b.getBoundingClientRect(); menu(j, r.right - 240, r.bottom + 4); }); return b; };
    /** Abbrechen gibt es, solange noch ein Termin kommt oder ein Lauf offen ist. */
    const live = j => j.enabled && !j.cancelled && (j.next.at || j.next.state === 'boot' || ['waiting', 'running'].includes(j.last?.state));

    const assigned = table('assigned', () => hidden(false) ? 'Für dieses Gerät sind alle Jobs ausgeschaltet.' : 'Kein Job aus einer Zuweisung läuft auf diesem Gerät.', shown(false), j => {
        const via = j.via?.filter(v => v.name) ?? [], places = el('td', null, ...via.flatMap((v, i) => [i ? ', ' : '', v.href ? link(v.href, v.name) : raw('span', null, v.name)]), !via.length && el('span', 'muted', 'Einzeln gewählt'));
        const tr = line(j, mark(places, via.length ? via.map(v => v.name).join('\n') : bastionSay('Einzeln gewählt')), el('td', null, j.plan), ...times(j));
        tr.append(el('td', 'ck-acts', el('span', null, play(j), hist(j), dots(j))));
        return tr;
    }, some(false));
    const own = table('own', () => hidden(true) ? 'Hier sind alle Jobs ausgeschaltet.' : 'Noch kein Job nur für dieses Gerät.', shown(true), j => {
        const acts = el('span', null, play(j));
        if (j.manage && window.bastionMay('jobs.manage.switch') && live(j)) { const b = button('Abbrechen', 'secondary small', () => J.cancel(j, me.name, load)); acts.append(b); }
        acts.append(hist(j), dots(j));
        return Object.assign(line(j, el('td', null, j.plan), ...times(j), el('td', 'ck-acts', acts)));
    }, some(true));
    function menu(j, x, y) {
        const { item } = window.bastionMenu, on = j.enabled;
        window.bastionMenu(x, y, j.name, [
            item('open', Icons.open, 'Job öffnen') + item('history', Icons.hist, 'Verlauf') + (j.run ? item('run', Icons.run, 'Jetzt hier ausführen') : ''),
            j.manage && (j.own && window.bastionMay('jobs.manage.edit') ? item('edit', Icons.pen, 'Bearbeiten') : '') + (!window.bastionMay('jobs.manage.switch') ? '' : (j.own && live(j) ? item('cancel', Icons.stop, 'Abbrechen') : '') + item('toggle', on ? Icons.stop : Icons.done, j.own ? on ? 'Ausschalten' : 'Einschalten' : on ? 'Für alle Geräte ausschalten' : 'Für alle Geräte einschalten')),
            j.manage && window.bastionMay('jobs.manage.delete') && j.own && item('delete', Icons.bin, 'Löschen', '', 'danger'),
        ].filter(Boolean), what => ({
            open: () => { location.href = `/jobs?open=${j.id}`; }, history: () => J.history(j.id, me.id, load), run: () => J.run(j, { only: me, done: load }), edit: () => edit(j.id), cancel: () => J.cancel(j, me.name, load),
            toggle: () => toggle(j), delete: () => J.remove({ ...j, single: true }, load),
        })[what]?.());
    }
    /** Ein Job aus Zuweisungen gilt auch für andere Geräte, die Rückfrage nennt ihre Zahl. */
    async function toggle(j) {
        let job = { ...j, single: true };
        if (!j.own) { const r = await J.get('Job', { id: j.id }, 'toggle-' + j.id); if (!r) return; job = r.job; }
        if (await J.toggle(job, !j.enabled, true)) load();
    }

    // ---------- Verlauf ----------
    let runs = [];
    const old = table('runs', 'Auf diesem Gerät ist noch kein Job gelaufen.', () => runs, r => {
        const log = () => J.log(r.id, load), text = r.message && el('button', 'link-button jb-res' + (r.state === 'bad' ? ' pm-cause' : ''), r.message); if (text) { text.type = 'button'; text.addEventListener('click', e => { e.stopPropagation(); log(); }); }
        const acts = el('span', null, iconButton(Icons.log, 'Log anzeigen', log));
        if (r.state === 'bad' || r.state === 'warn') { const t = el('a', 'icon-button', icon(Icons.load)); t.href = J.url('RunText', { id: r.id }); t.download = ''; t.dataset.tip = 'Fehlerdetails als Textdatei'; t.setAttribute('aria-label', 'Fehlerdetails als Textdatei'); acts.append(t); }
        if (r.ack) acts.append(iconButton(Icons.done, 'Als erledigt markieren', () => J.settle([J.asItem(r)], load)));
        const gone = mayForget && closed(r); if (gone) acts.append(iconButton(Icons.bin, 'Löschen …', () => forget({ runs: r.id }, 1), 'danger-text'));
        const message = el('td', 'pm-wide', text || el('span', 'muted', Dash)); if (r.acked?.note) message.append(raw('small', 'muted pm-under', `${r.acked.by}: ${r.acked.note}`));
        const tr = el('tr', null, gone ? runPick.cell(r.id, r.jobName, r) : runPick.cell(), mark(el('td', 'host', named(r)), r.jobName), mark(el('td', null, status(r)), bastionSay(r.stateText)), el('td', null, r.kindText), mark(el('td', 'nowrap', when(r.slot, r.zone)), undefined, r.slot), mark(cell('nowrap', J.until(r.slot, r.finished, r.zone)), undefined, r.finished ?? 0), message, J.output(r, log), el('td', 'ck-acts', acts));
        tr.sortItem = r; tr.dataset.rowDetails = ''; tr.dataset.newTab = `/jobs?open=${r.job}&view=runs`;
        tr.addEventListener('click', e => { if (!e.target.closest('a, button')) log(); });
        return J.menu(tr, r, load, { device: false });
    });

    // ---------- Skripte von Hand (ab 0.111.0) ----------
    const S = window.bastionScripts, Occasions = { manual: 'Von Hand', test: 'Test', heal: 'Selbstheilung', condition: 'Bedingung' };
    let scripts = [];
    const byHand = $('[data-jd-scripts]') && table('scripts', 'Auf diesem Gerät ist noch kein Skript von Hand gelaufen.', () => scripts, r => {
        const open = el('button', 'link-button', r.name), [cls, label] = S.States[r.state] ?? ['', r.state], why = Occasions[r.occasion] ?? r.occasion;
        open.type = 'button'; open.translate = false; open.addEventListener('click', e => { e.stopPropagation(); S.show(r.id, r.name).then(load); });
        const tr = el('tr', null, mayForget && closed(r) ? scriptPick.cell(r.id, r.name, r) : scriptPick.cell(), mark(el('td', 'host', el('span', 'jb-name', el('span', 'jb-i', icon(S.Icons.code)), open)), r.name), mark(el('td', null, badge(cls, label)), bastionSay(label)), mark(cell('nowrap', when(r.started, zone)), undefined, r.started),
            mark(cell('nowrap', r.finished && S.seconds(r.milliseconds)), undefined, r.milliseconds), el('td', null, r.by && raw('span', null, r.by), raw('small', 'muted pm-under', bastionSay(why))), el('td', 'pm-wide', r.problem || r.summary ? raw('span', r.problem ? 'pm-cause' : null, r.problem || r.summary) : el('span', 'muted', Dash)));
        tr.sortItem = r; tr.dataset.rowDetails = '';
        tr.addEventListener('click', e => { if (!e.target.closest('a, button')) open.click(); });
        return tr;
    });
    async function loadScripts() { if (!byHand) return; const r = await window.bastionDom.call(S.url('Runs', { agent: me.id, take: 200 })).catch(() => null); if (r?.ok) { scripts = r.runs; byHand(true); } }

    // ---------- Neuer Job ----------
    async function edit(id) {
        const [c, r] = await Promise.all([choices ?? J.get('Choices'), id ? J.get('Job', { id }, 'edit') : null]);
        if (!c || id && !r) return;
        choices = c;
        if (id && !r.form) { bastionToast('Dafür fehlt dir das Recht „Jobs: Jobs anlegen und ändern“.', 'error'); return; }
        const d = bastionDialog('', 'jb-dialog'), start = r?.form ?? null;
        d.head.replaceChildren(el('span', null, id ? 'Job bearbeiten auf' : 'Neuer Job auf'), ' ', raw('span', null, me.name));
        d.d.dataset.noDraft = d.d.dataset.noDirty = '';
        let form = null, base = null, draft = null;
        const dirty = () => base !== null && JSON.stringify(form.read()) !== base;
        function build(values) {
            form = window.bastionJobForm(values, choices, { device: me, change: () => draft?.changed() });
            d.content.replaceChildren(form.box);
            base ??= JSON.stringify(form.read());
        }
        build(start);
        draft = bastionDraft({ key: `/devices/${me.id}#job-${id ?? 'neu'}`, base: JSON.parse(base), isDirty: () => d.d.isConnected && dirty(), read: () => form.read(), apply: build });
        draft.offer(d.content);
        d.cancel.addEventListener('click', () => draft.saved());
        d.ok.textContent = 'Speichern';
        d.ok.addEventListener('click', async () => {
            if (!form.valid()) return;
            d.ok.disabled = true;
            const a = await J.send('Save', { ...form.read(), job: id ?? null, assignments: [], devices: [me.id] });
            d.ok.disabled = false;
            if (!a.ok) { form.say(a.message); return; }
            draft.saved(); d.d.close(); bastionToast(a.message, 'ok'); load();
        });
        if (!id) form.name.focus({ preventScroll: true });
    }
    // Der Eintrag im Menü „…“ führt auf diesen Reiter, hier geht das Fenster gleich auf.
    document.addEventListener('click', e => {
        const a = e.target.closest('[data-job-new]');
        if (!a || e.ctrlKey || e.metaKey || e.shiftKey) return;
        e.preventDefault(); a.closest('details')?.removeAttribute('open'); edit();
    });

    // ---------- Laden ----------
    async function load() {
        loadScripts();
        const [r, h] = await Promise.all([J.get('Device', { device: me.id }), J.get('Runs', { device: me.id, days: Days }, 'device-runs')]);
        if (r) { rows = r.rows; zone = r.zone; mayForget = r.forget; for (const b of root.querySelectorAll('[data-jd-clear]')) b.hidden = !r.forget; if (byHand) byHand(true); if (add) add.hidden = !r.create; assigned(true); own(true); }
        if (h) { runs = h.rows; $('[data-jd-more]').hidden = !h.more; old(true); }
        const dot = document.querySelector('[data-jobs-dot]');
        if (dot && r) dot.hidden = !rows.some(j => j.enabled && j.last?.state === 'bad' && !j.last.acked);
    }
    document.addEventListener('bastion:script', loadScripts);
    off.addEventListener('change', () => { assigned(true); own(true); });
    load().then(() => {
        const q = new URLSearchParams(location.search);
        if (!q.get('new')) return;
        q.delete('new'); window.history.replaceState(null, '', `${location.pathname}?${q}`);
        if (add && !add.hidden) edit();
    });
    bastionFresh.every(() => J.quietly(load));
})();
