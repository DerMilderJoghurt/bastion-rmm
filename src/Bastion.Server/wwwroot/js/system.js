// Bastion RMM – Reiter „System“ auf der Geräteseite (ab 0.70.4). „Live abfragen“ holt nur den gezeigten Bereich.
(() => {
    'use strict';
    const root = document.querySelector('[data-system]');
    if (!root) return;
    const $ = s => root.querySelector(s), $$ = s => [...root.querySelectorAll(s)];
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
    const td = (text, cls) => el('td', cls, text === null || text === undefined || text === '' ? '—' : text);
    const badge = (text, cls) => { const c = el('td'); c.append(el('span', 'badge ' + (cls || ''), text)); return c; };
    const stamp = v => new Date(v).toLocaleString('de-DE', { dateStyle: 'short', timeStyle: 'short' });
    const day = v => new Date(v).toLocaleDateString('de-DE', { day: '2-digit', month: '2-digit', year: 'numeric' });
    const stateEl = $('[data-live-state]'), filter = $('[data-sys-filter]'), empty = $('[data-sys-empty]');
    const setState = (text, cls) => { stateEl.textContent = text; stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
    const areas = {};
    let shown = null, online = true;

    const Level = { ok: 'ok', warn: 'warn', bad: 'bad' }, Severity = { critical: ['Kritisch', 'bad'], error: ['Fehler', 'bad'], warning: ['Warnung', 'warn'] };
    const None = {
        security: 'Dazu meldet das Gerät nichts.', ports: 'Keine offenen Ports.', shares: 'Keine Freigaben.', printers: 'Keine Drucker eingerichtet.', drivers: 'Keine Treiber anderer Hersteller.',
        certs: 'Keine Zertifikate gefunden.', events: 'Keine Fehler und Warnungen in den letzten 7 Tagen.',
    };
    const name = (text, ...more) => { const c = el('td'); c.append(el('span', 'sw-name', text), ...more.filter(Boolean).flatMap(m => [' ', m])); return c; };
    const Rows = {
        security: f => [td(f.name), f.level ? badge(f.value, Level[f.level]) : td(f.value)],
        ports: p => [td(String(p.port), 'num mono'), td(p.protocol), td(p.process), td(p.address, 'mono fine'), p.local ? badge('Nur vom Gerät selbst') : badge('Im Netzwerk', 'info')],
        shares: s => [name(s.name, s.hidden && el('span', 'badge', 'Versteckt')), td(s.path, 'mono fine'), td(s.type), td(s.description, 'muted')],
        printers: p => [name(p.name, p.default && el('span', 'badge info', 'Standard')), td(p.driver), td(p.port, 'mono fine'), td(p.shared ? 'Ja' : 'Nein'), p.status ? badge(p.status, /offline|fehler|stau/i.test(p.status) ? 'bad' : /^(bereit|druckt)$/i.test(p.status) ? 'ok' : 'warn') : td(null)],
        drivers: d => [td(d.name), td(d.class), td(d.provider), td(d.version, 'mono fine'), td(d.date)],
        certs: c => {
            const left = Math.floor((new Date(c.to) - Date.now()) / 86400000), subject = name(c.subject);
            if (c.names) subject.append(el('span', 'muted fine block', c.names));
            return [subject, td(day(c.to)), left < 0 ? badge('Abgelaufen', 'bad') : badge(left === 1 ? '1 Tag' : `${left} Tage`, left < 14 ? 'bad' : left < 45 ? 'warn' : 'ok'),
                td(c.issuer === c.subject ? 'Selbst ausgestellt' : c.issuer), td(c.store, 'fine'), td(c.hasKey === true ? 'Vorhanden' : c.hasKey === false ? 'Nein' : null), td(c.thumbprint, 'mono fine')];
        },
        events: e => { const [text, cls] = Severity[e.level] || [e.level, '']; return [td(stamp(e.last)), badge(text, cls), td(String(e.count), 'num'), td(e.source), td(e.message, 'sys-message'), td(e.log), td(e.id, 'mono fine')]; },
    };
    const words = () => filter.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
    const matches = x => { const text = Object.values(x).filter(v => typeof v === 'string' || typeof v === 'number').join(' ').toLowerCase(); return words().every(w => text.includes(w)); };
    const fill = (body, list, row) => { body.replaceChildren(...list.filter(matches).map(x => { const tr = el('tr'); tr.append(...row(x)); return tr; })); };

    function render() {
        const button = $(`[data-area="${shown}"]`), key = button.dataset.key, area = areas[shown];
        $$('[data-area]').forEach(b => b.setAttribute('aria-pressed', String(b === button)));
        $$('[data-pane]').forEach(p => { p.hidden = p.dataset.pane !== key || !area; });
        const pane = $(`[data-pane="${key}"]`);
        empty.hidden = true;
        if (!area) { empty.hidden = false; empty.textContent = 'Dazu ist noch nichts gespeichert.'; setState(online ? 'Noch kein Stand' : 'Gerät offline'); return; }
        setState(area.live ? `Live, Stand ${new Date(area.at).toLocaleTimeString('de-DE')}` : `${online ? '' : 'Gerät offline, '}Stand der Inventarisierung ${stamp(area.at)}`, area.live ? 'online' : '');
        if (key === 'network') {
            const n = area.data, facts = [['DNS-Server', n.dns.join(', ')], ['DNS-Suffixe', n.suffixes.join(', ')], ['Proxy', n.proxy || 'Keiner']];
            $('[data-sys-facts]').replaceChildren(...facts.flatMap(([k, v]) => [el('dt', '', k), el('dd', '', v || '—')]));
            fill($('[data-part="routes"] tbody'), n.routes, r => [td(r.target, 'mono'), td(r.gateway, 'mono'), td(r.interface), td(r.metric == null ? null : String(r.metric), 'num')]);
            fill($('[data-part="hosts"] tbody'), n.hosts, h => [td(h.address, 'mono'), td(h.names, 'mono')]);
            for (const part of ['routes', 'hosts']) {
                $(`[data-sys-title="${part}"]`).hidden = !n[part].length;
                $(`[data-part="${part}"]`).closest('.table-scroll').hidden = !n[part].length;
            }
            return;
        }
        fill(pane.querySelector('tbody'), area.data, Rows[key]);
        if (!area.data.length) { pane.hidden = true; empty.hidden = false; empty.textContent = None[key]; }
    }
    function count() {
        for (const b of $$('[data-area]')) {
            const area = areas[b.dataset.area], list = area && Array.isArray(area.data) && b.dataset.key !== 'security' ? area.data : null;
            b.dataset.label ??= b.textContent;
            b.textContent = list ? `${b.dataset.label} (${list.length})` : b.dataset.label;
            // Treiber gibt es z. B. unter Linux nicht. Ist sonst etwas da, fehlt der Bereich also zu Recht.
            b.hidden = !area && Object.keys(areas).length > 0;
        }
    }
    const refreshButton = $('[data-live-refresh]');
    async function load(refresh = false) {
        if (refresh) { refreshButton.disabled = true; setState('Wird live abgefragt …', 'maint'); }
        let r;
        try {
            const res = await fetch(`${root.dataset.base}?handler=System${refresh ? `&refresh=true&kind=${shown}` : ''}`, { headers: { Accept: 'application/json' } });
            if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
            r = await res.json();
        } catch (e) { r = { ok: false, message: e.message, online }; }
        online = r.online !== false;
        refreshButton.disabled = !online;
        if (!online) refreshButton.dataset.tip = 'Das Gerät ist offline, eine Live-Abfrage geht erst wieder, wenn es online ist';
        if (!r.ok) {
            if (refresh && areas[shown]) { render(); window.bastionToast(r.message, 'error'); return; }
            setState(r.message);
            return;
        }
        Object.assign(areas, r.areas);
        count();
        if (!areas[shown]) shown = $$('[data-area]').find(b => areas[b.dataset.area])?.dataset.area ?? shown;
        render();
    }
    $$('[data-area]').forEach(b => b.addEventListener('click', () => {
        shown = b.dataset.area; filter.value = '';
        history.replaceState(null, '', `#${b.dataset.key}`);
        render(); window.dispatchEvent(new Event('resize'));
    }));
    filter.addEventListener('input', render);
    refreshButton.addEventListener('click', () => load(true));
    document.addEventListener('bastion:inventory', e => { e.preventDefault(); if (!e.detail.done) setState('Wird inventarisiert …', 'maint'); else load(); });
    shown = ($(`[data-area][data-key="${CSS.escape(location.hash.slice(1))}"]`) || $('[data-area]')).dataset.area;
    load();
})();
