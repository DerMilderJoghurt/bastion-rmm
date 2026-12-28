// Rollen & Rechte (seit 0.107.0): Stufen, Suche und Filter auf der Seite einer Rolle und eines Benutzers, dazu der Vergleich aller Rollen.
(() => {
    'use strict';
    const Levels = ['Nichts', 'Ansehen', 'Bedienen', 'Ändern'];
    const Warn = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 4l9 16H3zM12 10v4M12 17h.01" /></svg>';
    const words = text => text.toLocaleLowerCase().split(/\s+/).filter(Boolean);

    /** Ein Satz Rechte: rights = Map(Schlüssel → { key, level, danger, implies: [Schlüssel], label }). */
    function graph(rights) {
        const back = new Map();
        for (const r of rights.values()) for (const k of r.implies) if (rights.has(k)) (back.get(k) || back.set(k, []).get(k)).push(r.key);
        const walk = (start, next) => {
            const seen = new Set(), open = [...start];
            while (open.length) for (const k of next(open.pop())) if (rights.has(k) && !seen.has(k)) { seen.add(k); open.push(k); }
            return seen;
        };
        return {
            /** Was diese Rechte einschließen. */
            needs: keys => walk(keys, k => rights.get(k).implies),
            /** Was ohne diese Rechte nicht geht. */
            dependents: keys => walk(keys, k => back.get(k) || []),
        };
    }
    /** Stufe: alles bis dahin ohne die gefährlichen Rechte. null = eigene Auswahl. Gleiche Regel in _RightsEditor.cshtml. */
    function stage(rights, has) {
        const plain = rights.filter(r => !r.danger), on = plain.filter(r => has(r.key));
        if (!on.length) return rights.some(r => has(r.key)) ? null : 0;
        const top = Math.max(...on.map(r => r.level));
        return plain.every(r => r.level > top || has(r.key)) ? top : null;
    }
    /** Fragt nach, wenn mit dem Abwählen anderes wegfällt. */
    const askLoss = (name, n) => window.bastionConfirm(n === 1 ? `Ein weiteres Recht geht nicht ohne „${name}“. Beide abwählen?` : `${n} weitere Rechte gehen nicht ohne „${name}“. Alle abwählen?`, { ok: 'Abwählen', cancel: 'Abbrechen' });
    function tellGain(names) {
        if (!names.length) return;
        const list = names.slice(0, 3).join(', ');
        window.bastionToast(names.length > 3 ? `Mit eingeschaltet, weil es ohne nicht geht: ${list} und ${names.length - 3} mehr` : `Mit eingeschaltet, weil es ohne nicht geht: ${list}`, 'info', 6000);
    }
    /** Hebt die gesuchten Wörter hervor. */
    function mark(span, search) {
        const text = span.textContent, low = text.toLocaleLowerCase(), hits = [];
        for (const w of search) for (let i = low.indexOf(w); i >= 0; i = low.indexOf(w, i + w.length)) hits.push([i, i + w.length]);
        if (!hits.length) { if (span.childElementCount) span.textContent = text; return; }
        hits.sort((a, b) => a[0] - b[0]);
        const out = [];
        let at = 0;
        for (const [from, to] of hits) {
            if (to <= at) continue;
            const start = Math.max(from, at), m = document.createElement('mark');
            out.push(text.slice(at, start)); m.textContent = text.slice(start, to); out.push(m); at = to;
        }
        span.replaceChildren(...out, text.slice(at));
    }
    const remember = (key, value) => { try { if (value === undefined) return JSON.parse(sessionStorage.getItem(key)); sessionStorage.setItem(key, JSON.stringify(value)); } catch { } return null; };

    // ---- Seite einer Rolle oder eines Benutzers ----
    function editor(root) {
        const $ = s => root.querySelector(s), form = $('[data-rights-form]'), full = $('[data-full]'), body = $('[data-rights-body]');
        const areas = [...root.querySelectorAll('[data-area]')].map(e => ({ e, name: e.querySelector('strong').textContent }));
        const rights = new Map(), topics = [];
        for (const area of areas) {
            area.topics = [...area.e.querySelectorAll('[data-topic]')].map(e => {
                const topic = { e, area, title: e.querySelector('[data-title]') };
                topic.name = topic.title.textContent;
                topic.rights = [...e.querySelectorAll('.rr-r')].map(row => {
                    const box = row.querySelector('input'), label = row.querySelector('[data-label]');
                    const r = { key: box.value, level: +row.dataset.level, danger: row.dataset.danger === '1', fresh: row.dataset.new === '1', inherited: row.dataset.inherited === '1', implies: box.dataset.implies.split(' ').filter(Boolean), row, box, label, topic };
                    r.text = `${area.name} ${topic.name} ${label.textContent}`.toLocaleLowerCase();
                    rights.set(r.key, r);
                    return r;
                });
                topics.push(topic);
                return topic;
            });
            area.rights = area.topics.flatMap(t => t.rights);
        }
        const links = graph(rights), has = k => { const r = rights.get(k); return r.box.checked || r.inherited; };
        const nameOf = r => `${r.topic.name}: ${r.label.textContent}`;

        function show(part, list) {
            const n = list.filter(r => has(r.key)).length, danger = list.filter(r => r.danger && has(r.key)).length, now = stage(list, has);
            const count = part.querySelector('.rr-n'), warn = part.querySelector('.rr-d');
            count.textContent = `${n} von ${list.length}`; count.classList.toggle('zero', !n);
            warn.hidden = !danger; warn.querySelector('b').textContent = danger;
            part.querySelector('.rr-seg').classList.toggle('own', now === null);
            part.querySelectorAll('[data-stage]').forEach(b => { const on = +b.dataset.stage === now; b.classList.toggle('on', on); b.setAttribute('aria-pressed', String(on)); });
        }
        function sync() {
            for (const a of areas) show(a.e.querySelector('header'), a.rights);
            for (const t of topics) show(t.e.querySelector('.rr-th'), t.rights);
            $('[data-given]').textContent = [...rights.keys()].filter(has).length;
            if (full) body.hidden = full.checked;
        }
        /** Setzt mehrere Rechte. group = Rechte, die gerade als Ganzes gemeint sind: Was darin mitgeht, braucht keine Rückfrage. */
        async function change(on, off, group, name) {
            const gone = off.filter(r => r.box.checked && !r.box.disabled);
            const lost = [...links.dependents(gone.filter(r => !r.inherited).map(r => r.key))].map(k => rights.get(k)).filter(r => r.box.checked && !r.box.disabled && !gone.includes(r));
            const outside = lost.filter(r => !group.includes(r));
            if (outside.length && !await askLoss(name, outside.length)) return false;
            [...gone, ...lost].forEach(r => { r.box.checked = false; });
            on.filter(r => !r.box.disabled).forEach(r => { r.box.checked = true; });
            const extra = [...links.needs(on.map(r => r.key))].map(k => rights.get(k)).filter(r => !has(r.key));
            extra.forEach(r => { r.box.checked = true; });
            tellGain(extra.filter(r => !group.includes(r)).map(nameOf));
            sync();
            form.dispatchEvent(new Event('change', { bubbles: true }));
            return true;
        }
        const setStage = (list, level, name) => change(list.filter(r => !r.danger && r.level <= level), list.filter(r => r.level > level), list, name);

        root.addEventListener('click', e => {
            const button = e.target.closest('[data-stage]');
            if (button) {
                const topic = topics.find(t => t.e.contains(button)), area = areas.find(a => a.e.contains(button));
                setStage((topic || area).rights, +button.dataset.stage, (topic || area).name);
                return;
            }
            const head = e.target.closest('[data-open]');
            if (head) { toggle(head.closest('[data-topic]') || head.closest('[data-area]')); keep(); return; }
            const chip = e.target.closest('[data-show]');
            if (chip) { filter.show = chip.dataset.show; apply(); keep(); }
        });
        // Nur echte Klicks: Beim Wiederherstellen eines Entwurfs steht schon alles fest.
        form.addEventListener('change', async e => {
            if (e.target === full) { sync(); return; }
            const r = e.isTrusted && rights.get(e.target.value);
            if (!r) { if (e.target !== form) sync(); return; }
            if (r.box.checked) await change([r], [], [r], nameOf(r));
            else { r.box.checked = true; if (!await change([], [r], [r], nameOf(r))) sync(); }
        });
        form.addEventListener('bastion:restored', sync);

        // Aufklappen, Suche und Filter
        const filter = { show: '', search: '' }, Store = `bastion-rights:${location.pathname}`, search = $('[data-rights-search]');
        const active = () => filter.show || filter.search;
        function set(e, open) { e.classList.toggle('open', open); e.querySelector('[data-open]').setAttribute('aria-expanded', String(open)); }
        const toggle = e => set(e, !e.classList.contains('open'));
        let before = null;
        function apply() {
            const find = words(filter.search), on = active();
            if (on && !before) before = new Set([...areas, ...topics].filter(x => x.e.classList.contains('open')).map(x => x.e));
            let hits = 0;
            for (const r of rights.values()) {
                const hit = (!filter.show || (filter.show === 'on' ? has(r.key) : filter.show === 'danger' ? r.danger : r.fresh)) && find.every(w => r.text.includes(w));
                r.row.hidden = !hit; if (hit) hits++;
                mark(r.label, find);
            }
            for (const t of topics) { mark(t.title, find); t.e.hidden = t.rights.every(r => r.row.hidden); if (on || before) set(t.e, on ? true : before.has(t.e)); }
            for (const a of areas) { a.e.hidden = a.topics.every(t => t.e.hidden); if (on || before) set(a.e, on ? true : before.has(a.e)); }
            if (!on) before = null;
            root.querySelectorAll('[data-show]').forEach(b => { const yes = b.dataset.show === filter.show; b.classList.toggle('on', yes); b.setAttribute('aria-pressed', String(yes)); });
            root.querySelectorAll('[data-legend]').forEach(l => { l.hidden = l.dataset.legend !== filter.show; });
            const line = $('[data-hits]');
            line.hidden = !filter.search && hits > 0;
            line.textContent = hits === 1 ? 'Ein Recht gefunden' : hits ? `${hits} Rechte gefunden` : filter.show === 'on' && !filter.search ? 'Hier ist noch kein Recht vergeben.' : 'Kein Recht gefunden. Such nach einem anderen Wort oder klick auf „Alle“.';
        }
        const keep = () => remember(Store, { show: filter.show, search: filter.search, open: [...areas, ...topics].map((x, i) => (before ? before.has(x.e) : x.e.classList.contains('open')) ? i : -1).filter(i => i >= 0) });
        search.addEventListener('input', () => { filter.search = search.value.trim(); apply(); keep(); });
        search.addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); });
        $('[data-scope-add]')?.addEventListener('change', e => { if (e.target.value) { const a = document.createElement('a'); a.href = e.target.value; e.target.value = ''; root.append(a); a.click(); a.remove(); } });

        // Sprung zu einem Recht: „#recht=schlüssel“.
        function jump() {
            const r = rights.get(/^#recht=([\w.]+)$/.exec(location.hash)?.[1]);
            if (!r || body.hidden) return false;
            window.bastionReveal?.(r.row);
            filter.show = filter.search = search.value = ''; apply();
            set(r.topic.area.e, true); set(r.topic.e, true);
            r.row.scrollIntoView({ block: 'center' }); r.row.classList.add('spot'); setTimeout(() => r.row.classList.remove('spot'), 2500);
            return true;
        }
        addEventListener('hashchange', jump);
        const last = remember(Store);
        if (last && !location.hash.startsWith('#recht=')) {
            const all = [...areas, ...topics];
            (last.open || []).forEach(i => all[i] && set(all[i].e, true));
            filter.show = ['on', 'danger', 'new'].includes(last.show) && $(`[data-show="${last.show}"]`) ? last.show : ''; filter.search = search.value = String(last.search || '');
        }
        sync(); apply();
        document.addEventListener('DOMContentLoaded', jump);
    }
    document.querySelectorAll('.rr[data-rights]').forEach(editor);

    // ---- Neue Rolle ----
    const dialog = document.getElementById('role-new');
    function create(from = '') {
        const form = dialog.querySelector('form'), copy = form.elements.copyFrom;
        form.reset();
        if (copy.bastionSet) copy.bastionSet(from); else copy.value = from;
        dialog.showModal(); form.elements.name.focus();
    }
    if (dialog) {
        document.querySelector('[data-role-new]').addEventListener('click', () => create());
        document.addEventListener('click', e => { const b = e.target.closest('[data-role-copy]'); if (b) create(b.dataset.roleCopy); });
        dialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
        const query = new URLSearchParams(location.search), copy = query.get('kopie');
        if (copy) {
            document.addEventListener('DOMContentLoaded', () => create(copy));
            history.replaceState(history.state, '', location.pathname);
        }
    }

    // ---- Rollen vergleichen ----
    const root = document.querySelector('[data-compare]');
    if (!root) return;
    const $ = s => root.querySelector(s), may = root.dataset.canManage === '1';
    const rights = new Map(), areas = [];
    for (const tr of root.querySelectorAll('tbody tr')) {
        const name = tr.cells[0].textContent.trim();
        if (tr.classList.contains('a')) areas.push({ tr, name, topics: [], rights: [] });
        else if (tr.classList.contains('t')) areas.at(-1).topics.push({ tr, name, title: tr.querySelector('.rr-h span'), rights: [] });
        else {
            const area = areas.at(-1), topic = area.topics.at(-1), d = tr.dataset;
            const r = { tr, key: d.key, level: +d.level, danger: d.danger === '1', implies: d.implies.split(' ').filter(Boolean), label: tr.querySelector('[data-label]'), topic };
            r.name = `${topic.name}: ${r.label.textContent}`; r.text = `${area.name} ${r.name}`.toLocaleLowerCase();
            rights.set(r.key, r); topic.rights.push(r); area.rights.push(r);
        }
    }
    const keys = [...rights.keys()], links = graph(rights);
    const roles = [...root.querySelectorAll('th[data-role]')].map(th => {
        const full = th.dataset.full === '1', now = new Set(full ? keys : th.dataset.rights.split(',').filter(Boolean).map(i => keys[i]));
        return { th, id: th.dataset.role, name: th.dataset.name, full, now, saved: new Set(now) };
    });
    const list = role => keys.filter(k => role.now.has(k)), diff = role => keys.filter(k => role.now.has(k) !== role.saved.has(k)).length;
    const differs = r => roles.some(x => x.now.has(r.key) !== roles[0].now.has(r.key));

    function badge(td, part, role) {
        const n = part.rights.filter(r => role.now.has(r.key)).length, danger = part.rights.filter(r => r.danger && role.now.has(r.key)).length;
        const level = stage(part.rights, k => role.now.has(k)), whole = n === part.rights.length;
        const text = document.createElement('span');
        text.className = `rr-lv ${whole ? 's3' : level === null ? 'own' : 's' + level}`;
        text.textContent = whole ? 'Alles' : level === null ? `${n} von ${part.rights.length}` : Levels[level];
        td.replaceChildren(text);
        if (danger && !role.full) { const d = document.createElement('span'); d.className = 'rr-d'; d.dataset.tip = 'Gefährliche Rechte'; d.innerHTML = Warn; d.append(danger); td.append(d); }
    }
    function check(td, r, role) {
        let box = td.firstElementChild;
        if (!box) {
            box = document.createElement('input'); box.type = 'checkbox'; box.disabled = !may || role.full; box.dataset.noDraft = '';
            box.setAttribute('aria-label', `${r.name} für ${role.name}`);
            box.addEventListener('change', () => set(role, r, box.checked));
            td.append(box);
        }
        box.checked = role.now.has(r.key);
        td.classList.toggle('chg', role.now.has(r.key) !== role.saved.has(r.key));
    }
    /** Zellen entstehen erst, wenn eine Zeile zu sehen ist: Bei vielen Rollen wären es sonst Tausende. */
    function draw(tr, fill) {
        while (tr.cells.length <= roles.length) tr.insertCell();
        roles.forEach((role, i) => fill(tr.cells[i + 1], role));
    }
    const state = { search: [], only: false };
    function refresh() {
        for (const a of areas) {
            const hits = a.rights.filter(r => state.search.every(w => r.text.includes(w)) && (!state.only || differs(r))), shown = new Set(hits), openA = state.search.length ? !a.shut : !!a.open;
            a.tr.hidden = !hits.length; a.tr.classList.toggle('open', openA); a.tr.querySelector('button').setAttribute('aria-expanded', String(openA));
            if (hits.length) draw(a.tr, (td, role) => badge(td, a, role));
            for (const t of a.topics) {
                const some = t.rights.some(r => shown.has(r)), openT = state.search.length ? !t.shut : !!t.open;
                t.tr.hidden = !openA || !some; t.tr.classList.toggle('open', openT); t.tr.querySelector('button').setAttribute('aria-expanded', String(openT));
                if (!t.tr.hidden) { draw(t.tr, (td, role) => badge(td, t, role)); mark(t.title, state.search); }
                for (const r of t.rights) {
                    r.tr.hidden = !openA || !openT || !shown.has(r);
                    if (!r.tr.hidden) { draw(r.tr, (td, role) => check(td, r, role)); mark(r.label, state.search); }
                }
            }
        }
        const none = areas.every(a => a.tr.hidden);
        let line = $('[data-none]');
        if (none && !line) { line = document.createElement('p'); line.className = 'empty'; line.dataset.none = ''; $('.rr-cmp').append(line); }
        if (line) { line.hidden = !none; line.textContent = state.search.length ? 'Kein Recht gefunden. Such nach einem anderen Wort.' : 'Alle Rollen haben die gleichen Rechte.'; }
        roles.forEach(r => r.th.classList.toggle('chg', diff(r) > 0));
    }
    async function set(role, r, on) {
        if (on) {
            const extra = [...links.needs([r.key])].filter(k => !role.now.has(k));
            [r.key, ...extra].forEach(k => role.now.add(k));
            tellGain(extra.map(k => rights.get(k).name));
        } else {
            const lost = [...links.dependents([r.key])].filter(k => role.now.has(k));
            if (lost.length && !await askLoss(r.name, lost.length)) { refresh(); return; }
            [r.key, ...lost].forEach(k => role.now.delete(k));
        }
        refresh(); draft.changed();
        document.dispatchEvent(new Event('bastion:dirty'));
    }
    root.addEventListener('click', e => {
        const tr = e.target.closest('tr.a, tr.t');
        if (!tr || !e.target.closest('td:first-child')) return;
        const part = areas.find(a => a.tr === tr) || areas.flatMap(a => a.topics).find(t => t.tr === tr);
        if (state.search.length) part.shut = !part.shut; else part.open = !part.open;
        refresh();
    });
    $('[data-cmp-search]').addEventListener('input', e => { state.search = words(e.target.value); areas.forEach(a => { a.shut = false; a.topics.forEach(t => { t.shut = false; }); }); refresh(); });
    $('[data-cmp-only]').addEventListener('change', e => { state.only = e.target.checked; refresh(); });

    /** Für die Speicherleiste der Seite (set-page.js). */
    async function save() {
        const dirty = roles.filter(diff);
        let r;
        try {
            const res = await fetch('/settings/roles?handler=Matrix', {
                method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: $('input[name="__RequestVerificationToken"]').value },
                body: JSON.stringify(Object.fromEntries(dirty.map(x => [x.id, list(x)]))),
            });
            r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Der Server antwortet nicht.' }; }
        if (!r.ok) { window.bastionToast(r.message, 'error', 8000); return null; }
        dirty.forEach(x => { x.saved = new Set(x.now); }); draft.saved(base()); refresh();
        return { ok: true, text: r.message, kind: 'ok' };
    }
    const base = () => roles.map(r => [r.id, keys.filter(k => r.saved.has(k))]);
    (window.bastionSaves ||= []).push({ count: () => roles.reduce((n, r) => n + diff(r), 0), save, discard: () => { roles.forEach(r => { r.now = new Set(r.saved); }); draft.saved(); refresh(); } });
    const draft = window.bastionDraft({
        key: '/settings/roles#vergleichen', base: base(), isDirty: () => roles.some(diff), before: root.querySelector('.rr-tools'),
        read: () => Object.fromEntries(roles.filter(diff).map(r => [r.id, list(r)])),
        apply(data) {
            roles.forEach(r => { if (!r.full && Array.isArray(data[r.id])) r.now = new Set(data[r.id].filter(k => rights.has(k))); });
            refresh(); document.dispatchEvent(new Event('bastion:dirty'));
        },
    });
    // „#recht=schlüssel“, zum Beispiel aus der Suche.
    function find() {
        const r = rights.get(/^#recht=([\w.]+)$/.exec(location.hash)?.[1]);
        if (!r) return;
        areas.find(a => a.topics.includes(r.topic)).open = r.topic.open = true;
        refresh(); r.tr.scrollIntoView({ block: 'center' }); r.tr.classList.add('spot'); setTimeout(() => r.tr.classList.remove('spot'), 2500);
    }
    addEventListener('hashchange', find);
    document.addEventListener('DOMContentLoaded', find);
    refresh();
    draft.offer();
})();
