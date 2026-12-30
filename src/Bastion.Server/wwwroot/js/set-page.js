// Einstellungen, gemeinsamer Aufbau (ab 0.97.2): Reiter ohne Neuladen, „Erweitert“, Rückkehr zum Standard und eine Speicherleiste je Seite.
// Reiter:       <nav class="tabs" data-set-tabs><a href="?tab=x" data-tab="x">, dazu <div data-panel="x"> (mehrere mit Leerzeichen).
// Abhängig:     data-on="name" (Schalter an) oder data-on="name=wert|wert".
// Nur gespeichert: data-when-saved am Knopf, er ist gesperrt, solange Änderungen offen sind („off“ = immer).
// Standard:     data-standard="10" am Feld, bei Schaltern 1 oder 0. data-standard-name ersetzt den gezeigten Wert.
// Speichern:    jedes form[data-draft], außer mit data-own-save. form.bastionAsk = async () => true|false fragt vorher nach.
// Ohne Formular: (window.bastionSaves ||= []).push({ count, save, discard }), nach Änderungen das Ereignis „bastion:dirty“ am Dokument.
(() => {
    'use strict';
    const main = document.querySelector('.admin-main');
    if (!main) return;
    const make = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };

    // ---- Reiter ----
    const nav = main.querySelector('[data-set-tabs]'), links = nav ? [...nav.querySelectorAll('[data-tab]')] : [];
    const within = (e, key) => e.dataset.panel.split(' ').includes(key);
    function show(key) {
        const link = links.find(a => a.dataset.tab === key);
        if (!link) return;
        links.forEach(a => { a.classList.toggle('active', a === link); if (a === link) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); });
        main.querySelectorAll('[data-panel]').forEach(p => { p.hidden = !within(p, key); });
        history.replaceState(history.state, '', link.href);
        link.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        dispatchEvent(new Event('resize'));
    }
    links.forEach(a => a.addEventListener('click', e => {
        if (e.button || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
        e.preventDefault(); show(a.dataset.tab);
    }));
    /** Nach neu geladenem Inhalt: nur den offenen Reiter zeigen. */
    window.bastionPanels = () => { const open = links.find(a => a.classList.contains('active'))?.dataset.tab; if (open) main.querySelectorAll('[data-panel]').forEach(p => { p.hidden = !within(p, open); }); };
    document.addEventListener('bastion:fresh', () => window.bastionPanels());
    /** Reiter und zugeklappte Bereiche öffnen, bis man die Stelle sieht. */
    window.bastionReveal = e => {
        const panel = e.closest('[data-panel][hidden]');
        if (panel) show(links.map(a => a.dataset.tab).find(k => within(panel, k)));
        for (let d = e.closest('details'); d; d = d.parentElement.closest('details')) d.open = true;
    };
    function jump() {
        const id = location.hash.slice(1), spot = id && !id.includes('=') && document.getElementById(id);
        if (spot && main.contains(spot)) { window.bastionReveal(spot); spot.scrollIntoView({ block: 'start' }); }
    }
    addEventListener('hashchange', jump);
    // Nach einem Knopf wie „Sperren“ leitet der Server auf die Seite ohne Reiter zurück. Dann geht es dort weiter, wo man war.
    const Tab = `bastion-tab:${location.pathname}`;
    /** Vor form.submit() aufrufen, dabei gibt es kein Ereignis. */
    window.bastionKeepTab = () => { const open = links.findIndex(a => a.classList.contains('active')); if (open > 0) try { sessionStorage.setItem(Tab, links[open].dataset.tab); } catch { } };
    document.addEventListener('submit', e => { if (!e.defaultPrevented) window.bastionKeepTab(); });
    try {
        const last = sessionStorage.getItem(Tab);
        sessionStorage.removeItem(Tab);
        if (last && !location.hash && !new URLSearchParams(location.search).has('tab')) show(last);
    } catch { }

    // ---- „Erweitert“: was darin steckt ----
    for (const adv of main.querySelectorAll('.set-adv:not([data-plain])')) {
        const heads = [...adv.querySelectorAll('.set-sec > header h2, .set-sec > header h3')], from = heads.length ? heads : [...adv.querySelectorAll('.limit-row > span:first-child > strong, .ui-switch > span:first-child > strong')];
        const names = from.map(e => e.textContent.trim()).filter(Boolean), summary = adv.querySelector('summary');
        summary.append(make('em', '', names.length), make('span', '', names.join(', ')));
    }

    // ---- Felder, die nur zu einer Auswahl gehören ----
    const dependents = [...main.querySelectorAll('[data-on]')];
    function depend() {
        for (const e of dependents) {
            const [name, wanted] = e.dataset.on.split('='), f = e.closest('form')?.elements.namedItem(name);
            if (!f) continue;
            const value = f.type === 'checkbox' ? (f.checked ? '1' : '') : f.value;
            const off = wanted === undefined ? !value : !wanted.split('|').includes(value);
            if (e.hidden !== off) e.hidden = off;
        }
    }

    // ---- Standard ----
    const Undo = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 9h10a5 5 0 0 1 0 10H9M4 9l4-4M4 9l4 4" /></svg>';
    const standards = [];
    for (const f of main.querySelectorAll('[data-standard]')) {
        const row = f.closest('.limit-row, .ui-switch'), wanted = f.dataset.standard, check = f.type === 'checkbox';
        if (!row || f.closest('dialog')) continue;
        const b = window.bastionLabelButton('set-std');
        b.hidden = true;
        b.addEventListener('click', e => {
            e.preventDefault();
            if (check) f.checked = wanted === '1'; else if (f.bastionSet) f.bastionSet(wanted); else f.value = wanted;
            f.dispatchEvent(new Event('input', { bubbles: true })); f.dispatchEvent(new Event('change', { bubbles: true }));
            f.focus({ preventScroll: true });
        });
        row.firstElementChild.after(b);
        standards.push(() => {
            const differs = !f.disabled && (check ? (f.checked ? '1' : '0') : f.value) !== wanted;
            if (b.hidden !== !differs) b.hidden = !differs;
            if (!differs || b.dataset.ready) return;
            b.dataset.ready = '1';
            const name = f.dataset.standardName ?? (check ? (wanted === '1' ? 'An' : 'Aus') : f.bastionText?.(wanted) ?? [...f.options ?? []].find(o => o.value === wanted)?.text ?? wanted);
            b.textContent = `Standard: ${name}`;
            b.dataset.tip = 'Auf den Standard zurücksetzen';
            b.insertAdjacentHTML('beforeend', Undo);
        });
    }

    // ---- Speicherleiste ----
    const forms = [...main.querySelectorAll('form[data-draft]')].filter(f => !f.closest('dialog') && !('ownSave' in f.dataset));
    const others = window.bastionSaves ||= [], before = new Map(), Flash = 'bastion-saved';
    // Gespeichert wird nur noch unten, auch wo ein gemeinsamer Baustein seinen Knopf mitbringt.
    for (const b of forms.flatMap(f => [...f.elements])) if (b.type === 'submit' && !b.hasAttribute('formaction')) { b.hidden = true; const row = b.closest('.form-actions'); if (row && ![...row.children].some(c => !c.hidden)) row.hidden = true; }
    const fields = form => [...form.elements].filter(e => e.name && e.name !== '__RequestVerificationToken' && !['submit', 'button', 'image', 'fieldset', 'output'].includes(e.type));
    const value = e => e.type === 'checkbox' || e.type === 'radio' ? e.checked : e.type === 'file' ? [...e.files].map(x => `${x.name}:${x.size}:${x.lastModified}`).join() : e.value;
    const snapshot = form => new Map(fields(form).map(e => [e, value(e)]));
    const rowOf = e => e.closest('.limit-row, .ui-switch, .ui-area, .field, [data-row], tr, .set-sec > header') || e.closest('.set-sec') || e;
    /** Geänderte Zeilen eines Formulars. */
    function changes(form) {
        const old = before.get(form), now = fields(form), rows = new Set();
        if (!old) return rows;
        for (const e of now) if (!old.has(e) || old.get(e) !== value(e)) rows.add(rowOf(e));
        const gone = [...old.keys()].filter(e => e.form !== form);
        if (gone.length) rows.add(form);
        // Nur die Reihenfolge ist anders.
        if (!rows.size) { const first = [...old.keys()].findIndex((e, i) => now[i] !== e); if (first >= 0) rows.add(rowOf(now[first])); }
        return rows;
    }

    const bar = make('div', 'set-bar'), text = make('span'), drop = make('button', 'button secondary', 'Verwerfen'), save = make('button', 'button', 'Speichern');
    bar.hidden = true; bar.setAttribute('role', 'region'); bar.setAttribute('aria-label', 'Nicht gespeicherte Änderungen');
    text.setAttribute('role', 'status'); drop.type = save.type = 'button';
    bar.append(text, drop, save); main.append(bar);
    const place = () => { const r = main.getBoundingClientRect(); bar.style.left = `${r.left}px`; bar.style.width = `${r.width}px`; };
    new ResizeObserver(place).observe(main); addEventListener('resize', place); place();

    let marked = new Set(), shown = -1, busy = false;
    function refresh() {
        depend(); standards.forEach(f => f());
        const rows = new Set(forms.flatMap(f => [...changes(f)]));
        for (const r of marked) if (!rows.has(r)) r.classList.remove('chg');
        for (const r of rows) if (!marked.has(r)) r.classList.add('chg');
        marked = rows;
        const n = rows.size + others.reduce((sum, o) => sum + o.count(), 0);
        if (n === shown) return;
        shown = n;
        // „Testen“ prüft, was gespeichert ist.
        main.querySelectorAll('[data-when-saved]').forEach(b => { b.disabled = n > 0 || b.dataset.whenSaved === 'off'; b.title = n > 0 ? 'Erst speichern' : b.dataset.whenSaved === 'off' ? 'Erst ausfüllen und speichern' : ''; });
        bar.hidden = !n; main.classList.toggle('has-bar', n > 0);
        // Am Handy steht nur die Zahl da, damit alles in eine Zeile passt.
        text.replaceChildren(Object.assign(make('b'), { innerHTML: n === 1 ? '1 Änderung<u> noch nicht gespeichert</u>' : `${n} Änderungen<u> noch nicht gespeichert</u>` }));
    }
    let planned = 0;
    const plan = () => { planned ||= requestAnimationFrame(() => { planned = 0; refresh(); }); };
    for (const type of ['input', 'change', 'reset', 'bastion:restored']) main.addEventListener(type, () => { depend(); setTimeout(plan); });
    main.addEventListener('click', () => setTimeout(plan));
    document.addEventListener('bastion:dirty', plan);

    async function send(form) {
        const r = await fetch(form.getAttribute('action') || location.href, { method: 'POST', body: new FormData(form), headers: { Accept: 'text/html' } });
        if (/^\/login/.test(new URL(r.url).pathname)) throw new Error('Du bist nicht mehr angemeldet. Lade die Seite neu und melde dich an.');
        if (new URL(r.url).pathname === '/expired') throw new Error('Die Seite war nicht mehr aktuell, deshalb hat Bastion nichts geändert. Lade sie neu und versuch es noch einmal.');
        if (r.headers.get('content-type')?.includes('json')) { const a = await r.json(); return { ok: !!a.ok, text: a.message || `Fehler ${r.status}`, kind: a.ok ? 'ok' : 'info' }; }
        if (!r.ok) throw new Error(r.status === 403 ? window.bastionDenied() : r.status === 400 ? 'Der Server hat die Angaben nicht angenommen. Lade die Seite neu und versuch es noch einmal.' : `Fehler ${r.status}`);
        const page = new DOMParser().parseFromString(await r.text(), 'text/html');
        const wrong = page.querySelector('[data-toast="error"]') || [...page.querySelectorAll('.admin-main .error:not([hidden])')].find(e => e.textContent.trim() && !e.closest('dialog'));
        if (wrong) return { ok: false, text: wrong.textContent.trim(), kind: 'error' };
        const note = page.querySelector('[data-toast]');
        return { ok: true, text: note?.textContent.trim() || 'Gespeichert.', kind: note?.dataset.toast || 'ok' };
    }
    function reload() {
        const url = new URL(location.href);
        url.hash = ''; url.searchParams.delete('handler');
        location.replace(url.href.replace(/#$/, ''));
    }
    async function saveAll() {
        if (busy) return;
        const dirty = forms.filter(f => changes(f).size);
        for (const f of dirty) {
            // Was gerade nicht gilt, darf unvollständig sein.
            const bad = [...f.elements].find(e => e.willValidate && !e.closest('[hidden]:not([data-panel])') && !e.checkValidity());
            if (bad) { window.bastionReveal(bad); bad.reportValidity(); return; }
        }
        busy = true; save.disabled = drop.disabled = true;
        const notes = [];
        let whole = true;
        try {
            for (const f of dirty) {
                if (f.bastionAsk && !await f.bastionAsk()) { whole = false; continue; }
                const r = await send(f);
                if (!r.ok) { window.bastionReveal(f); window.bastionToast(r.text, r.kind, 8000); whole = false; continue; }
                before.set(f, snapshot(f)); f.bastionDone?.(); notes.push(r);
            }
            for (const o of others) if (o.count()) { const r = await o.save(); if (r?.ok) notes.push(r); else whole = false; }
        } catch (x) { window.bastionToast(x instanceof TypeError ? 'Der Server ist nicht erreichbar.' : x.message, 'error', 8000); whole = false; }
        busy = false; save.disabled = drop.disabled = false;
        // Hinweise wie „Gilt ab der nächsten Anmeldung“ sollen auch bei mehreren Bereichen zu lesen sein.
        const seen = new Map(notes.filter(n => n.text).map(n => [n.text, n]));
        if (whole) {
            try { sessionStorage.setItem(Flash, JSON.stringify([...seen.values()].slice(0, 4))); } catch { }
            reload();
        } else { seen.forEach(n => window.bastionToast(n.text, n.kind)); shown = -1; refresh(); }
    }
    save.addEventListener('click', saveAll);
    drop.addEventListener('click', async () => {
        if (!await window.bastionConfirm('Änderungen verwerfen? Sie sind noch nicht gespeichert.', { ok: 'Verwerfen', cancel: 'Weiter bearbeiten', danger: true })) return;
        forms.forEach(f => f.bastionDone?.()); others.forEach(o => o.discard());
        reload();
    });
    // Enter in einem Feld speichert wie der Knopf. Knöpfe mit eigenem Ziel, etwa „Testen“, gehen ihren Weg.
    document.addEventListener('submit', e => {
        if (!forms.includes(e.target) || e.submitter?.hasAttribute('formaction')) return;
        e.preventDefault(); e.stopImmediatePropagation(); saveAll();
    }, true);
    main.addEventListener('keydown', e => {
        if (e.key !== 'Enter' || e.defaultPrevented || !(e.target instanceof HTMLInputElement) || ['checkbox', 'radio', 'button', 'submit', 'file', 'search'].includes(e.target.type) || !forms.includes(e.target.form)) return;
        e.preventDefault(); e.target.dispatchEvent(new Event('change', { bubbles: true })); saveAll();
    });

    document.addEventListener('DOMContentLoaded', () => {
        forms.forEach(f => before.set(f, snapshot(f)));
        refresh();
        if (location.hash) jump();
        try {
            const notes = JSON.parse(sessionStorage.getItem(Flash));
            sessionStorage.removeItem(Flash);
            notes?.forEach(n => window.bastionToast(n.text, n.kind));
        } catch { }
    });
})();
