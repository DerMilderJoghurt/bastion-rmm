// Skripte (ab 0.111.0): was sich die Bibliothek, das Fenster am Gerät, Jobs und Checks teilen.
//   bastionScripts.code(text, { marks, from })        Quelltext mit Zeilennummern, marks = { zeile: 'w' | 'a' | 'd' }
//   bastionScripts.editor(text, sprache, geändert)    dasselbe zum Schreiben
//   bastionScripts.mask(asking, { sources, values })  Eingabemaske, read() liefert die Werte
//   bastionScripts.view(teile, werte, stand, satz)    gestaltetes Ergebnis
//   bastionScripts.run(gerät, name)                   Fenster „Skript ausführen“
//   bastionScripts.output(lauf, box)                  Stand und Ausgabe eines Laufs, bleibt dran, solange er läuft
// Werte, Namen und Ausgaben stammen von Benutzern und Geräten: Sie kommen über raw() und werden nicht übersetzt.
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, copy, field, input, select, token, finds } = window.bastionDom;
    const Page = '/library', Stars = '***', Dash = '–';
    const Icons = {
        lib: 'M5 4h4v16H5zM10 4h4v16h-4zM15.500 4.500l3.800 1-3.600 15-3.800-1', code: 'M8 7l-5 5 5 5M16 7l5 5-5 5M13.500 5l-3 14', git: 'M6 4v10M6 14a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM18 4a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM18 10c0 4-6 4-9 5',
        people: 'M9 5a3.500 3.500 0 1 0 0 7 3.500 3.500 0 0 0 0-7zM3 20c0-4 3-6 6-6s6 2 6 6M16 5.500a3 3 0 0 1 0 6M17 14c2.500.5 4 2.500 4 6', link: 'M10 14a4 4 0 0 0 6 0l3-3a4 4 0 0 0-6-6l-1 1M14 10a4 4 0 0 0-6 0l-3 3a4 4 0 0 0 6 6l1-1',
        eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z', pen: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', plus: 'M12 5v14M5 12h14', down: 'M12 4v11M7 11l5 5 5-5M5 20h14',
        copy: 'M9 9h11v11H9zM5 15H4V4h11v1', close: 'M6 6l12 12M18 6L6 18', dots: 'M5 12h.01M12 12h.01M19 12h.01', run: 'M7 4l12 8-12 8z', ok: 'M5 13l4 4L19 7', warn: 'M12 4l9 16H3zM12 10v4M12 17h.01', hist: 'M12 21a9 9 0 1 0-8.500-6M3 20v-5h5M12 8v5l3 2',
        share: 'M12 15V4M8 8l4-4 4 4M5 12v8h14v-8', open: 'M14 4h6v6M20 4l-9 9M18 14v6H4V6h6', search: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.500-3.500', file: 'M6 3h8l4 4v14H6zM14 3v5h4', again: 'M20 12a8 8 0 1 1-2.300-5.700M20 4v5h-5', grip: 'M9 6h.01M15 6h.01M9 12h.01M15 12h.01M9 18h.01M15 18h.01',
        set: 'M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM12 2v3M12 19v3M4.900 4.900L7 7M17 17l2.100 2.100M2 12h3M19 12h3M4.900 19.100L7 17M17 7l2.100-2.100', into: 'M14 4h5v16h-5M4 12h11M11 8l4 4-4 4', out: 'M10 4H5v16h5M9 12h11M16 8l4 4-4 4', heal: 'M12 20s-7-4.500-7-10a4 4 0 0 1 7-2.500A4 4 0 0 1 19 10c0 5.500-7 10-7 10zM12 9v5M9.500 11.500h5',
        ui: 'M4 5h16v14H4zM4 10h16M10 10v9', lock: 'M7 11V8a5 5 0 0 1 10 0v3M5 11h14v10H5z', skip: 'M5 5l8 7-8 7zM17 5v14', folder: 'M4 6h6l2 2h8v11H4z', keep: 'M12 3l1.800 4.700L18.500 9.500 13.800 11.300 12 16l-1.800-4.700L5.500 9.500l4.700-1.800zM19 15v6M16 18h6', flag: 'M6 21V4h11l-2 4 2 4H6',
    };

    // ---------- Server ----------
    const url = (handler, args = {}) => `${Page}?${new URLSearchParams({ handler, ...Object.fromEntries(Object.entries(args).filter(([, v]) => v !== undefined && v !== null && v !== '')) })}`;
    async function get(handler, args) { try { const r = await call(url(handler, args)); if (r.ok === false) { bastionToast(r.message, 'error', 8000); return null; } return r; } catch (e) { bastionToast(e.message, 'error'); return null; } }
    async function answer(r) {
        const json = r.headers.get('Content-Type')?.includes('json') ? await r.json() : null;
        return json && (r.ok || json.message) ? json : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
    }
    /** Formularfelder, oder mit json = true ein Objekt. */
    async function post(handler, values, json = false) {
        try {
            return await answer(await fetch(url(handler), {
                method: 'POST', headers: { RequestVerificationToken: token(), ...(json ? { 'Content-Type': 'application/json' } : {}) },
                body: json ? JSON.stringify(values) : new URLSearchParams(Object.entries(values).filter(([, v]) => v !== null && v !== undefined)),
            }));
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }
    /** Mit Meldung am Bildschirmrand. */
    async function act(handler, values, json) { const r = await post(handler, values, json); bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? undefined : 9000); return r; }

    // ---------- Bausteine ----------
    const raw = (tag, cls, text) => { const e = el(tag, cls, text ?? ''); e.translate = false; return e; };
    const badge = (cls, text) => el('span', 'badge ' + cls, text);
    const when = (ms, day) => ms ? new Date(ms).toLocaleString(bastionLang.dates, day ? { day: '2-digit', month: '2-digit', year: 'numeric' } : { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' }) : '';
    const number = v => Number(v).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 6 });
    const withIcon = (d, text, cls, click) => { const b = button(text, cls, click); b.prepend(icon(d), ' '); return b; };
    const named = (tag, text, ...kids) => { const e = el(tag, null, ...kids); e.dataset.tip = text; e.setAttribute('aria-label', text); return e; };
    /** Fenster mit Kreuz oben rechts. Links unten ist Platz für weitere Knöpfe: f.left(knopf). */
    function dialog(title, cls = '') {
        const f = bastionDialog(title, 'wide lb-dialog ' + cls), gap = el('span', 'remote-spacer');
        f.head.parentElement.append(iconButton(Icons.close, 'Schließen', () => f.d.close()));
        f.content.classList.add('lb');
        f.actions.prepend(gap);
        f.left = (...kids) => gap.before(...kids.filter(Boolean));
        f.error = el('p', 'av-error lb-error'); f.error.hidden = true; f.error.setAttribute('role', 'alert'); f.actions.before(f.error);
        f.say = text => { f.error.hidden = !text; f.error.textContent = text ? bastionSay(text) : ''; if (text) f.error.scrollIntoView({ block: 'nearest' }); };
        /** Sperrt die Knöpfe, solange etwas läuft. */
        f.busy = async run => { const all = [...f.actions.querySelectorAll('button')].filter(b => !b.disabled && b !== f.cancel); f.say(''); all.forEach(b => { b.disabled = true; }); try { return await run(); } finally { all.forEach(b => { b.disabled = false; }); } };
        return f;
    }

    // ---------- Quelltext ----------
    const Words = {
        powershell: 'param|if|else|elseif|foreach|for|while|do|until|switch|try|catch|finally|exit|return|in|function|throw|break|continue|begin|process|end|default',
        bash: 'if|then|else|elif|fi|for|while|until|do|done|case|esac|in|function|exit|return|local|export|set|break|continue|shift|readonly|trap',
        cmd: 'if|else|for|do|in|goto|call|exit|set|setlocal|endlocal|echo|rem|not|exist|errorlevel|shift|pause',
    };
    const Rules = {
        powershell: new RegExp(`(<#[\\s\\S]*?(?:#>|$)|#[^\\n]*)|("(?:[^"\`]|\`[\\s\\S]|"")*"?|'(?:[^']|'')*'?)|(\\$(?:\\{[^}]*\\}|[\\w:]+))|(?<![\\w-])(${Words.powershell})(?![\\w-])|\\b([A-Z][a-z]+-[A-Z]\\w+)`, 'gi'),
        bash: new RegExp(`((?<![\\w$\\{])#[^\\n]*)|("(?:[^"\\\\]|\\\\[\\s\\S])*"?|'[^']*'?)|(\\$(?:\\{[^}]*\\}|\\w+|[@#?*!$-]))|(?<![\\w-])(${Words.bash})(?![\\w-])|^\\s*(\\w+)(?==)`, 'gm'),
        cmd: new RegExp(`(^\\s*(?:rem\\b|::)[^\\n]*)|("[^"\\n]*"?)|(%~?\\w+%?|![\\w]+!)|(?<![\\w-])(${Words.cmd})(?![\\w-])|^\\s*(:\\w+)`, 'gim'),
    };
    const Classes = ['c', 's', 'v', 'k', 'f'], Longest = 150_000;
    /** Je Zeile ein Bruchstück mit farbigen Stellen. */
    function lines(text, shell) {
        const out = [document.createDocumentFragment()], add = (t, cls) => t.split('\n').forEach((part, i) => {
            if (i) out.push(document.createDocumentFragment());
            if (part) out.at(-1).append(cls ? el('span', cls, part) : part);
        });
        const rule = text.length > Longest ? null : Rules[shell] ?? Rules.powershell;
        let at = 0;
        if (rule) for (const m of text.matchAll(rule)) {
            if (!m[0]) continue;
            add(text.slice(at, m.index)); add(m[0], Classes[m.slice(1).findIndex(g => g !== undefined)]);
            at = m.index + m[0].length;
        }
        add(text.slice(at));
        return out;
    }
    /** rows = [{ kind: 'same' | 'add' | 'del', old, new, text }] zeigt einen Vergleich. */
    function code(text, { shell = 'powershell', marks = {}, rows, fold = 3 } = {}) {
        const box = raw('div', 'lb-code'); box.tabIndex = 0;
        const row = (n, kids, cls) => { const d = el('div', cls || null, el('i', null, String(n ?? '')), el('span', null, kids)); if (n) d.dataset.line = n; return d; };
        if (!rows) { box.append(...lines(text, shell).map((l, i) => row(i + 1, l.childNodes.length ? l : ' ', marks[i + 1]))); return box; }
        // Unveränderte Stellen, die weit weg liegen, sind zugeklappt.
        const near = new Set(); rows.forEach((r, i) => { if (r.kind !== 'same') for (let k = i - fold; k <= i + fold; k++) near.add(k); });
        for (let i = 0; i < rows.length; i++) {
            if (!near.has(i)) {
                let end = i; while (end < rows.length && !near.has(end)) end++;
                if (end - i > 4) {
                    const hidden = rows.slice(i, end), b = el('button', 'lb-fold', `${hidden.length} unveränderte Zeilen zeigen`); b.type = 'button'; b.translate = true;
                    b.addEventListener('click', () => b.replaceWith(...hidden.map(r => row(r.new || r.old, r.text || ' '))));
                    box.append(b); i = end - 1; continue;
                }
            }
            const r = rows[i], d = row(r.kind === 'del' ? r.old : r.new, r.text || ' ', r.kind === 'add' ? 'a' : r.kind === 'del' ? 'd' : '');
            if (r.kind === 'del') delete d.dataset.line;
            box.append(d);
        }
        return box;
    }
    /** Springt zu einer Zeile und hebt sie kurz hervor. */
    function jump(box, line) { const d = box.querySelector(`[data-line="${line}"]`); if (!d) return; d.scrollIntoView({ block: 'center', behavior: 'smooth' }); d.classList.add('hit'); setTimeout(() => d.classList.remove('hit'), 1600); }

    /** Schreiben mit Zeilennummern und Farben: Das Textfeld liegt durchsichtig über dem gefärbten Text. */
    function editor(text, shell, changed, readOnly) {
        const area = input(text, { lines: 1 }), under = raw('pre', 'lb-ed-text'), gutter = raw('div', 'lb-ed-lines'), stack = el('div', 'lb-ed-stack', under, area), box = el('div', 'lb-ed', gutter, stack);
        area.setAttribute('aria-label', 'Quelltext'); area.wrap = 'off'; area.readOnly = !!readOnly; area.dataset.noDirty = ''; under.setAttribute('aria-hidden', 'true');
        let mode = shell, count = 0, frame = 0;
        const draw = () => {
            frame = 0;
            const list = lines(area.value, mode);
            under.replaceChildren(...list.flatMap((l, i) => i ? ['\n', l] : [l]), '\n');
            if (list.length !== count) { count = list.length; gutter.textContent = Array.from({ length: count }, (_, i) => i + 1).join('\n'); }
        };
        const later = () => { frame ||= requestAnimationFrame(draw); };
        const insert = t => { area.focus(); if (!document.execCommand('insertText', false, t)) { area.setRangeText(t, area.selectionStart, area.selectionEnd, 'end'); area.dispatchEvent(new Event('input', { bubbles: true })); } };
        area.addEventListener('input', () => { later(); changed?.(); });
        area.addEventListener('keydown', e => {
            if (e.key === 'Tab' && !e.ctrlKey && !e.altKey && !readOnly) {
                if (e.shiftKey) return;
                e.preventDefault(); insert('    ');
            } else if (e.key === 'Enter' && !readOnly && !e.ctrlKey) {
                const start = area.value.lastIndexOf('\n', area.selectionStart - 1) + 1, indent = /^[ \t]*/.exec(area.value.slice(start, area.selectionStart))[0];
                if (indent) { e.preventDefault(); insert('\n' + indent); }
            } else if (e.key.toLowerCase() === 'f' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); e.stopPropagation(); ed.find(); }
        });
        // ---- Suchen ----
        const q = input('', { type: 'search', placeholder: 'Im Skript suchen …', label: 'Im Skript suchen' }), hits = el('span', 'muted fine'), bar = el('div', 'lb-find', icon(Icons.search), q, hits, iconButton('M6 15l6-6 6 6', 'Vorheriger Treffer', () => go(-1)), iconButton('M6 9l6 6 6-6', 'Nächster Treffer', () => go(1)), iconButton(Icons.close, 'Suche schließen', () => ed.find(false)));
        bar.hidden = true; q.dataset.noDirty = '';
        const all = () => { const t = area.value.toLowerCase(), w = q.value.toLowerCase(), list = []; if (w) for (let i = t.indexOf(w); i >= 0; i = t.indexOf(w, i + w.length)) list.push(i); return list; };
        function go(step, from = step > 0 ? area.selectionEnd : area.selectionStart) {
            const list = all();
            if (!list.length) { hits.textContent = q.value ? 'Nichts gefunden' : ''; return; }
            const at = step > 0 ? list.find(i => i >= from) ?? list[0] : list.findLast(i => i < from) ?? list.at(-1);
            hits.textContent = `${list.indexOf(at) + 1} von ${list.length}`;
            area.setSelectionRange(at, at + q.value.length); show(at);
        }
        /** Holt eine Stelle ins Bild, ohne das Suchfeld zu verlassen. */
        function show(at) { const line = area.value.slice(0, at).split('\n').length, h = parseFloat(getComputedStyle(under).lineHeight) || 20; box.scrollTop = Math.max(0, line * h - box.clientHeight / 2); mark(line); }
        function mark(line) { const h = parseFloat(getComputedStyle(under).lineHeight) || 20; stack.style.setProperty('--line', `${(line - 1) * h}px`); stack.classList.add('marked'); }
        q.addEventListener('input', () => { if (q.value) go(1, 0); else { hits.textContent = ''; stack.classList.remove('marked'); } });
        q.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); go(e.shiftKey ? -1 : 1); } else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); ed.find(false); } });
        const ed = {
            box: el('div', 'lb-ed-all', bar, box), area, insert, focus: () => area.focus(),
            get value() { return area.value.replace(/\r\n?/g, '\n'); }, set value(t) { area.value = t; draw(); },
            shell(s) { mode = s; draw(); },
            find(on = true) { bar.hidden = !on; stack.classList.remove('marked'); if (on) { q.focus(); q.select(); } else area.focus(); },
        };
        draw();
        return ed;
    }

    // ---------- Eingabemaske ----------
    const nice = (i, v) => i.type === 'password' ? Stars : i.type === 'bool' ? bastionSay(v === 'true' ? 'Ja' : 'Nein') : i.type === 'date' ? new Date(v + 'T00:00').toLocaleDateString(bastionLang.dates) : i.type === 'number' ? number(v) : v;
    function control(i, kind, m, files) {
        const base = { label: i.label };
        if (files && i.name === 'dateien') return window.bastionBlocks.files();
        if (i.type === 'choice') return select([...(i.required && i.default ? [] : [['', 'Nichts gewählt']]), ...i.options.map((o, n) => [o, i.titles?.[n] ?? o])], '');
        if (i.type === 'bool') return select([['', 'Nichts gewählt'], ['true', 'Ja'], ['false', 'Nein']], '');
        if (i.type === 'password') { const p = input('', { ...base, type: 'password' }); p.autocomplete = 'new-password'; return p; }
        if (i.type === 'date') return input('', { ...base, type: 'date' });
        if (i.type === 'number') {
            const n = input('', { ...base, type: 'number' }); n.step = 'any';
            if (m?.min != null) n.min = m.min; if (m?.max != null) n.max = m.max;
            return n;
        }
        return input('', { ...base, max: files ? 16000 : 2000, lines: kind === 'long' ? 4 : 0 });
    }
    /**
     * asking = { inputs, mask }. Mit sources (eigene Felder) lässt sich je Eingabe wählen, woher der Wert kommt, wie bei Jobs und Checks. Ohne sources zählt nur, was jemand hier einträgt.
     * fill(wert) = { box, input } ergibt ein Textfeld für Platzhalter, nur in Workflows.
     * values = { name: { mode, value } }. read() liefert dasselbe, ohne sources { name: wert }.
     */
    function mask(asking, { sources: offered, values = {}, change, readOnly, fill } = {}) {
        // Fertige Aktionen fragen einfach nach dem Wert. Nur im Workflow gibt es dazu Platzhalter.
        const ready = !!asking.block, out = v => ready && v !== undefined ? { mode: 'fixed', value: v } : v;
        const inputs = asking.inputs ?? [], by = new Map(inputs.map(i => [i.name.toLowerCase(), i])), fields = asking.mask ?? [];
        const stray = fields.some(m => !by.has(m.input.toLowerCase())), use = stray ? [] : fields, placed = new Set(use.map(m => m.input.toLowerCase()));
        const box = el('div', 'lb-mask'), rows = [];
        const at = name => Object.entries(values).find(([k]) => k.toLowerCase() === name.toLowerCase())?.[1];
        function one(i, m) {
            const sources = ready && !(fill && ['text', 'password'].includes(i.type)) ? undefined : offered;
            const had = at(i.name), own = control(i, m?.kind, m, !!asking.block), label = el('span', null, raw('span', null, m?.label || i.label), i.required && el('span', 'lb-must', ' *')), given = i.type !== 'password' && i.default ? nice(i, i.default) : '';
            const stored = i.type === 'password' && had?.value && !(fill && /\{[^{}]+\}/.test(had.value));
            const set = v => { if (own.bastionSet) own.bastionSet(v); else own.value = v; };
            const hint = m?.hint || i.hint, notes = [];
            const templated = fill && had?.mode === 'fixed' && /\{[^{}]+\}/.test(had.value), text = sources && fill && fill(templated ? had.value : '');
            let mode = null, pick = null, slide = null;
            if (sources) {
                const auto = i.field ? `${bastionSay('Eigenes Feld')} „${sources.find(f => f.key.toLowerCase() === i.field.toLowerCase())?.name ?? i.field}“${i.default ? `, ${bastionSay('sonst Vorgabe')}${given ? ` (${given})` : ''}` : ''}`
                    : i.default ? `${bastionSay(asking.block ? 'Üblich' : 'Vorgabe des Skripts')}${given ? ` (${given})` : ''}` : bastionSay(i.required ? 'Bitte wählen …' : 'Nichts mitgeben');
                mode = select([...(ready ? [] : [['auto', auto]]), ['fixed', bastionSay('Fester Wert')], ...(!ready ? [['field', bastionSay('Aus eigenem Feld')]] : []), ...(fill ? [['fill', bastionSay('Mit Platzhaltern')]] : [])], templated ? 'fill' : had?.mode ?? (ready || i.required && !i.default && !i.field ? 'fixed' : 'auto')); mode.translate = false;
                pick = select([['', bastionSay('Feld wählen …')], ...sources.map(f => [f.key, `${f.name} (${f.key})`])], had?.mode === 'field' ? had.value : ''); pick.translate = false; pick.dataset.search = '';
                if (had?.mode === 'field' && !sources.some(f => f.key === had.value)) { pick.add(new Option(had.value, had.value)); pick.value = had.value; }
            }
            if (stored) own.placeholder = 'Gespeichert, zum Ändern neu eingeben';
            else if (had?.mode === 'fixed' && !templated || !sources && had) own.value = had.value ?? had;
            else if (!sources || ready && !templated) {
                if (i.type !== 'password' && i.default) own.value = i.default;
                if (i.type === 'password' && i.default) own.placeholder = 'Vorgabe des Skripts';
                if (i.field) { own.value = ''; own.placeholder = i.default ? 'Leer = eigenes Feld, sonst Vorgabe' : 'Leer = eigenes Feld'; notes.push(`${bastionSay('Leer heißt: Der Wert kommt aus dem eigenen Feld')} „${i.field}“.`); }
            }
            if (m?.kind === 'slider' && i.type === 'number' && m.min != null && m.max != null) {
                slide = el('input', 'lb-slider'); slide.type = 'range'; slide.min = m.min; slide.max = m.max; slide.step = Number.isInteger(m.min) && Number.isInteger(m.max) ? 1 : 'any'; slide.dataset.noDirty = ''; slide.setAttribute('aria-label', i.label);
                const sync = () => { slide.value = own.value || m.min; }; sync(); slide.addEventListener('input', () => { own.value = slide.value; own.dispatchEvent(new Event('input', { bubbles: true })); }); own.addEventListener('input', sync);
            }
            const wrap = slide ? el('div', 'lb-slide', slide, own) : own;
            const show = () => { if (!mode) return; for (const [e, on] of [[wrap, mode.value === 'fixed'], [pick, mode.value === 'field'], ...(text ? [[text.box, mode.value === 'fill']] : [])]) (e.closest('.asg-combo') ?? e).hidden = !on; };
            const row = el('div', 'field lb-in' + (m?.half ? ' half' : ''), label, mode, wrap, pick, text?.box, hint && raw('small', 'muted', hint), ...notes.map(n => raw('small', 'muted', n)));
            for (const e of [mode, own, pick, text?.input]) if (e) { e.disabled = !!readOnly; e.addEventListener(e === text?.input || e === own && own.tagName !== 'SELECT' ? 'input' : 'change', () => { show(); change?.(); }); }
            // Auswahlfelder baut combo.js erst um, wenn sie in der Seite stehen.
            requestAnimationFrame(show); show();
            rows.push({
                i, read() {
                    if (!sources) return out(own.value === '' ? (stored ? Stars : undefined) : own.value);
                    if (mode.value === 'auto') return undefined;
                    if (mode.value === 'field') return { mode: 'field', value: pick.value };
                    if (ready && mode.value === 'fixed' && own.value === '' && !stored) return undefined;
                    if (mode.value === 'fill') return { mode: 'fixed', value: text.input.value };
                    return { mode: 'fixed', value: own.value === '' && stored ? had.value : own.value };
                },
                problem() {
                    if (own.validity?.badInput) return `„${i.label}“ erwartet eine Zahl.`;
                    if (sources && mode.value === 'field' && !pick.value) return `Wähle für „${i.label}“ ein eigenes Feld.`;
                    const v = this.read();
                    if (i.required && !i.field && !i.default && (sources ? !v || v.mode === 'fixed' && !v.value : !v)) return `Bitte „${i.label}“ ausfüllen.`;
                    return null;
                },
            });
            return row;
        }
        if (stray) box.append(el('p', 'notice warn-box', 'Die gestaltete Eingabemaske passt nicht mehr zu den Eingaben des Skripts. Hier stehen deshalb die einfachen Felder.'));
        const main = use.map(m => one(by.get(m.input.toLowerCase()), m)), rest = inputs.filter(i => !placed.has(i.name.toLowerCase())).map(i => one(i));
        if (main.length) box.append(el('div', 'lb-fields', ...main));
        if (rest.length) box.append(main.length ? el('h3', null, 'Weitere Eingaben') : '', el('div', 'lb-fields', ...rest));
        return { box, count: inputs.length, stray, read: () => Object.fromEntries(rows.map(r => [r.i.name, r.read()]).filter(([, v]) => v !== undefined)), problem: () => rows.map(r => r.problem()).find(Boolean) ?? null };
    }

    const PlatformNames = { windows: 'Windows', linux: 'Linux', macos: 'macOS' };
    /** SNMP-Vorlage im Formular eines Checks, darunter ihre Werte zum Ankreuzen. Sind alle angekreuzt, gelten auch später hinzugefügte. */
    function templates(had, change) {
        const choice = select([[had.template ?? '', had.template ? bastionSay('Wird geladen …') : bastionSay('Vorlage wählen …')]], had.template ?? ''), list = el('div', 'sn-pick'), error = el('p', 'av-error'), link = el('a', 'plain fine', 'SNMP-Vorlagen öffnen'), box = el('div', 'lb lb-chooser');
        let data = null, off = null;
        Object.assign(choice, { name: 'template', required: true, translate: false }); choice.dataset.search = ''; error.hidden = true; link.href = '/library?tab=snmp'; link.target = '_blank';
        box.append(field('SNMP-Vorlage *', choice), link, error, list);
        const found = () => data?.find(t => t.id === choice.value);
        function draw(only) {
            const t = found(); list.replaceChildren(); off = new Set(); if (!t) return;
            const wanted = only ? new Set(only.split(',').map(x => x.trim().toLowerCase())) : null, some = wanted && t.lines.some(l => l.ids.some(i => wanted.has(i)));
            if (t.about) list.append(raw('p', 'muted fine', t.about));
            if (!t.lines.length) { list.append(el('p', 'av-error', 'In dieser Vorlage steht noch kein Wert.')); return; }
            const ticks = t.lines.map(l => {
                if (some && !l.ids.some(i => wanted.has(i))) off.add(l);
                const i = el('input'); i.type = 'checkbox'; i.checked = !off.has(l); i.addEventListener('change', () => { if (i.checked) off.delete(l); else off.add(l); });
                return el('label', 'check', i, raw('span', null, l.title));
            });
            list.append(el('h3', null, 'Diese Werte prüfen'), el('div', 'sn-ticks', ...ticks));
        }
        choice.addEventListener('change', () => { draw(choice.value === had.template ? had.only : ''); change?.(); });
        const ready = get('SnmpPick').then(r => {
            if (!r) return;
            data = r.templates;
            const options = [['', bastionSay('Vorlage wählen …')], ...data.map(t => [t.id, t.name])], now = choice.value;
            if (had.template && !data.some(t => t.id === had.template)) { options.push([had.template, bastionSay('Gelöscht')]); error.textContent = 'Diese SNMP-Vorlage gibt es nicht mehr. Bitte wähle eine andere.'; error.hidden = false; }
            else if (!data.length) { error.textContent = 'Es gibt noch keine SNMP-Vorlage. Leg sie unter „Bibliothek“, „SNMP-Vorlagen“ an.'; error.hidden = false; }
            choice.replaceChildren(...options.map(([v, t]) => new Option(t, v))); choice.value = now; choice.bastionSet?.(now);
            draw(had.only);
        });
        return {
            box, ready, get name() { return found()?.name; },
            read() { const t = found(); if (!t) return { template: choice.value, only: choice.value === had.template ? had.only ?? '' : '' }; const on = t.lines.filter(l => !off.has(l)); return { template: t.id, only: off.size && on.length ? on.map(l => l.ids[0]).join(',') : '' }; },
        };
    }

    /**
     * Skript und Werte im Formular eines Jobs (use = 'job'), Checks ('check') oder Workflows ('workflow'). had = { script, values }.
     * read() liefert genau das Alte, bis jemand etwas ändert. So gilt ein nur geöffnetes Formular nicht als geändert.
     */
    function chooser(use, had, change, { fill } = {}) {
        const pickScript = select([[had.script ?? '', had.script ? bastionSay('Wird geladen …') : bastionSay('Skript wählen …')]], had.script ?? ''), about = el('div', 'lb-chosen'), slot = el('div', 'lb-chosen-in'), error = el('p', 'av-error'), box = el('div', 'lb lb-chooser');
        let data = null, form = null, touched = false;
        Object.assign(pickScript, { name: 'script', required: true, translate: false }); pickScript.dataset.search = ''; error.hidden = true;
        box.append(field('Skript', pickScript, use === 'check' ? 'Nur freigegebene Skripte mit Einsatz „Monitoring“. Änderst du das Skript in der Bibliothek, gilt das auch hier.' : use === 'workflow' ? 'Nur freigegebene Skripte mit Einsatz „Workflow“. Änderst du das Skript in der Bibliothek, gilt das auch hier.' : 'Nur freigegebene Skripte mit Einsatz „Job“. Änderst du das Skript in der Bibliothek, gilt das auch hier.'), error, about, slot);
        const found = () => data?.scripts.find(s => s.id === pickScript.value);
        function draw(values) {
            const s = found();
            form = null; about.replaceChildren(); slot.replaceChildren();
            if (!s) return;
            about.append(...[s.description && raw('p', 'muted', s.description), el('div', 'ac-tags', badge('outline', s.language), ...s.platforms.map(p => badge('outline', PlatformNames[p] ?? p)), el('span', 'muted fine', s.user ? `Läuft als angemeldeter Benutzer, höchstens ${s.seconds} Sekunden.` : `Läuft mit vollen Rechten, höchstens ${s.seconds} Sekunden.`))].filter(Boolean));
            if (!s.asking.inputs.length) return;
            form = mask(s.asking, { sources: data.fields, values, fill, change: () => { touched = true; change?.(); } });
            slot.append(el('h3', null, 'Eingaben'), form.box);
        }
        pickScript.addEventListener('change', () => { touched = true; draw(pickScript.value === had.script ? had.values ?? {} : {}); change?.(); });
        const ready = get('Pick', { use }).then(r => {
            if (!r) return;
            data = r;
            const options = [['', bastionSay('Skript wählen …')], ...r.scripts.map(s => [s.id, s.category ? `${s.name} · ${s.category}` : s.name])], gone = had.script && !r.scripts.some(s => s.id === had.script);
            if (gone) options.push([had.script, bastionSay('Gelöscht oder nicht mehr freigegeben')]);
            const now = pickScript.value;
            pickScript.replaceChildren(...options.map(([v, t]) => new Option(t, v))); pickScript.value = now; pickScript.bastionSet?.(now);
            const text = !r.allowed ? 'Dir fehlt das Recht „Skripte am Gerät ausführen“. Ändern lässt sich hier deshalb nichts.' : gone ? 'Dieses Skript gibt es nicht mehr, oder es ist nicht mehr freigegeben. Bitte wähle ein anderes.'
                : r.scripts.length ? '' : use === 'check' ? 'Es gibt noch kein freigegebenes Skript mit Einsatz „Monitoring“. Leg es unter „Bibliothek“ an.' : use === 'workflow' ? 'Es gibt noch kein freigegebenes Skript mit Einsatz „Workflow“. Leg es unter „Bibliothek“ an.' : 'Es gibt noch kein freigegebenes Skript mit Einsatz „Job“. Leg es unter „Bibliothek“ an.';
            error.hidden = !text; error.textContent = text;
            draw(had.values ?? {});
        });
        return {
            box, ready, problem: () => !pickScript.value ? 'Bitte ein Skript wählen.' : form?.problem() ?? null,
            read: () => ({ script: pickScript.value || null, values: touched ? form?.read() ?? {} : had.values ?? {} }),
            get name() { return found()?.name; },
        };
    }

    // ---------- Ergebnis ----------
    const States = { running: ['info', 'Läuft'], ok: ['ok', 'Erfolgreich'], warn: ['warn', 'Warnung'], bad: ['bad', 'Fehler'], lost: ['warn', 'Keine Antwort'], unknown: ['outline', 'Unbekannt'] };
    const Kinds = { status: 'Status', text: 'Satz', big: 'Großer Wert', list: 'Werteliste', table: 'Tabelle', bar: 'Balken', heat: 'Heatmap', note: 'Hinweis', head: 'Überschrift', line: 'Trennlinie' };
    /** Wert unter einem Namen, auch mit Punkten. Groß und klein ist egal, wie in ScriptResults.Get. */
    function pull(from, path) {
        if (!path) return from;
        const prop = (o, n) => o && typeof o === 'object' ? n in o ? o[n] : o[Object.keys(o).find(k => k.toLowerCase() === n.toLowerCase())] : undefined;
        return prop(from, path) ?? path.split('.').reduce(prop, from);
    }
    const flat = v => v === null || v === undefined || v === '' ? Dash : typeof v === 'number' ? number(v) : typeof v === 'boolean' ? bastionSay(v ? 'Ja' : 'Nein') : Array.isArray(v) ? v.map(flat).join(', ') || Dash : typeof v === 'object' ? Object.entries(v).map(([k, x]) => `${k}: ${flat(x)}`).join(', ') : String(v);
    const unit = (v, u) => u && flat(v) !== Dash ? `${flat(v)} ${u}` : flat(v);
    const Shown = 200;
    /** Farbe nach den Grenzen eines Bausteins. Liegt „Fehler“ unter „Warnung“, sind kleine Werte schlecht. */
    function tone(p, v) {
        if (typeof v !== 'number') v = Number(v);
        if (!Number.isFinite(v)) return '';
        const low = p.warn != null && p.bad != null && p.bad < p.warn, over = x => x != null && (low ? v <= x : v >= x);
        return over(p.bad) ? 'bad' : over(p.warn) ? 'warn' : p.warn != null || p.bad != null ? 'ok' : '';
    }
    const Paint = {
        status: (p, d, s) => { const [cls, text] = States[s.state] ?? States.unknown; return el('div', null, badge(cls, s.state === 'ok' ? 'OK' : text)); },
        text: (p, d, s) => raw('p', 'lb-say', (p.text || s.summary || Dash).replace(/\{([^{}]+)\}/g, (all, path) => { const v = pull(d, path.trim()); return v === undefined ? all : flat(v); })),
        big: (p, d) => { const v = pull(d, p.from); return el('div', null, p.title && raw('span', 'muted', p.title), raw('div', 'lb-big ' + tone(p, v), unit(v, p.unit))); },
        list(p, d) {
            const from = pull(d, p.from), o = from && typeof from === 'object' ? from : {}, list = p.columns?.length ? p.columns : Object.keys(o).filter(k => typeof o[k] !== 'object' || o[k] === null).map(key => ({ key }));
            return el('div', null, p.title && raw('h4', null, p.title), el('div', 'lb-kv', ...list.slice(0, Shown).flatMap(c => [raw('span', null, c.title || c.key), raw('div', null, unit(pull(from, c.key), c.unit))])));
        },
        table(p, d) {
            let rows = pull(d, p.from);
            if (rows && !Array.isArray(rows) && typeof rows === 'object') rows = Object.values(rows).find(Array.isArray) ?? [rows];
            rows = Array.isArray(rows) ? rows : [];
            const cols = p.columns?.length ? p.columns : [...new Set(rows.slice(0, 50).flatMap(r => r && typeof r === 'object' ? Object.keys(r) : ['']))].slice(0, 12).map(key => ({ key }));
            const t = el('table', 'devices lb-table', el('thead', null, el('tr', null, ...cols.map(c => raw('th', null, c.title || c.key || bastionSay('Wert'))))), el('tbody', null, ...rows.slice(0, Shown).map(r => el('tr', null, ...cols.map(c => raw('td', null, unit(c.key ? pull(r, c.key) : r, c.unit)))))));
            if (!rows.length) t.tBodies[0].append(el('tr', null, Object.assign(el('td', 'muted', 'Keine Einträge.'), { colSpan: Math.max(1, cols.length) })));
            return el('div', null, p.title && raw('h4', null, p.title), el('div', 'table-scroll', t), rows.length > Shown && el('small', 'muted', `Gezeigt werden die ersten ${Shown} von ${rows.length} Einträgen.`));
        },
        bar(p, d) {
            const v = pull(d, p.from), max = p.max ?? 100, share = Math.max(0, Math.min(100, Number(v) / max * 100 || 0)), i = el('i', tone(p, v)); i.style.width = share + '%';
            return el('div', null, el('div', 'lb-bar-top', raw('span', 'muted', p.title || p.from), raw('strong', null, unit(v, p.unit))), el('div', 'lb-meter', i));
        },
        heat(p, d) {
            const from = pull(d, p.from), list = Array.isArray(from) ? from.map((x, n) => x && typeof x === 'object' ? [flat(pull(x, p.columns?.[0]?.key) ?? Object.values(x)[0]), pull(x, p.columns?.[1]?.key) ?? Object.values(x).find(y => typeof y === 'number')] : [String(n + 1), x]) : Object.entries(from && typeof from === 'object' ? from : {});
            const nums = list.map(([, v]) => Number(v)).filter(Number.isFinite), top = p.max ?? Math.max(1, ...nums);
            return el('div', null, p.title && raw('h4', null, p.title), el('div', 'lb-heat', ...list.slice(0, Shown).map(([k, v]) => { const c = raw('span', tone(p, v), ''); c.style.setProperty('--v', `${Math.round(Math.max(0, Math.min(1, Number(v) / top || 0)) * 80 + 8)}%`); c.append(raw('b', null, unit(v, p.unit)), raw('small', null, k)); return c; })));
        },
        note: p => raw('p', 'notice info-box', p.text || Dash), head: p => raw('h3', null, p.text || p.title || Dash), line: () => el('hr'),
    };
    /** parts = Bausteine aus dem Skript, data = Werte aus „output“. */
    function view(parts, data, state, summary) {
        return el('div', 'lb-view', ...parts.map(p => { try { return Paint[p.kind]?.(p, data ?? {}, { state, summary }); } catch { return raw('p', 'muted', `${bastionSay(Kinds[p.kind] ?? '')}: ${p.from}`); } }));
    }

    // ---------- Läufe ----------
    const seconds = ms => `${(ms / 1000).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} s`;
    const plainCode = (text, cls = '') => { const pre = raw('pre', 'ac-code ' + cls, text); pre.tabIndex = 0; return el('div', 'ac-code-box', pre, iconButton(Icons.copy, 'Kopieren', () => copy(text))); };
    /** parts ersetzt die Anzeige aus der Bibliothek, zum Beispiel beim Testen im Editor. */
    /** Variablen aus dem Test. take(v) legt eine Rückgabe an und meldet, wohin sie schreibt. */
    const VariableTypes = { text: 'Text', number: 'Zahl', bool: 'Ja/Nein', date: 'Datum', list: 'Liste', object: 'Objekt', null: 'Leer', secret: 'Verdeckt' };
    function variables(r, take) {
        if (!r.variables) return r.noVariables && el('p', 'muted fine', r.noVariables);
        const rows = r.variables.map(v => {
            const known = take?.known(v.name), able = !['object', 'secret'].includes(v.type) && /^[A-Za-z_]\w{0,63}$/.test(v.name);
            return el('tr', null, el('td', 'mono', raw('span', null, v.name)), el('td', null, badge('outline', VariableTypes[v.type] ?? v.type)),
                el('td', 'lb-value', v.type === 'secret' ? el('span', 'muted', 'Sieht nach einem Kennwort aus') : v.value ? raw('span', v.type === 'object' ? 'muted' : null, v.value) : el('span', 'muted', Dash)),
                take && el('td', 'lb-take', known ? raw('span', 'lb-taken', known) : able && withIcon(Icons.into, 'In eigenes Feld schreiben', 'secondary small', () => take.add(v))));
        });
        return el('div', 'lb-vars', el('h4', null, 'Variablen nach dem Lauf'), rows.length ? el('div', 'table-scroll', el('table', 'devices lb-table lb-plain', el('thead', null, el('tr', null, ...['Name', 'Typ', 'Wert', ...(take ? [''] : [])].map(t => el('th', null, t)))), el('tbody', null, ...rows))) : el('p', 'muted', 'Das Skript hat keine Variablen gesetzt.'),
            el('small', 'muted', 'Diese Werte siehst nur du. Bastion speichert sie nicht.'));
    }
    function paint(box, r, parts, take) {
        const [cls, label] = States[r.state] ?? ['', r.state], closed = !box.querySelector('.lb-run-more')?.open, design = parts ?? r.view;
        const top = el('div', 'lb-run-top', badge(cls, label), r.exitCode !== null && r.exitCode !== undefined && el('span', 'muted', `Rückgabewert ${r.exitCode}`), r.finished && el('span', 'muted', seconds(r.milliseconds)));
        const more = el('details', 'lb-run-more', el('summary', 'muted fine', 'Einzelheiten'), el('div', 'lb-kv', ...[
            ['Begonnen', when(r.started)], r.program && ['Ausgeführt mit', r.program], r.number > 0 && ['Fassung', String(r.number)], r.by && ['Von', r.by], ...r.values.map(v => [v.label, v.value || Dash]),
        ].filter(Boolean).flatMap(([k, v]) => [el('span', null, k), raw('div', null, v)])));
        more.open = !closed;
        box.replaceChildren(top, ...[
            r.state === 'running' && el('p', 'muted ac-wait', 'Das Skript läuft. Die Ausgabe erscheint hier, sobald es fertig ist.'),
            r.problem && el('p', 'av-error', r.problem), r.trouble && el('p', 'notice warn-box', r.trouble),
            r.finished && design?.length ? view(design, r.result, r.state, r.summary) : r.finished && r.summary && r.summary !== r.text && raw('p', 'lb-say', r.summary),
            !design?.length && r.results.length > 0 && el('div', 'lb-kv', ...r.results.flatMap(v => [raw('span', null, v.label), v.problem ? el('div', 'muted', v.problem) : raw('div', null, v.value || Dash)])),
            r.output ? el('div', null, el('h4', null, 'Ausgabe'), plainCode(r.output)) : r.finished && !r.errors && !r.problem && el('p', 'muted', 'Das Skript hat nichts ausgegeben.'),
            r.truncated && el('p', 'muted fine', 'Die Ausgabe war zu lang und wurde gekürzt.'), r.errors && el('div', null, el('h4', null, 'Fehlerausgabe'), plainCode(r.errors, 'bad')), r.finished && variables(r, take), more,
        ].filter(Boolean));
    }
    async function output(id, box, parts, take) {
        for (let first = true, bad = 0; first || box.isConnected; first = false) {
            let r;
            try { r = await call(url('Output', { id, wait: first ? 0 : 25 })); bad = 0; }
            catch (e) { if (++bad > 3) { box.replaceChildren(el('p', 'muted', e.message)); return null; } await new Promise(done => setTimeout(done, 2000 * bad)); continue; }
            if (r.ok === false) { box.replaceChildren(el('p', 'av-error', r.message)); return null; }
            paint(box, r, parts, take);
            if (r.state !== 'running') return r;
        }
        return null;
    }
    /** Startet über start() und zeigt alles bis zum Ende in box. */
    async function follow(box, start, parts, take) {
        box.hidden = false; box.replaceChildren(el('p', 'muted ac-wait', 'Wird gestartet …'));
        const r = await start();
        if (!r.ok) { box.replaceChildren(el('p', 'av-error', r.message)); return null; }
        paint(box, r, parts, take);
        const end = r.state === 'running' ? await output(r.id, box, parts, take) : r;
        if (take && end) take.again = () => paint(box, end, parts, take);
        return end;
    }

    // ---------- Am Gerät ----------
    const inputsText = n => n === 1 ? '1 Eingabe' : `${n} Eingaben`;
    async function run(device, name, done) {
        const data = await get('Device', { agent: device });
        if (!data) return;
        const f = dialog('Skript ausführen', 'lb-m'), title = text => { f.head.replaceChildren(raw('span', null, text)); };
        f.d.dataset.noDraft = f.d.dataset.noDirty = ''; f.head.after(raw('small', 'muted', name || data.hostname));
        const back = button('Zurück', 'secondary', () => choose()); f.left(back);
        let picked = null;
        function choose() {
            title(bastionSay('Skript ausführen')); back.hidden = true; f.cancel.textContent = bastionSay('Abbrechen'); f.ok.textContent = bastionSay('Weiter'); f.ok.disabled = !picked; f.ok.onclick = () => fill(picked); f.say('');
            if (!data.scripts.length) { f.ok.hidden = true; f.content.replaceChildren(el('p', 'muted', 'Für dieses Betriebssystem gibt es noch kein freigegebenes Skript mit Einsatz „Job“.'), Object.assign(el('a', null, 'Zur Bibliothek'), { href: Page })); return; }
            const q = input('', { type: 'search', placeholder: 'Skript suchen …', label: 'Skript suchen' }), list = el('div', 'lb-picks'), none = el('p', 'muted', 'Kein Skript passt zur Suche.');
            const cards = data.scripts.map(s => {
                const b = el('button', 'lb-pick', el('span', null, raw('strong', null, s.name), s.description && raw('small', 'muted', s.description)), el('span', 'ac-tags', badge('outline', s.language), s.asking.inputs.length > 0 && badge('info', inputsText(s.asking.inputs.length))));
                b.type = 'button'; b.disabled = !!s.problem; if (s.problem) b.dataset.tip = s.problem;
                const on = () => { picked = s; f.ok.disabled = false; for (const c of cards) c.b.classList.toggle('on', c.s === s); };
                b.addEventListener('click', on); b.addEventListener('dblclick', () => fill(s)); b.classList.toggle('on', picked === s);
                return { b, s };
            });
            const draw = () => { let n = 0; for (const c of cards) { c.b.hidden = !finds(`${c.s.name}\n${c.s.description}\n${c.s.category}\n${c.s.language}`, q.value); if (!c.b.hidden) n++; } none.hidden = n > 0; };
            q.addEventListener('input', draw); list.append(...cards.map(c => c.b), none); draw();
            f.content.replaceChildren(el('label', 'dev-search', icon(Icons.search), q), list, el('p', 'muted fine', 'Hier stehen freigegebene Skripte mit Einsatz „Job“, die zum Betriebssystem passen.'));
            q.focus();
        }
        function fill(s) {
            title(s.name); back.hidden = false; f.cancel.textContent = bastionSay('Schließen'); f.ok.textContent = bastionSay('Ausführen'); f.ok.disabled = !data.online; f.say(data.online ? '' : 'Das Gerät ist gerade nicht verbunden.');
            const m = mask(s.asking), box = el('div', 'lb-box'); box.hidden = true;
            f.content.replaceChildren(...[s.description && raw('p', 'muted', s.description), m.count > 0 && m.box, el('p', 'muted fine', s.user ? `Läuft als angemeldeter Benutzer, höchstens ${s.seconds} Sekunden.` : `Läuft mit vollen Rechten, höchstens ${s.seconds} Sekunden.`), box].filter(Boolean));
            f.ok.onclick = async () => {
                const wrong = m.problem(); f.say(wrong); if (wrong) return;
                f.ok.disabled = back.disabled = true;
                await follow(box, () => post('Run', { agent: device, script: s.id, values: JSON.stringify(m.read()), wait: 0 }));
                f.ok.disabled = back.disabled = false; f.ok.textContent = bastionSay('Noch einmal ausführen'); done?.(); document.dispatchEvent(new CustomEvent('bastion:script', { detail: device }));
            };
        }
        choose();
    }
    document.addEventListener('click', e => { const b = e.target.closest('[data-script-run]'); if (b) { b.closest('details')?.removeAttribute('open'); run(b.dataset.scriptRun, b.dataset.name); } });
    /** Ein Lauf in einem eigenen Fenster. */
    async function show(id, name) {
        const f = dialog(name || 'Skript', 'lb-m'), box = el('div', 'lb-box'); f.head.translate = false; f.d.dataset.noDraft = f.d.dataset.noDirty = ''; f.ok.hidden = true; f.cancel.textContent = bastionSay('Schließen'); f.content.append(box);
        await output(id, box);
    }

    window.bastionScripts = { token, Page, Icons, Kinds, States, Stars, Dash, url, get, post, act, raw, badge, when, number, withIcon, named, dialog, code, jump, editor, mask, chooser, templates, view, pull, flat, paint, output, follow, run, show, inputsText, seconds };
})();
