// Leiste rechts mit allen Angaben eines Eintrags (ab 0.70.3), im Activity Feed, unter „Zeiten“ und im gleichnamigen Reiter am Gerät.
//   bastionEntry({ title, time, badges: [Element], facts: [[Name, Wert, Adresse]], changes: [{ name, before, after }], details, error, links: [{ href, text }], run, closed })
//   run = Ausführung eines KI-Befehls, ihre Ausgabe steht mit in der Leiste (ab 0.96.0)
(() => {
    'use strict';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k)); return e; };
    const anchor = (href, text, cls = '') => { const a = el('a', cls, text); a.href = href; return a; };
    // Einträge aus älteren Versionen haben nur Text wie „Zeitzone: UTC → Europe/Berlin“. Das geht nur auf, wenn wirklich jeder Teil so aussieht.
    function parse(text) {
        const parts = (text || '').split(/; |, (?=[^,;:→]{1,60}: [^→]* → )/).map(p => /^(?:([^:→]{1,60}): )?([^→]*) → ([^→]*)$/.exec(p));
        return parts.every(Boolean) ? parts.map(m => ({ name: m[1] || 'Wert', before: m[2], after: m[3] })) : [];
    }
    window.bastionEntry = ({ title, time, badges = [], facts, changes = [], details, error, links = [], run, closed }) => {
        facts = facts.filter(f => f[1] && f[1] !== '—' && f[1] !== '–');
        if (!changes.length && (changes = parse(details)).length) details = '';
        if (changes.some(c => c.after?.length > 20 && details?.includes(c.after))) details = '';
        const d = el('dialog', 'vuln-drawer audit-drawer'), close = el('button', 'icon-button', '✕'), copy = el('button', 'button secondary', 'Kopieren');
        close.type = copy.type = 'button'; close.setAttribute('aria-label', 'Schließen'); close.addEventListener('click', () => d.close());
        const value = v => v || '–';
        copy.addEventListener('click', async () => {
            const lines = [`${title}, ${time}`, ...facts.map(f => `${f[0]}: ${f[1]}`), ...changes.map(c => `${c.name}: ${value(c.before)} → ${value(c.after)}`), details && `Einzelheiten: ${details}`, error && `Fehler: ${error}`].filter(Boolean);
            try { await navigator.clipboard.writeText(lines.join('\n')); window.bastionToast('Kopiert.', 'ok'); } catch { window.bastionToast('Kopieren hat nicht geklappt.', 'error'); }
        });
        const list = changes.length && el('dl', 'audit-changes', ...changes.flatMap(c => [el('dt', '', c.name),
            el('dd', '', el('span', 'was', el('small', '', 'Vorher'), value(c.before)), el('span', 'now', el('small', '', 'Nachher'), value(c.after)))]));
        const box = run && window.bastionCommand && el('div', 'ac-result', el('p', 'muted', 'Wird geladen …'));
        d.append(el('header', '', el('div', '', el('strong', '', title), el('div', 'muted fine', time)), close),
            el('div', 'audit-more', el('div', 'audit-tags', ...badges), el('dl', 'audit-facts', ...facts.flatMap(([k, v, href]) => [el('dt', '', k), el('dd', '', href ? anchor(href, v) : v)])),
                list && el('h3', '', 'Was sich geändert hat'), list, details && el('h3', '', 'Einzelheiten'), details && el('p', '', details), error && el('h3', '', 'Fehler'), error && el('pre', 'audit-err', error), box && el('h3', '', 'Ausgabe'), box,
                el('div', 'audit-acts', ...links.filter(l => l?.href).map(l => anchor(l.href, l.text, 'button secondary')), copy)));
        d.dataset.noDraft = '';
        d.addEventListener('close', () => { d.remove(); closed?.(); });
        document.body.append(d); d.showModal();
        if (box) window.bastionCommand.output(run, box);
    };
})();
