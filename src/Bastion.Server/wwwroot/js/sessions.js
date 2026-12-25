// Angemeldete Benutzer am Gerät (ab 0.70.4): Geräteliste, Kopf des Geräts und „Benutzer / Gruppen“.
// Daten: { kind, since, users: [{ user, state, since }], last, note }, siehe SessionView.
(() => {
    if (window.bastionSessions) return;
    const Labels = { active: 'Aktiv', locked: 'Gesperrt', disconnected: 'Getrennt', empty: 'Aktiv, aber abgemeldet' }, Order = Object.keys(Labels);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    /** „seit 12 min“, „seit 2 h“, „seit gestern“, „seit 3 Tagen“. */
    function since(value) {
        if (!value) return '';
        const at = new Date(value), now = new Date(), minutes = Math.floor((now - at) / 60000);
        if (minutes < 1) return 'gerade eben';
        if (minutes < 60) return `seit ${minutes} min`;
        const days = Math.round((new Date(now).setHours(0, 0, 0, 0) - new Date(at).setHours(0, 0, 0, 0)) / 86400000);
        return days < 1 || minutes < 360 ? `seit ${Math.floor(minutes / 60)} h` : days < 2 ? 'seit gestern' : `seit ${days} Tagen`;
    }
    const full = value => value ? ` seit ${new Date(value).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' })}` : '';
    const line = (kind, at) => [Labels[kind], since(at)].filter(Boolean).join(', ');
    const text = s => s?.kind ? line(s.kind, s.since) : '–';
    const names = s => !s ? '–' : s.users.length ? s.users[0].user + (s.users.length > 1 ? ` +${s.users.length - 1}` : '') : s.last ? `zuletzt: ${s.last}` : '–';
    /** Beim Darüberfahren alle Benutzer mit ihrem Stand. */
    const tip = s => !s ? '' : s.users.length ? s.users.map(u => `${u.user}: ${Labels[u.state]}${full(u.since)}`).join('\n')
        : [s.kind === 'empty' ? `Das Gerät ist an, niemand ist angemeldet${full(s.since)}` : s.note, s.last && `Zuletzt angemeldet: ${s.last}`].filter(Boolean).join('\n');
    const badge = (kind, at) => el('span', `status sess ${kind}`, line(kind, at));

    /** Zeichnet eine Zelle der Spalten „Benutzer“ (part = user) und „Sitzung“. */
    function cell(td, s, part) {
        td.replaceChildren(part === 'user' ? names(s) : s?.kind ? badge(s.kind, s.since) : '–');
        td.classList.toggle('muted', part === 'user' ? !s?.users.length : !s?.kind);
        const t = tip(s);
        if (t) td.dataset.tip = t; else delete td.dataset.tip;
        td.dataset.filter = part === 'user' ? s?.users.length ? s.users.map(u => u.user).join('\n') : s?.last ?? '–' : Labels[s?.kind] ?? '–';
        td.dataset.sort = part === 'user' ? names(s) : s?.kind ? String(Order.indexOf(s.kind)) : '9';
        return td;
    }
    const read = e => { try { return JSON.parse(e.dataset.sess); } catch { return null; } };
    const scan = root => root.querySelectorAll('[data-sess-cell]').forEach(td => cell(td, read(td), td.dataset.sessCell));

    /** Kopf des Geräts: hält sich selbst aktuell und sagt es dem Reiter „Benutzer / Gruppen“ weiter. */
    function head(chip) {
        const what = chip.querySelector('[data-sess-text]'), panel = document.querySelector('[data-sess-panel]');
        let now = read(chip);
        function draw() {
            chip.hidden = !now?.kind && !now?.last;
            what.replaceChildren(names(now));
            if (now?.kind) what.append(' ', badge(now.kind, now.since));
            const t = tip(now); if (t) chip.dataset.tip = t; else delete chip.dataset.tip;
            if (panel) {
                panel.hidden = !now?.kind;
                panel.querySelector('[data-sess-count]').textContent = `Angemeldet (${now?.users.length ?? 0})`;
                panel.querySelector('[data-sess-list]').replaceChildren(...(now?.users.length ? now.users.map(u => { const li = el('li'); li.append(el('strong', null, u.user), badge(u.state, u.since)); if (u.since) li.dataset.tip = `${Labels[u.state]}${full(u.since)}`; return li; })
                    : [(() => { const li = el('li'); li.append(el('span', 'muted', now?.last ? `Zuletzt angemeldet: ${now.last}` : 'Niemand')); if (now?.kind) li.append(badge(now.kind, now.since)); return li; })()]));
            }
            window.bastionSessions.now = now;
            document.dispatchEvent(new CustomEvent('bastion:sessions', { detail: now }));
        }
        async function load() {
            if (document.hidden) return;
            try {
                const r = await fetch(`/api/devices/${chip.dataset.sessDevice}/sessions`, { headers: { Accept: 'application/json' }, cache: 'no-store' });
                if (!r.ok) return;
                now = await r.json(); draw();
                // Unter Linux kann eine grafische Oberfläche später dazukommen oder wieder verschwinden.
                document.querySelectorAll('[data-needs-desktop]').forEach(f => { f.hidden = !now.desktop; });
            } catch { }
        }
        draw();
        setInterval(load, 10000);
        document.addEventListener('visibilitychange', load);
    }
    window.bastionSessions = { Labels, Order, since, text, names, tip, badge, cell, line, now: null };
    const start = () => { scan(document); document.querySelectorAll('[data-sess-device]').forEach(head); };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
