// Bastion RMM – Ereignisanzeige in Fenster, Tab oder Overlay. Daten kommen per JSON (Pages/Devices/Events.cshtml.cs).
(() => {
    'use strict';
    const root = document.querySelector('[data-events]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const base = root.dataset.base;
    const stateEl = $('[data-events-state]');
    $('[data-tool-close]').addEventListener('click', () => bastionPopup.leave(() => history.back()));
    bastionPopup.tabButton($('[data-tool-tab]'), () => `${base}#${encodeURIComponent(log)}`);
    const rows = $('[data-events-rows]');
    if (!rows) { stateEl.textContent = 'Nicht verfügbar'; return; }
    const detail = $('[data-events-detail]'), more = $('[data-events-more]');
    // Beim Umzug in einen Tab steht das Protokoll hinter dem #.
    let log = decodeURIComponent(location.hash.slice(1)) || 'System', entries = [], before = 0, loading = false;

    const setState = (text, kind) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (kind ? ' ' + kind : ''); };
    const fmt = s => s ? new Date(s).toLocaleString(bastionLang.words, { dateStyle: 'medium', timeStyle: 'medium' }) : '';
    const levelClass = l => l === 1 || l === 2 ? 'bad' : l === 3 ? 'warn' : 'info';
    const levelIcon = l => l === 1 || l === 2
        ? '<circle cx="12" cy="12" r="9"/><path d="M15 9l-6 6M9 9l6 6"/>'
        : l === 3 ? '<path d="M12 3l10 18H2z"/><path d="M12 10v5M12 18h.01"/>'
            : '<circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5h.01"/>';

    async function api(handler, params = {}) {
        const url = new URL(base, location.origin);
        url.searchParams.set('handler', handler);
        for (const [k, v] of Object.entries(params)) if (v !== '' && v != null) url.searchParams.set(k, v);
        const res = await fetch(url, { headers: { Accept: 'application/json' } });
        if (!res.ok) throw new Error(res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}`);
        const body = await res.json();
        if (!body.ok) throw new Error(body.message || 'Fehler');
        return body.data;
    }

    async function loadLogs() {
        const box = $('[data-events-logs]');
        try {
            const logs = await api('Logs');
            const common = ['Application', 'System', 'Security', 'Setup'];
            const label = n => ({ Application: 'Anwendung', System: 'System', Security: 'Sicherheit', Setup: 'Installation' })[n] ?? n;
            const make = l => {
                const b = document.createElement('button');
                b.type = 'button'; b.className = 'menu-item' + (l.name === log ? ' active' : '');
                b.title = l.name;
                b.innerHTML = '<span class="tool-log-name"></span><small class="muted"></small>';
                b.firstChild.textContent = label(l.name);
                b.lastChild.textContent = l.records != null ? l.records.toLocaleString(bastionLang.numbers) : '';
                b.addEventListener('click', () => {
                    log = l.name;
                    box.querySelectorAll('.menu-item.active').forEach(x => x.classList.remove('active'));
                    b.classList.add('active');
                    load(true);
                });
                return b;
            };
            const head = t => Object.assign(document.createElement('div'), { className: 'menu-head', textContent: t });
            const win = logs.filter(l => common.includes(l.name)), rest = logs.filter(l => !common.includes(l.name));
            const filter = Object.assign(document.createElement('input'), { type: 'search', placeholder: 'Protokolle filtern', className: 'tool-log-filter' });
            const restBox = document.createElement('div');
            restBox.append(...rest.map(make));
            filter.addEventListener('input', () => {
                const q = filter.value.toLowerCase();
                restBox.querySelectorAll('.menu-item').forEach(b => b.hidden = q && !b.title.toLowerCase().includes(q));
            });
            box.replaceChildren(head('Windows-Protokolle'), ...win.map(make), head('Anwendungs- und Dienstprotokolle'), filter, restBox);
        } catch (e) {
            box.innerHTML = '<div class="tool-pad"></div>';
            box.firstChild.textContent = e.message;
        }
    }

    async function load(reset) {
        if (loading) return;
        loading = true;
        if (reset) { entries = []; before = 0; rows.replaceChildren(); showDetail(null); }
        setState('Lade …', 'connecting');
        more.hidden = true;
        let failed = false;
        try {
            const levels = [...root.querySelectorAll('.tool-levels input:checked')].map(i => i.value).join(',');
            const page = await api('Query', {
                log, levels: levels || '9', before: before || '', max: 200,
                search: $('[data-events-search]').value.trim(), eventId: $('[data-events-id]').value,
            });
            entries.push(...page.entries);
            if (page.entries.length) before = page.entries[page.entries.length - 1].recordId;
            render(page.entries);
            more.hidden = !page.more;
            setState(`${entries.length.toLocaleString(bastionLang.numbers)} Ereignisse`, 'online');
        } catch (e) {
            failed = true;
            setState(e.message, 'offline');
        } finally {
            loading = false;
            $('[data-events-empty]').hidden = entries.length > 0 || failed;
            // Antwortet das Gerät nicht, gibt es noch den gespeicherten Stand.
            const saved = $('[data-events-saved]');
            if (saved) saved.hidden = entries.length > 0 || !failed;
        }
    }

    function render(list) {
        rows.append(...list.map(e => {
            const tr = document.createElement('tr');
            const lvl = document.createElement('td');
            lvl.className = 'tool-level ' + levelClass(e.level);
            lvl.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true">${levelIcon(e.level)}</svg>`;
            lvl.append(e.levelName); lvl.dataset.sort = e.level || 4; // Stufe 0 steht unter Windows bei den Informationen
            const cells = [fmt(e.time), e.provider, String(e.eventId), e.task || 'Keine'].map((t, i) =>
                Object.assign(document.createElement('td'), { textContent: t, className: i === 2 ? 'num' : '' }));
            tr.append(lvl, ...cells);
            tr.addEventListener('click', () => {
                rows.querySelectorAll('tr.selected').forEach(r => r.classList.remove('selected'));
                tr.classList.add('selected');
                showDetail(e);
            });
            window.bastionRowMenu(tr, () => [{ label: 'Einzelheiten', icon: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 11v5M12 8h.01', run: () => tr.click() }, { label: 'Meldung kopieren', icon: 'M9 9h11v11H9zM5 15H4V4h11v1', run: () => copyEvent(e) }], `${e.provider}, ${e.eventId}`);
            return tr;
        }));
    }

    const copyEvent = e => window.bastionDom.copy(`${log} | ${fmt(e.time)} | ${e.levelName} | ${e.provider} | ID ${e.eventId}\n${e.message}`);
    function showDetail(e) {
        if (!e) { detail.innerHTML = '<div class="muted tool-pad">Ereignis auswählen, um Details zu sehen.</div>'; return; }
        const pre = Object.assign(document.createElement('pre'), { className: 'tool-message', textContent: e.message });
        const dl = document.createElement('dl');
        dl.className = 'tool-props';
        for (const [k, v] of [['Protokollname', log], ['Quelle', e.provider], ['Protokolliert', fmt(e.time)], ['Ereignis-ID', e.eventId],
            ['Aufgabenkategorie', e.task || 'Keine'], ['Ebene', e.levelName], ['Benutzer', e.user || 'Nicht zutreffend'], ['Datensatz', e.recordId]]) {
            dl.append(Object.assign(document.createElement('dt'), { textContent: k }), Object.assign(document.createElement('dd'), { textContent: String(v) }));
        }
        const copy = Object.assign(document.createElement('button'), { type: 'button', className: 'button secondary', textContent: 'Kopieren' });
        copy.addEventListener('click', () => copyEvent(e));
        const head = document.createElement('div');
        head.className = 'tool-detail-head';
        head.append(Object.assign(document.createElement('strong'), { textContent: `Ereignis ${e.eventId}, ${e.provider}` }), copy);
        detail.replaceChildren(head, pre, dl);
    }

    $('[data-events-filter]').addEventListener('submit', ev => { ev.preventDefault(); load(true); });
    root.querySelectorAll('.tool-levels input').forEach(i => i.addEventListener('change', () => load(true)));
    more.addEventListener('click', () => load(false));
    loadLogs();
    load(true);
})();
