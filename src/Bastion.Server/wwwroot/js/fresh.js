// Seiten aktualisieren sich still im Hintergrund (ab 0.98.0), ohne Neuladen und ohne Flackern. Das ist der Takt für alle Seiten.
// Eigene Timer zum Nachladen haben nur noch laufende Aufträge und Ansichten, die live mitlaufen (Prozesse, Protokolle).
//
// Fertige Seiten vom Server: Der Baustein holt dieselbe Seite noch einmal und vergleicht sie mit dem, was der Server zuletzt geschickt hat, nicht mit dem, was gerade zu
// sehen ist. Nur was sich dabei geändert hat, kommt an seine Stelle. Was Skripte oder der Benutzer daran geändert haben (Filter, Sortierung, verschobene Spalten, Haken,
// aufgeklappte Zeilen, Eingaben, Scrollposition), bleibt deshalb von selbst stehen.
//   data-fresh="off"      dieser Bereich bleibt, wie er ist
//   data-fresh="keep"     einmalige Meldung: bleibt stehen, auch wenn der Server sie nicht noch einmal schickt
//   data-fresh="own"      irgendwo auf der Seite: Ihre Skripte holen sich alles selbst (every), geholt wird nur noch die Seitenleiste
//   data-fresh-key="…"    woran ein Eintrag wiederzuerkennen ist, falls er weder id noch Geräte-Id oder Ähnliches enthält
//   bastionFresh.each([bereich,] auswahl, fn)   fn läuft für jedes Element, auch für später dazugekommene. Nimmt jedes Skript, das Klicks an Zeilen oder Knöpfe hängt
//   bastionFresh.on(auswahl, fn)     fn läuft, wenn sich darin etwas geändert hat
//   bastionFresh.data(auswahl, fn)   dasselbe für eingebettetes JSON, fn bekommt die neuen Daten
//   bastionFresh.list(tbody, 'tr[data-id]', fn)   die Zeilen einer Liste als Array, das von selbst stimmt. fn läuft nach jeder Änderung
//   bastionFresh.apply(seite)        eine schon geholte Seite (Document) übernehmen, etwa die Antwort auf ein Formular
//   bastionFresh.now()               die Seite jetzt holen, etwa nach einer eigenen Änderung. soon() wartet, bis nichts mehr offen ist
// Listen aus JavaScript:
//   bastionFresh.every(laden, { seconds, busy, always })   ruft laden() im Takt auf. busy() = true verschiebt, bis es wieder passt. always: auch bei offenem Fenster
//   bastionFresh.same(name, daten)   true, wenn die Daten so sind wie beim letzten Mal. Dann muss niemand neu zeichnen
(() => {
    'use strict';
    const Roots = ['main.content', 'aside.sidebar'], Seconds = 15, Slowest = 120;

    // ---- Was der Server geschickt hat ----
    // Die Skripte einer Seite laufen, während der Browser sie noch liest. Kurz vor jedem Skript kommt der Beobachter dran und merkt sich, was seitdem dazugekommen ist.
    // Direkt nach dem Skript kommt er noch einmal dran: Was jetzt neu ist, stammt vom Skript und nicht vom Server.
    const inert = document.implementation.createHTMLDocument('');
    const oldOf = new WeakMap(), liveOf = new WeakMap(), foreign = new WeakSet(), base = new Map();
    const pair = (old, live) => { oldOf.set(live, old); liveOf.set(old, live); return old; };
    const leaf = e => e.nodeName === 'TEMPLATE' || e.nodeName === 'SCRIPT' || e.nodeName === 'STYLE' || e.nodeName === 'NOSCRIPT';
    let tail = null;
    function lastOf(node) { for (;;) { let c = node.lastChild; while (c && foreign.has(c)) c = c.previousSibling; if (!c || node.nodeName === 'SCRIPT') return node; node = c; } }
    function claim(node) { for (const c of node.childNodes) if (oldOf.has(c)) claim(c); else foreign.add(c); }
    function grow(live, old) {
        for (const c of live.childNodes) {
            if (foreign.has(c)) continue;
            let o = oldOf.get(c);
            if (!o) old.append(pair(inert.importNode(c, leaf(c)), c));
            // Einen langen Text liest der Browser in Stücken.
            else if (c === tail && c.nodeType === Node.TEXT_NODE) o.data = c.data;
            else if (c.nodeName === 'SCRIPT' && c.contains(tail)) o.textContent = c.textContent;
            if (c.nodeType === Node.ELEMENT_NODE && !leaf(c)) grow(c, oldOf.get(c));
        }
    }
    let runs = null;
    const live = () => [...base.values()].map(o => liveOf.get(o));
    function snapshot() {
        for (const sel of Roots) {
            const e = document.querySelector(sel);
            if (e && !base.has(sel)) base.set(sel, pair(inert.importNode(e, false), e));
        }
        if (!base.size) return;
        // Gelesen wird immer im hintersten Bereich.
        const last = live().reduce((a, b) => a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING ? b : a), now = lastOf(last);
        if (runs || now === tail) { live().forEach(claim); return; }
        for (const old of base.values()) grow(liveOf.get(old), old);
        tail = now;
        // Solange ein eingebundenes Skript lädt und läuft, liest der Browser nicht weiter.
        const s = now.nodeName === 'SCRIPT' ? now : document.scripts[document.scripts.length - 1];
        if (s?.src && !s.async && !s.defer && !ran.has(s)) runs = s;
    }
    const ran = new WeakSet(), watcher = new MutationObserver(() => {
        snapshot();
        // Hinter dem Inhalt der Seite kommen nur noch gemeinsame Skripte.
        if (document.querySelector('.scrim')) { watcher.disconnect(); tail = null; }
    });
    for (const type of ['load', 'error']) document.addEventListener(type, e => {
        if (e.target.nodeName !== 'SCRIPT') return;
        if (watcher.takeRecords().length && runs === e.target) live().forEach(claim);
        ran.add(e.target);
        if (runs === e.target) runs = null;
    }, true);
    watcher.observe(document, { childList: true, subtree: true, characterData: true });

    // ---- Unterschiede finden ----
    const Guid = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi;
    const blank = n => n.nodeType !== Node.ELEMENT_NODE && (n.nodeType !== Node.TEXT_NODE || !n.data.trim());
    const kids = e => [...e.childNodes].filter(n => !blank(n));
    const ids = text => [...new Set(text.match(Guid))].slice(0, 3).join();
    const firstText = e => { for (const c of e.children) { const t = c.textContent.trim(); if (t) return t.replace(/\s+/g, ' ').slice(0, 80); } return ''; };
    const keyOf = n => n.nodeType === Node.ELEMENT_NODE ? n.getAttribute('data-fresh-key') ?? n.id : '';
    /** Woran ein Element wiederzuerkennen ist. Bei Zeilen und Einträgen einer Liste zählt, wovon sie handeln, sonst nur die Art des Elements. */
    function nameOf(n) {
        if (n.nodeType !== Node.ELEMENT_NODE) return '#text';
        const key = keyOf(n);
        if (key) return `${n.nodeName}#${key}`;
        let name = n.nodeName;
        if (name === 'OPTION') return name + n.getAttribute('value');
        if (name === 'A') return name + (n.getAttribute('href') ?? '');
        if (name === 'INPUT') return `${name}${n.type}:${n.name}`;
        for (const a of n.attributes) if (a.name.startsWith('data-')) name += ' ' + a.name + (a.value.length < 80 && a.value.match(Guid) ? '=' + a.value : '');
        return name + '.' + (n.classList[0] ?? '');
    }
    const isItem = n => n.nodeName === 'LI' || n.nodeName === 'TR' && n.parentNode.nodeName === 'TBODY' || n.nodeType === Node.ELEMENT_NODE && n.hasAttribute('data-bulk-item');
    function names(a, b) {
        const out = [a, b].map(list => list.map(n => isItem(n) && !n.id && !n.hasAttribute('data-fresh-key') ? `${n.nodeName}:${ids(n.outerHTML) || firstText(n)}` : nameOf(n)));
        // Mehrere Zeilen zum selben Gerät: Dann zählt auch, was vorne steht.
        const twice = new Set(out.flatMap(list => list.filter((x, i) => list.indexOf(x) !== i)));
        if (twice.size) [a, b].forEach((list, k) => list.forEach((n, i) => { if (twice.has(out[k][i]) && isItem(n)) out[k][i] += '|' + firstText(n); }));
        return out;
    }
    /** Paare aus zwei Listen in gleicher Reihenfolge. Unverändertes geht vor, damit beim Einfügen in der Mitte nicht alles dahinter als geändert gilt. */
    function align(a, b, an, bn) {
        const to = new Array(b.length).fill(-1), equal = (i, j) => an[i] === bn[j] && a[i].isEqualNode(b[j]);
        let from = 0, ae = a.length, be = b.length;
        while (from < ae && from < be && equal(from, from)) { to[from] = from; from++; }
        while (ae > from && be > from && equal(ae - 1, be - 1)) to[--be] = --ae;
        const h = ae - from, w = be - from;
        if (h && w && h * w <= 400000) {
            const best = new Uint32Array((h + 1) * (w + 1)), step = new Uint8Array(h * w);
            for (let i = h - 1; i >= 0; i--) for (let j = w - 1; j >= 0; j--) {
                const down = best[(i + 1) * (w + 1) + j], right = best[i * (w + 1) + j + 1];
                let top = Math.max(down, right), way = down >= right ? 1 : 2;
                if (an[from + i] === bn[from + j]) { const hit = best[(i + 1) * (w + 1) + j + 1] + (a[from + i].isEqualNode(b[from + j]) ? 1001 : 1000); if (hit > top) { top = hit; way = 3; } }
                best[i * (w + 1) + j] = top; step[i * w + j] = way;
            }
            for (let i = 0, j = 0; i < h && j < w;) { const way = step[i * w + j]; if (way === 3) to[from + j++] = from + i++; else if (way === 1) i++; else j++; }
        }
        // Was nur den Platz gewechselt hat, zieht um, statt neu zu entstehen.
        const free = new Map(), taken = new Set(to), moved = new Set();
        an.forEach((x, i) => { if (!taken.has(i)) free.set(x, free.has(x) ? -1 : i); });
        bn.forEach((x, j) => { const i = to[j] < 0 ? free.get(x) : undefined; if (i >= 0) { to[j] = i; free.delete(x); moved.add(j); } });
        return { to, moved };
    }

    // ---- Übernehmen ----
    let touched = new Set(), added = [];
    const keys = new WeakMap();
    const parentOf = live => live.nodeType === Node.ELEMENT_NODE ? live : live.parentElement;
    /** Formulare mit Entwurf oder Speicherleiste gehören dem, der sie ausfüllt. */
    const locked = f => !!f.closest('form[data-draft], [data-fresh="off"]') || !!f.form?.matches('[data-draft]');
    function attributes(old, next, live) {
        for (const name of new Set([...old.getAttributeNames(), ...next.getAttributeNames()])) {
            const was = old.getAttribute(name);
            let now = next.getAttribute(name);
            if (was === now) continue;
            if (now === '') now = keys.get(next)?.[name] ?? now;
            if (name === 'open' && (live.nodeName === 'DETAILS' || live.nodeName === 'DIALOG') || name === 'selected') continue;
            if (name === 'class') {
                const a = new Set(old.classList), b = new Set(next.classList);
                for (const c of a) if (!b.has(c)) live.classList.remove(c);
                for (const c of b) if (!a.has(c)) live.classList.add(c);
            } else if (live.nodeName === 'INPUT' && (name === 'value' || name === 'checked')) {
                if (locked(live)) continue;
                const free = name === 'checked' ? live.checked === (was !== null) : live.value === (was ?? '') && live !== document.activeElement;
                if (now === null) live.removeAttribute(name); else live.setAttribute(name, now);
                if (free) { if (name === 'checked') live.checked = now !== null; else if (live.type !== 'file') live.value = now ?? ''; }
            } else if (now === null) live.removeAttribute(name);
            else live.setAttribute(name, now);
            touched.add(live);
        }
    }
    function link(copy, next) {
        pair(next, copy);
        for (const [name, value] of Object.entries(keys.get(next) ?? {})) copy.setAttribute(name, value);
        if (leaf(next)) return;
        for (let c = copy.firstChild, n = next.firstChild; c && n; c = c.nextSibling, n = n.nextSibling) link(c, n);
    }
    function put(node, before, after, parent) {
        const up = x => { while (x && x.parentNode !== parent) x = x.parentNode; return x; };
        const a = up(before), b = up(after), more = parts(node);
        if (b && (!a || parent.nodeName === 'TBODY')) b.before(node); else if (a) [a, ...parts(a)].at(-1).after(node); else parent.append(node);
        node.after(...more);
    }
    /** Zeilen über die ganze Breite, die ein Skript unter eine Zeile gehängt hat (aufgeklappte Einzelheiten). Sie gehören zu ihr. */
    function parts(row) {
        const out = [];
        if (row.nodeName === 'TR' && row.isConnected) for (let r = row.nextElementSibling; r?.nodeName === 'TR' && r.cells.length === 1 && !oldOf.has(r); r = r.nextElementSibling) out.push(r);
        return out;
    }
    function children(old, next, live) {
        const a = kids(old), b = kids(next), [an, bn] = names(a, b), { to, moved } = align(a, b, an, bn);
        const used = new Set(to), lives = b.map((_, j) => to[j] < 0 ? null : liveOf.get(a[to[j]]));
        a.forEach((o, i) => {
            if (used.has(i)) return;
            const gone = liveOf.get(o);
            if (!gone?.isConnected || gone.nodeType === Node.ELEMENT_NODE && gone.matches('[data-fresh="keep"], [data-toast]')) return;
            touched.add(parentOf(gone.parentElement ?? live));
            for (const r of [...parts(gone), gone]) r.remove();
        });
        b.forEach((n, j) => {
            const o = a[to[j]];
            const before = lives.slice(0, j).findLast(x => x?.isConnected), after = lives.find((x, i) => i > j && !moved.has(i) && x?.isConnected);
            if (o) {
                if (moved.has(j) && lives[j].isConnected) { put(lives[j], before, after, live); touched.add(live); }
                patch(o, n);
                return;
            }
            // Eine einmalige Meldung hat hier nichts zu suchen, sie gehört zu einer anderen Seite.
            if (n.nodeType === Node.ELEMENT_NODE && n.matches('[data-toast]')) { n.remove(); return; }
            const copy = lives[j] = document.importNode(n, true), key = keyOf(n);
            link(copy, n);
            // Ein Skript hat denselben Eintrag schon eingesetzt, etwa gleich nach dem Anlegen.
            const twin = !key ? null : [...live.children].find(c => !oldOf.has(c) && keyOf(c) === key);
            put(copy, before, after, live);
            twin?.remove();
            touched.add(live);
            if (copy.nodeType === Node.ELEMENT_NODE) added.push(copy);
        });
    }
    /** Bringt das Element auf den neuen Stand. Danach gilt next als das, was der Server geschickt hat. */
    function patch(old, next) {
        const live = liveOf.get(old);
        if (old.isEqualNode(next) || next.nodeType === Node.ELEMENT_NODE && next.matches('[data-fresh="off"], [data-fresh="keep"]')) { next.replaceWith(old); return; }
        pair(next, live);
        if (next.nodeType !== Node.ELEMENT_NODE) {
            if (live.isConnected) { live.data = next.data; touched.add(live.parentElement); return; }
            // Ein Skript hat den Text neu gesetzt, dabei ist ein neuer Knoten entstanden.
            const box = old.parentNode && liveOf.get(old.parentNode);
            if (box?.isConnected && !box.firstElementChild && kids(next.parentNode).length === 1) { box.textContent = next.data; if (box.firstChild) pair(next, box.firstChild); touched.add(box); }
            return;
        }
        // Von einem Skript entfernt oder ersetzt: Das bleibt so.
        if (!live.isConnected) return;
        if (next.nodeName === 'SCRIPT') { if (next.type === 'application/json' && old.textContent !== next.textContent) { live.textContent = next.textContent; touched.add(live); } attributes(old, next, live); return; }
        if (leaf(next)) return;
        const free = next.nodeName === 'SELECT' && !locked(live) && live !== document.activeElement && live.value === old.value ? next.value : null;
        attributes(old, next, live);
        if (next.nodeName === 'TEXTAREA') { if (!locked(live) && live.value === old.value) { live.textContent = next.textContent; live.value = next.value; } return; }
        children(old, next, live);
        if (free !== null && live.value !== free) live.value = free;
    }

    // Diese Schlüssel sind bei jedem Aufruf andere, der alte gilt weiter.
    const plain = html => html.replace(/(name="__RequestVerificationToken" type="hidden" value=")[^"]*|(\bdata-token=")[^"]*/g, '$1$2');
    // Ein neu eingesetztes Formular braucht seinen trotzdem, sonst lehnt der Server es ab. Deshalb merkt sich keys, was dort stand.
    function clean(root) {
        const empty = (e, name) => { const was = e.getAttribute(name); if (was) keys.set(e, { ...keys.get(e), [name]: was }); e.setAttribute(name, ''); };
        for (const i of root.querySelectorAll('input[name="__RequestVerificationToken"]')) empty(i, 'value');
        for (const e of root.querySelectorAll('[data-token]')) empty(e, 'data-token');
        return root;
    }
    const listeners = [], binders = [];
    function run(what) { try { what(); } catch (e) { console.error(e); } }
    function apply(page, only, roots = Roots) {
        touched = new Set(); added = [];
        for (const sel of roots) {
            const next = page.querySelector(sel), old = base.get(sel);
            if (!next || !old) continue;
            clean(old); clean(next);
            if (only) {
                // Dieselben Angaben stehen manchmal auf mehreren Karten, dann gehören die Treffer der Reihe nach zusammen.
                const [here, there] = [old, next].map(r => [...r.querySelectorAll(only)]);
                for (const [i, o] of here.entries()) {
                    const n = there[i];
                    if (!n) break;
                    const spot = document.createComment(''); n.before(spot); patch(o, n); const now = spot.nextSibling; if (now !== o) o.replaceWith(now);
                }
                continue;
            }
            patch(old, next);
            if (!old.isEqualNode(next) || liveOf.has(next)) base.set(sel, next);
        }
        const [changed, fresh] = [touched, added];
        if (!changed.size) return false;
        for (const [sel, fn] of binders) for (const e of fresh) if (e.isConnected) for (const x of [...(e.matches(sel) ? [e] : []), ...e.querySelectorAll(sel)]) run(() => fn(x));
        for (const [sel, fn] of listeners) for (const e of document.querySelectorAll(sel)) if (changed.has(e) || [...changed].some(c => e.contains(c))) run(() => fn(e));
        document.dispatchEvent(new CustomEvent('bastion:fresh', { detail: { changed, added: fresh } }));
        // Ein Bereich, den es beim Öffnen der Seite noch nicht gab, bringt vielleicht ein eigenes Skript mit.
        for (const e of fresh) for (const s of e.matches('script[src]') ? [e] : e.querySelectorAll('script[src]')) {
            if ([...document.scripts].some(x => x !== s && x.src === s.src)) continue;
            document.body.append(Object.assign(document.createElement('script'), { src: s.src, async: false }));
        }
        return true;
    }

    // ---- Nicht stören ----
    const Open = 'dialog[open], details.menu[open], .ctx-menu:not([hidden]), .pk-pop, .col-filter, .mt-pop, .info-pop, .cft-drop:not([hidden]), .dragging, body.overlay-drag, body.cockpit-editing';
    let down = 0, used = 0, typed = 0, marked = 0;
    addEventListener('pointerdown', () => { down = used = Date.now(); }, true);
    addEventListener('keydown', () => { used = Date.now(); }, true);
    for (const type of ['pointerup', 'pointercancel', 'dragend']) addEventListener(type, () => { down = 0; }, true);
    addEventListener('input', e => { if (e.isTrusted) typed = Date.now(); }, true);
    document.addEventListener('selectionchange', () => { marked = Date.now(); });
    /** Offene Fenster und Menüs, gedrückte Maus, markierter Text und eine angefangene Eingabe gehen vor. Danach geht es gleich weiter. */
    function busy() {
        const now = Date.now(), active = document.activeElement;
        if (now - down < 10000 || now - typed < 2000 || document.querySelector(Open)) return true;
        try { if (document.querySelector(':popover-open')) return true; } catch { /* älterer Browser */ }
        if (now - marked < 60000 && getSelection()?.type === 'Range' && document.querySelector('main')?.contains(getSelection().anchorNode)) return true;
        // Ob die Liste eines einfachen Auswahlfelds gerade offen ist, verrät der Browser nicht.
        if (active?.matches('main select') && now - used < 30000) return true;
        return !!active?.closest('main') && (active.isContentEditable || active.matches('textarea, input:not([type="search"], [type="checkbox"], [type="radio"], [type="button"], [type="submit"])')
            && !!active.closest('form, td') && active.value !== active.defaultValue && !active.matches('.asg-combo-input'));
    }

    // ---- Takt ----
    const jobs = new Set();
    function every(load, { seconds = Seconds, busy: held, always = false } = {}) {
        const job = { load, held, always, wait: () => typeof seconds === 'function' ? seconds() : seconds, running: false, failed: 0 };
        job.next = Date.now() + job.wait() * 1000;
        jobs.add(job);
        return { now: () => { job.next = 0; tick(); }, stop: () => jobs.delete(job) };
    }
    async function start(job) {
        job.running = true;
        const from = performance.now();
        try { job.failed = await job.load() === false ? job.failed + 1 : 0; } catch { job.failed++; }
        // Eine langsame Seite kommt seltener dran, ein Server, der nicht antwortet, auch.
        const took = (performance.now() - from) / 1000, wait = Math.max(job.wait(), took * 20) * 2 ** Math.min(job.failed, 4);
        job.next = Date.now() + Math.min(wait, Math.max(Slowest, job.wait())) * 1000;
        job.running = false;
        refocus(); rescroll();
    }
    /** Baut ein Skript eine Tabelle samt Rahmen neu, steht sie danach wieder an derselben Stelle. fit.js gibt ihr vorher im selben Bild ihre Höhe. */
    const scrolled = new Map(), tableOf = e => e.querySelector('table')?.dataset.cols;
    addEventListener('scroll', e => { const s = e.target; if (s.nodeType === Node.ELEMENT_NODE && s.matches('main .table-scroll')) scrolled.set(s, [s.scrollTop, s.scrollLeft]); }, { capture: true, passive: true });
    function rescroll() {
        for (const [was, [top, left]] of [...scrolled]) {
            if (was.isConnected) continue;
            scrolled.delete(was);
            const now = tableOf(was) && [...document.querySelectorAll('main .table-scroll')].find(s => tableOf(s) === tableOf(was) && !s.scrollTop);
            if (now && (top || left)) requestAnimationFrame(() => now.scrollTo({ top, left, behavior: 'instant' }));
        }
    }
    /** Wurde beim Neuzeichnen ausgetauscht, worauf die Tastatur gerade steht, geht es am selben Platz weiter. */
    let focused = null;
    addEventListener('focusin', e => { focused = e.target; });
    addEventListener('focusout', e => { if (e.target.isConnected && document.hasFocus()) focused = null; });
    function refocus() {
        if (!focused || document.activeElement !== document.body) return;
        if (focused.isConnected) { focused.focus({ preventScroll: true }); return; }
        const was = focused, box = was.closest('[data-id], [data-key], [id]'), text = e => e.getAttribute('aria-label') ?? e.name ?? e.textContent;
        focused = null;
        const now = box && [...document.querySelectorAll(box.id ? '#' + CSS.escape(box.id) : box.dataset.id ? `[data-id="${CSS.escape(box.dataset.id)}"]` : `[data-key="${CSS.escape(box.dataset.key)}"]`)]
            .flatMap(b => [b, ...b.querySelectorAll(was.nodeName)]).find(e => e.nodeName === was.nodeName && text(e) === text(was) && e.className === was.className);
        now?.focus({ preventScroll: true });
    }
    function tick() {
        if (document.hidden || window.bastionLeaving) return;
        const now = Date.now(), due = [...jobs].filter(j => !j.running && j.next <= now);
        if (!due.length) return;
        const open = busy();
        for (const j of due) if ((!open || j.always) && !j.held?.()) start(j);
    }
    setInterval(tick, 1000);
    // Zurück im Tab: Was inzwischen fällig war, kommt sofort.
    document.addEventListener('visibilitychange', tick);

    // ---- Die Seite selbst ----
    const address = location.href.replace(/#.*$/, '');
    let last = null, page = null, build = null, own = false;
    async function load(force) {
        if (own) force = false;
        const r = await fetch(address, { cache: 'no-store', headers: { Accept: 'text/html', 'X-Bastion-Fresh': '1' } });
        // Abgemeldet: Darum kümmert sich session.js. Gibt es die Seite nicht mehr oder fehlt jetzt das Recht, bleibt der letzte Stand stehen.
        // Was gerade gelöscht wurde, steht sonst für immer als „Wird gelöscht“ da.
        const gone = r.status === 404 && document.querySelector('[data-gone]');
        if (gone) { location.href = gone.dataset.gone; return true; }
        if (r.redirected || r.status === 403 || r.status === 404) { page.stop(); return true; }
        if (!r.ok) return false;
        const sent = await r.text(), html = plain(sent);
        if (html === last) return true;
        // In der Zwischenzeit hat vielleicht jemand ein Menü geöffnet.
        if (!force && busy()) { setTimeout(() => page.now(), 2000); return true; }
        const next = new DOMParser().parseFromString(sent, 'text/html');
        // Nach einem Update von Bastion passen neue Seite und alte Skripte nicht zusammen.
        if (next.body.dataset.build !== build) { page.stop(); return true; }
        apply(next, null, own ? Roots.slice(1) : Roots);
        last = html;
        return true;
    }
    addEventListener('DOMContentLoaded', () => {
        build = document.body.dataset.build;
        const main = document.querySelector('main.content');
        if (!main || !base.has(Roots[0]) || main.matches('[data-fresh="off"]')) return;
        // Zeichnen die Skripte alles selbst, geht es nur noch um die Zahlen in der Seitenleiste.
        own = !!main.querySelector('[data-fresh="own"]');
        page = every(() => load(false), { seconds: own ? 60 : Seconds });
    });

    const seen = new Map();
    window.bastionFresh = {
        every, busy, apply,
        each(root, sel, fn) {
            if (typeof root === 'string') [root, sel, fn] = [document, root, sel];
            const once = e => { if (root.contains(e)) fn(e); };
            binders.push([sel, once]); root.querySelectorAll(sel).forEach(e => fn(e));
        },
        on: (sel, fn) => { listeners.push([sel, fn]); },
        data: (sel, fn) => { listeners.push([sel, e => fn(JSON.parse(e.textContent || 'null'), e)]); },
        now: () => page ? load(true).catch(() => false) : Promise.resolve(false),
        soon: () => page?.now(),
        /** Kinder eines Elements in der Reihenfolge, in der sie der Server geschickt hat. */
        /** Einträge einer fertigen Liste vom Server als Array, das bei Änderungen von selbst stimmt, in der Reihenfolge des Servers. after läuft danach. */
        list(root, sel, after) {
            const read = () => { const sent = this.order(root).filter(e => e.nodeType === Node.ELEMENT_NODE && e.matches(sel) && e.isConnected); return sent.length ? sent : [...root.querySelectorAll(sel)]; };
            const items = read();
            document.addEventListener('bastion:fresh', e => { if (![...e.detail.changed].some(c => root.contains(c) || c.contains(root))) return; items.splice(0, items.length, ...read()); after?.(items); });
            return items;
        },
        order: live => oldOf.has(live) ? kids(oldOf.get(live)).map(o => liveOf.get(o)) : [],
        same(name, data) { const text = JSON.stringify(data), same = seen.get(name) === text; seen.set(name, text); return same; },
    };
})();
