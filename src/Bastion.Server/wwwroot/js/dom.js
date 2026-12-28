// Bastion RMM – kleine Helfer für Seiten, die ihren Inhalt selbst zeichnen (ab 0.71.0).
(() => {
    'use strict';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k !== null && k !== undefined && k !== false)); return e; };
    const icon = d => { const x = document.createElement('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    const button = (text, cls, click) => { const b = el('button', 'button ' + (cls || ''), text); b.type = 'button'; b.addEventListener('click', () => click?.(b)); return b; };
    const iconButton = (d, tip, click, cls = '') => { const b = el('button', 'icon-button ' + cls, icon(d)); b.type = 'button'; b.dataset.tip = tip; b.setAttribute('aria-label', tip); b.addEventListener('click', e => { e.stopPropagation(); click(b); }); return b; };
    const token = () => document.getElementById('table-layouts')?.dataset.token ?? document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const Copy = 'M9 9h11v11H9zM5 15H4V4h11v1', Close = 'M6 6l12 12M18 6L6 18';

    async function call(url, values) {
        let r;
        try {
            r = await fetch(url, values === undefined ? { headers: { Accept: 'application/json' }, cache: 'no-store' }
                : { method: 'POST', headers: { RequestVerificationToken: token() }, body: new URLSearchParams(Object.entries(values).filter(([, v]) => v !== null && v !== undefined)) });
        } catch { throw new Error('Der Server ist nicht erreichbar.'); }
        // Die Seite war zu lange offen: Dazu schickt der Server einen Satz mit.
        const said = r.status === 400 ? (await r.json().catch(() => null))?.message : null;
        if (!r.ok || r.redirected) throw new Error(said || (r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`));
        return r.json();
    }
    async function copy(text, done = 'Kopiert.') {
        if (!navigator.clipboard) { window.bastionToast('Kopieren geht nur über HTTPS.', 'error'); return; }
        try { await navigator.clipboard.writeText(text); window.bastionToast(done, 'ok'); } catch { window.bastionToast('Kopieren hat nicht geklappt.', 'error'); }
    }
    /** Beschriftetes Feld, hint steht klein darunter. */
    const field = (label, input, hint) => el('label', 'field', el('span', null, label), input, hint && el('small', 'muted', hint));
    const check = (text, on, change, hint) => {
        const i = el('input'), l = el('label', 'check', i, el('span', null, text, hint && el('small', 'muted block', hint)));
        i.type = 'checkbox'; i.checked = !!on; if (change) i.addEventListener('change', () => change(i.checked));
        l.input = i; return l;
    };
    const input = (value = '', o = {}) => { const i = el(o.lines ? 'textarea' : 'input', o.mono ? 'mono' : null); if (!o.lines) i.type = o.type || 'text'; else i.rows = o.lines; i.value = value ?? ''; i.spellcheck = false; i.autocomplete = 'off'; if (o.max) i.maxLength = o.max; if (o.placeholder) i.placeholder = o.placeholder; if (o.label) i.setAttribute('aria-label', o.label); return i; };
    const select = (options, value) => { const s = el('select', 'select'); s.append(...options.map(([v, t]) => new Option(t, v))); if (value !== undefined) s.value = value; return s; };

    // Umlaute zählen wie der Buchstabe ohne Punkte und wie ausgeschrieben, genau wie in SearchWords.Finds.
    const plain = s => s.replace(/ä/g, 'a').replace(/ö/g, 'o').replace(/ü/g, 'u').replace(/ß/g, 'ss'), long = s => s.replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue').replace(/ß/g, 'ss');
    /** Kommt jedes Wort der Suche irgendwo im Text vor? */
    const finds = (text, query) => { const t = text.toLowerCase(), words = query.toLowerCase().split(/\s+/).filter(Boolean); return words.every(w => plain(t).includes(plain(w)) || long(t).includes(long(w))); };
    /**
     * Suchfeld über einer Liste von Vorlagen (ab 0.97.1). list enthält je Vorlage ein Element, text(element) liefert, worin gesucht wird.
     * Bei Vorlagen zum Anklicken mit einem Punkt davor ist immer eine zu sehen, die gewählt ist: Fällt die gewählte weg, gilt der erste Treffer.
     * Liefert { box, clear() }. change() läuft nach jeder Suche.
     */
    function finder(list, { text = e => e.textContent, change } = {}) {
        const q = input('', { type: 'search', placeholder: 'Vorlage suchen …', label: 'Vorlage suchen' }), box = el('label', 'tokens-search tpl-find', icon('M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.5-3.5'), q);
        const items = [...list.children], none = el('p', 'muted tpl-none', 'Keine Vorlage passt zur Suche.'), radio = e => e.querySelector('input[type=radio]');
        box.dataset.noDraft = box.dataset.noDirty = ''; none.hidden = true; list.append(none);
        function draw() {
            // Das Fenster soll beim Tippen nicht springen.
            if (!q.value.trim()) list.style.minHeight = ''; else if (!list.style.minHeight) list.style.minHeight = list.offsetHeight + 'px';
            for (const e of items) e.hidden = !finds(text(e), q.value);
            const hits = items.filter(e => !e.hidden), first = hits.length && radio(hits[0]);
            none.hidden = hits.length > 0;
            if (first && !hits.some(e => radio(e).checked)) { first.checked = true; first.dispatchEvent(new Event('change', { bubbles: true })); }
            if (items.some(radio)) { const ok = list.closest('form')?.querySelector('[type=submit]'); if (ok) ok.disabled = !hits.length; }
            change?.();
        }
        q.addEventListener('input', draw);
        q.addEventListener('keydown', e => {
            // Enter soll nicht gleich das Formular abschicken, Esc erst die Suche leeren und dann das Fenster schließen.
            if (e.key === 'Enter') e.preventDefault();
            else if (e.key === 'Escape' && q.value) { e.preventDefault(); e.stopPropagation(); clear(); }
        });
        const clear = () => { q.value = ''; draw(); };
        return { box, clear };
    }
    document.addEventListener('DOMContentLoaded', () => { for (const list of document.querySelectorAll('[data-tpl-find]')) { const f = finder(list); list.before(f.box); list.closest('form')?.addEventListener('reset', () => setTimeout(f.clear)); } });

    window.bastionDom = { el, icon, button, iconButton, call, copy, field, check, input, select, token, finds, finder };

    /** Leeres Fenster mit „Abbrechen“ und einem Knopf rechts, dessen Text und Klick die Seite setzt. */
    window.bastionDialog = (title, cls = '') => {
        const d = el('dialog', 'modal ' + cls), form = el('form', 'modal-body'), content = el('div', 'vuln-form'), head = el('h2', null, title);
        const cancel = button('Abbrechen', 'secondary', () => d.close()), ok = button('', '', null), actions = el('div', 'modal-actions', cancel, ok);
        form.append(el('div', 'modal-head', head), content, actions);
        form.addEventListener('submit', e => e.preventDefault());
        d.append(form);
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal();
        return { d, content, actions, cancel, ok, head };
    };

    /**
     * Einzelheiten zu einer Zeile, je nach „Mein Konto“ in der Mitte oder rechts. Jede Angabe lässt sich kopieren.
     * blocks = [{ title, facts: [{ name, value, mono, badge }] }], badge = Farbe (ok, warn, bad, info). long = viele Zeilen über die ganze Breite, z. B. ein Protokoll.
     * device = { id, name, place } zeigt oben, zu welchem Gerät es gehört. actions = [{ label, run, danger }] stehen unten links.
     */
    window.bastionDetails = (title, blocks, { device, actions = [], under } = {}) => {
        const right = document.body.dataset.details === 'right';
        // Angaben vom Gerät stehen im Inventar auf Deutsch.
        blocks = blocks.map(b => ({ title: bastionSay(b.title), facts: b.facts.map(f => ({ ...f, name: bastionSay(f.name), value: f.mono ? f.value : bastionSay(f.value) })) }));
        const box = el('dialog', right ? 'vuln-drawer inf-info' : 'modal wide inf-info'), inner = right ? box : el('div', 'modal-body'), below = el('small', 'muted'), foot = el(right ? 'footer' : 'div', right ? '' : 'modal-actions');
        const names = el('div', null, el('h2', null, title), below), top = el(right ? 'header' : 'div', right ? '' : 'modal-head', names, iconButton(Close, 'Schließen', () => box.close()));
        if (device) { const a = el('a', 'plain', device.name); a.href = `/devices/${device.id}`; below.append(a, ' · ' + device.place); } else if (under) below.append(under); else below.remove();
        const holder = el('div', 'inf-info-blocks');
        for (const b of blocks) {
            const list = el('dl', 'inf-info-facts');
            for (const f of b.facts) list.append(Object.assign(el('dt', null, f.name), { hidden: !!f.long }), el('dd', f.long ? 'long' : null, f.badge ? el('span', 'badge ' + f.badge, f.value) : el('span', f.mono ? 'mono' : null, f.value), iconButton(Copy, `${f.name} kopieren`, () => copy(f.value, `${f.name} kopiert.`), 'small')));
            holder.append(el('section', null, b.title && el('h3', null, b.title), list));
        }
        if (!blocks.some(b => b.facts.length)) holder.replaceChildren(el('p', 'muted', 'Dazu hat das Gerät nichts weiter gemeldet.'));
        const text = [device ? `${title} (${device.name})` : title, ...blocks.flatMap(b => ['', ...(b.title ? [b.title] : []), ...b.facts.map(f => `${f.name}: ${f.value.replace(/\n/g, ', ')}`)])].join('\n');
        // Zuerst geht dieses Fenster zu, sonst liegt das nächste darüber und zeigt darunter einen alten Stand.
        const own = actions.map(a => button(a.label, 'secondary' + (a.danger ? ' danger-text' : ''), () => { box.close(); a.run(); }));
        foot.append(...own, el('span', 'remote-spacer'), button('Alles kopieren', 'secondary', () => copy(text)), button('Schließen', 'secondary', () => box.close()));
        inner.append(top, holder, foot); if (!right) box.append(inner); box.dataset.noDraft = '';
        if (right) box.prepend(window.bastionGrip(box, { standard: 560, width: document.body.dataset.detailsWidth, keep(w) {
            document.body.dataset.detailsWidth = w || 0;
            fetch('/api/me/details-width', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token() }, body: JSON.stringify({ width: w || 0 }) }).catch(() => { });
        } }));
        box.addEventListener('close', () => box.remove());
        document.body.append(box); box.showModal(); document.activeElement?.blur();
        return box;
    };
})();
