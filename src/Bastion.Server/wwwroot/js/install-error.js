// Fenster „Ursache und Protokoll“ zu einer fehlgeschlagenen Installation, Aktualisierung oder Deinstallation (ab 0.76.1), überall gleich.
//   bastionInstallError.open({ id })                      ein Fall von der Seite „Installationsfehler“
//   bastionInstallError.open({ agent, job | key, wait })  nach Auftrag oder Paket. Mit wait wartet es, bis der Agent das Protokoll nachgereicht hat
//   bastionInstallError.button({ … })                     Knopf dafür
//   load({ … }) holt nur die Angaben, logView(text) zeichnet ein Protokoll. Für Seiten mit eigenem Fenster (ab 0.99.0)
(() => {
    'use strict';
    const { el, icon, button, iconButton, copy } = window.bastionDom;
    const Action = { install: 'Installation', upgrade: 'Update', uninstall: 'Deinstallation', reinstall: 'Neuinstallation' };
    const Path = { bad: 'M12 8v5M12 16.5h.01M12 3l9.5 17h-19z', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', load: 'M12 3v12M7 11l5 5 5-5M5 20h14', close: 'M6 6l12 12M18 6L6 18' };
    const Bad = /\b(?:error|fehler|failed|fehlgeschlagen|fatal) ?(?:\d+)?\b|Return value 3\b|Rückgabewert 3\b|^E: |^\[fehler\]/i, Fine = /\b(?:0|no|keine) (?:errors?|fehler)\b|SetupLogging|ErrorDialog|Property\(/i;
    const when = at => new Date(at).toLocaleString(bastionLang.dates, { dateStyle: 'medium', timeStyle: 'short' });
    const pause = ms => new Promise(done => setTimeout(done, ms));

    async function load(what) {
        const query = new URLSearchParams({ handler: 'Entry', ...Object.fromEntries(['id', 'agent', 'job', 'key'].filter(k => what[k]).map(k => [k, what[k]])) });
        // Der Agent schickt das Protokoll gleich nach dem Ergebnis.
        for (let n = 0; ; n++) {
            const r = await fetch('/install-errors?' + query, { headers: { Accept: 'application/json' }, cache: 'no-store' });
            if (r.ok && !r.redirected) return r.json();
            if (r.status !== 404) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
            if (!what.wait || n >= 6) return null;
            await pause(800);
        }
    }

    function logView(text) {
        const view = el('div', 'log-view ie-log'), lines = text.split('\n');
        view.tabIndex = 0; view.translate = false;
        let first = null;
        for (const line of lines) {
            const s = el('span', null, line + '\n');
            if (Bad.test(line) && !Fine.test(line)) s.className = 'bad';
            if (!first && /(?:Return value|Rückgabewert) 3\b/i.test(line)) first = s;
            view.append(s);
        }
        requestAnimationFrame(() => { view.scrollTop = first ? first.offsetTop - view.offsetTop - view.clientHeight / 2 : view.scrollHeight; });
        return view;
    }

    async function open(what) {
        let found;
        try { found = await load(what); } catch (e) { window.bastionToast(e.message, 'error'); return false; }
        if (!found) { window.bastionToast(what.message || 'Zu diesem Fehler hat der Agent kein Protokoll geschickt.', 'error', 7000); return false; }
        const e = found.entry, box = el('dialog', 'modal ie-modal'), close = () => box.close();
        const link = el('a', 'plain', e.device); link.href = '/devices/' + e.agent;
        const place = [e.customer, e.site].filter(Boolean).join(' · ');
        const code = e.inner ? `${e.inner} (${e.sourceName}: ${e.code})` : e.code;
        const facts = el('dl', 'ie-facts', ...[['Aktion', Action[e.action]], ['Über', e.sourceName + (e.asUser ? ', als angemeldeter Benutzer' : '')], ['Version', e.version], ['Zeitpunkt', when(e.at)], ['Code', code], ['Behoben', e.fixed && when(e.fixed)]]
            .filter(([, v]) => v).flatMap(([k, v]) => [el('dt', null, k), el('dd', k === 'Code' || k === 'Version' ? 'mono' : null, v)]));
        const cause = el('div', 'ie-cause' + (e.causeKey === 'unknown' ? ' open' : ''), icon(Path.bad), el('div', null, el('strong', null, e.cause), e.advice && el('p', null, e.advice),
            e.detail && el('p', 'ie-quote mono', e.detail), e.message && e.message !== e.detail && el('p', 'muted fine', e.message)));
        const bar = el('div', 'ie-bar', el('strong', null, 'Protokoll'));
        if (found.output) {
            bar.append(button('Kopieren', 'secondary small', () => copy(found.output)));
            const file = el('a', 'button secondary small', 'Herunterladen'); file.href = `/install-errors?handler=Log&id=${e.id}`; file.setAttribute('download', '');
            bar.append(file);
        }
        const body = el('div', 'modal-body', el('div', 'modal-head', el('div', null, el('h2', null, e.title), el('small', 'muted', link, place ? ' · ' + place : '')), iconButton(Path.close, 'Schließen', close)),
            cause, facts, bar, found.output ? logView(found.output) : el('p', 'muted fine', 'Der Agent hat dazu keine Ausgabe bekommen.'),
            found.output && el('p', 'muted fine', 'Kennwörter und Lizenzschlüssel, die Bastion erkennt, sind ausgeblendet.'));
        const again = window.bastionReinstall;
        if (e.package && !e.fixed && again.may && again.can(e.package)) body.append(el('div', 'modal-actions', again.button([{ agent: e.agent, device: e.device, package: e.package, name: e.title }], { failed: true, from: 'errors', done: r => { if (r?.some(x => x.ok)) box.close(); } }, '')));
        box.append(body); document.body.append(box);
        box.addEventListener('close', () => box.remove());
        box.showModal();
        return true;
    }

    window.bastionInstallError = {
        open, Action, load, logView,
        button: (what, cls = 'secondary small') => button('Ursache und Protokoll', cls, async b => { b.disabled = true; await open(what); b.disabled = false; }),
    };
})();
