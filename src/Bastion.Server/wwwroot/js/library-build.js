// Reiter „Anzeige“ im Skript-Fenster (ab 0.111.0): Eingabemaske für Jobs und Checks und das gestaltete Ergebnis, mit Vorschau.
//   bastionScriptEdit.builder(fassung, { changed, edit, name, last })  ändert fassung.mask und fassung.view, liefert { box, draw(), problem() }
(() => {
    'use strict';
    const { el, icon, iconButton, field, input, select } = window.bastionDom, K = window.bastionScripts, E = window.bastionScriptEdit, { Icons, Kinds, raw, get, withIcon } = K;
    const PartIcons = { status: Icons.ok, text: Icons.pen, big: 'M12 4l2.500 5 5.500.800-4 3.900 1 5.500-5-2.600-5 2.600 1-5.500-4-3.900 5.500-.800z', list: 'M9 6h11M9 12h11M9 18h11M4 6h.01M4 12h.01M4 18h.01', table: Icons.ui, bar: 'M4 8h16M4 8v0M4 16h9M4 12h13', heat: 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z', note: Icons.warn, head: 'M6 4v16M18 4v16M6 12h12', line: 'M4 12h16' };
    const Groups = [['Ergebnis', ['status', 'text', 'big', 'list', 'table', 'bar', 'heat', 'note']], ['Aufteilung', ['head', 'line']]];
    // Neutrales Beispiel, damit man sofort etwas sieht.
    const Sample = {
        data: { frei_gb: 8.4, belegt: 92, laufwerke: [{ name: 'C:', frei: 61, groesse: 238, belegt: 74 }, { name: 'D:', frei: 8.4, groesse: 100, belegt: 92 }] },
        view: [{ kind: 'status' }, { kind: 'big', from: 'frei_gb', title: 'Frei auf D:', unit: 'GB', warn: 10, bad: 5 }, { kind: 'bar', from: 'belegt', title: 'Belegt', unit: '%', max: 100, warn: 90, bad: 97 }, { kind: 'table', from: 'laufwerke', title: 'Laufwerke', columns: [{ key: 'name', title: 'Laufwerk', unit: '' }, { key: 'frei', title: 'Frei', unit: 'GB' }, { key: 'groesse', title: 'Größe', unit: 'GB' }] }],
    };
    const FieldKinds = { auto: 'Passend zum Typ', slider: 'Schieberegler', long: 'Mehrzeilig' }, num = i => i.value === '' ? null : Number(i.value);

    E.builder = (def, { changed, edit, name, last }) => {
        const box = el('div', 'lb-side'), maskBox = el('div', 'lb-side'), viewBox = el('div', 'lb-side');
        let part = 'view', chosen = null, chosenField = null, state = 'ok', data = null, wrong = '';
        const inputOf = m => def.inputs.find(i => i.name.toLowerCase() === m.input.toLowerCase()), strays = () => def.mask.filter(m => !inputOf(m)), missing = () => def.inputs.filter(i => !def.mask.some(m => m.input.toLowerCase() === i.name.toLowerCase()));
        const touch = () => { changed(); };
        const seg = E.segment([['view', 'Ergebnis'], ['mask', 'Eingabemaske']], part, v => { part = v; show(); }, 'Anzeige');
        const show = () => { maskBox.hidden = part !== 'mask'; viewBox.hidden = part !== 'view'; if (part === 'mask') drawMask(); else drawView(); };
        box.append(el('div', null, seg), viewBox, maskBox);

        /** Zeile zum Ziehen, Auswählen und Löschen. */
        function piece(list, x, d, text, more, on, pick, moved, bad) {
            const grip = el('span', 'lb-grip', icon(Icons.grip)), main = el('button', 'lb-piece-main', icon(d), text, more && raw('small', 'muted', more)), row = el('div', 'lb-part' + (on ? ' on' : '') + (bad ? ' wrong' : ''), edit && grip, main);
            main.type = 'button'; main.addEventListener('click', pick); row.part = x;
            if (edit) {
                row.append(iconButton(Icons.close, 'Entfernen', () => moved(null, x), 'small'));
                grip.addEventListener('pointerdown', e => window.bastionSortDrag({ start: e, item: row, items: [...list.children], scroll: list.closest('.modal-body'), done: ok => { if (ok) moved([...list.children].map(r => r.part)); } }));
                // Ohne Maus: Alt und Pfeil.
                main.addEventListener('keydown', e => { if (!e.altKey || !['ArrowUp', 'ArrowDown'].includes(e.key)) return; e.preventDefault(); const all = [...list.children].map(r => r.part), at = all.indexOf(x), to = at + (e.key === 'ArrowUp' ? -1 : 1); if (to < 0 || to >= all.length) return; all.splice(to, 0, all.splice(at, 1)[0]); moved(all); [...list.children].find(r => r.part === x)?.querySelector('.lb-piece-main')?.focus(); });
            }
            return row;
        }

        // ---------- Eingabemaske ----------
        function drawMask() {
            const list = el('div', 'lb-parts'), options = el('div'), preview = el('div', 'lb-box lb-preview'), lost = strays(), rest = missing(), change = () => { touch(); drawMask(); };
            const add = i => { const m = { input: i.name, label: '', hint: '', kind: 'auto', half: false, min: null, max: null }; def.mask = [...def.mask, m]; chosenField = m; change(); };
            if (chosenField && !def.mask.includes(chosenField)) chosenField = null;
            list.append(...def.mask.map(m => { const i = inputOf(m); return piece(list, m, Icons.into, raw('span', null, m.label || i?.label || m.input), i ? '' : bastionSay('gehört zu keiner Eingabe'), m === chosenField, () => { chosenField = m; drawMask(); }, (all, gone) => { def.mask = all ?? def.mask.filter(x => x !== gone); change(); }, !i); }));
            if (chosenField && edit) {
                const m = chosenField, i = inputOf(m), label = input(m.label, { max: 100, placeholder: i?.label }), hint = input(m.hint, { max: 300, placeholder: i?.hint }), kind = select(Object.entries(FieldKinds).filter(([k]) => k === 'auto' || k === 'slider' && i?.type === 'number' || k === 'long' && i?.type === 'text'), m.kind), belongs = select([...(i ? [] : [['', 'Bitte wählen …']]), ...(i ? [i] : []).concat(rest).map(x => [x.name, x.label])], i?.name ?? ''), low = E.numberField(m.min), high = E.numberField(m.max), half = E.toggle('Halbe Breite', m.half, v => { m.half = v; touch(); paint(); });
                const live = () => { m.label = label.value.trim(); m.hint = hint.value.trim(); m.min = num(low); m.max = num(high); touch(); paint(); };
                for (const x of [label, hint, low, high]) x.addEventListener('input', live);
                kind.addEventListener('change', () => { m.kind = kind.value; change(); }); belongs.addEventListener('change', () => { if (belongs.value) { m.input = belongs.value; change(); } });
                options.append(el('div', 'lb-box', el('h3', null, 'Feld'), field('Gehört zur Eingabe', belongs), field('Beschriftung', label, 'Leer = Anzeigename der Eingabe.'), field('Hinweis', hint), i && ['number', 'text'].includes(i.type) && field('Darstellung', kind), i?.type === 'number' && el('div', 'lb-2', field('Kleinster Wert', low), field('Größter Wert', high)), half));
            }
            const paint = () => { const m = K.mask({ inputs: def.inputs, mask: def.mask }); m.box.inert = true; preview.replaceChildren(def.inputs.length ? m.box : el('p', 'muted', 'Das Skript hat noch keine Eingaben.')); };
            paint();
            maskBox.replaceChildren(...[el('div', 'lb-line', el('p', 'muted', 'So fragt Bastion die Eingaben bei Jobs, Checks und „Skript ausführen“ ab. Jedes Feld gehört zu genau einer Eingabe. Ohne eigene Maske zeigt Bastion alle Eingaben untereinander.'), el('span', 'lb-sp'), edit && rest.length > 0 && withIcon(Icons.plus, 'Felder für alle Eingaben anlegen', 'secondary small', () => { def.mask = [...def.mask, ...missing().map(i => ({ input: i.name, label: '', hint: '', kind: 'auto', half: false, min: null, max: null }))]; change(); }), edit && def.mask.length > 0 && withIcon(Icons.bin, 'Leeren', 'secondary small', async () => { if (await bastionConfirm('Bastion zeigt dann wieder alle Eingaben untereinander.', { title: 'Eingabemaske leeren?', ok: 'Leeren', danger: true })) { def.mask = []; change(); } })),
                lost.length > 0 && el('p', 'notice warn-box', lost.length === 1 ? 'Ein Feld gehört zu keiner Eingabe. So lässt sich das Skript nicht speichern: Wähle eine Eingabe oder entferne das Feld.' : `${lost.length} Felder gehören zu keiner Eingabe. So lässt sich das Skript nicht speichern: Wähle je eine Eingabe oder entferne die Felder.`),
                def.mask.length > 0 && rest.length > 0 && el('p', 'notice info-box', 'Ohne Feld in der Maske: ', raw('span', null, rest.map(i => i.label).join(', ')), '. Sie stehen darunter als „Weitere Eingaben“.'),
                el('div', 'lb-ui', el('div', null, el('h4', null, 'Eingaben ohne Feld'), ...(rest.length ? rest.map(i => { const b = el('button', 'lb-part', icon(Icons.plus), raw('span', null, i.label)); b.type = 'button'; b.disabled = !edit; b.addEventListener('click', () => add(i)); return b; }) : [el('p', 'muted fine', def.inputs.length ? 'Alle Eingaben haben ein Feld.' : 'Lege sie im Reiter „Eingaben“ an.')])),
                    el('div', null, el('h4', null, 'Aufbau, zum Sortieren ziehen'), def.mask.length ? list : el('p', 'muted fine', 'Noch kein Feld.'), options), el('div', null, el('h4', null, 'Vorschau'), preview))].filter(Boolean));
        }

        // ---------- Ergebnis ----------
        const example = input('', { lines: 6, mono: true, label: 'Beispiel für die Ausgabe' }); example.dataset.noDirty = '';
        /** Aus den Rückgaben ein Beispiel bauen, solange nichts Besseres da ist. */
        function guess() {
            const o = {};
            for (const x of def.outputs) { const path = x.name.split('.'), leaf = path.pop(); let at = o; for (const p of path) at = at[p] = typeof at[p] === 'object' ? at[p] : {}; at[leaf] = { number: 42, bool: true, date: '2026-12-31' }[x.type] ?? bastionSay('Beispiel'); }
            // Listen stehen nur in der Anzeige, nicht bei den Rückgaben.
            for (const p of def.view) if (p.from && !p.from.includes('.') && !(p.from in o)) {
                const row = n => Object.fromEntries(p.columns.map((c, i) => [c.key, i ? 20 * n + 7 * i : `${bastionSay('Beispiel')} ${n}`]));
                o[p.from] = ['big', 'bar'].includes(p.kind) ? 42 : p.kind === 'list' ? p.columns.length ? row(1) : { [bastionSay('Beispiel')]: 42 } : [1, 2, 3].map(n => p.columns.length ? row(n) : { name: `${bastionSay('Beispiel')} ${n}`, wert: 20 * n });
            }
            return Object.keys(o).length ? o : structuredClone(Sample.data);
        }
        const use = d => { data = d; wrong = ''; example.value = JSON.stringify({ status: { ok: 'ok', warn: 'warning', bad: 'error' }[state], summary: bastionSay('So steht die kurze Meldung da.'), output: d }, null, 2); };
        const names = (d, before = '', deep = 0) => d && typeof d === 'object' && !Array.isArray(d) && deep < 3 ? Object.entries(d).flatMap(([k, v]) => [before + k, ...names(v, `${before}${k}.`, deep + 1)]) : [];
        const lists = () => names(data).filter(n => { const v = K.pull(data, n); return v && typeof v === 'object'; }), values = () => names(data).filter(n => { const v = K.pull(data, n); return v === null || typeof v !== 'object'; });
        function drawView() {
            if (!data) use(guess());
            const list = el('div', 'lb-parts'), options = el('div'), preview = el('div', 'lb-box lb-preview'), change = () => { touch(); drawView(); }, note = el('small', 'av-error', ''), scroll = example.scrollTop;
            if (chosen && !def.view.includes(chosen)) chosen = null;
            const add = (kind, at = def.view.length) => { const p = { kind, from: '', title: '', unit: '', text: '', max: null, warn: null, bad: null, columns: [] }, fit = ['list', 'table', 'heat'].includes(kind) ? lists()[0] : ['big', 'bar'].includes(kind) ? values().find(n => typeof K.pull(data, n) === 'number') ?? values()[0] : ''; p.from = fit ?? ''; if (kind === 'head') p.text = bastionSay('Überschrift'); def.view = def.view.toSpliced(at, 0, p); chosen = p; change(); };
            list.append(...def.view.map(p => piece(list, p, PartIcons[p.kind], el('span', null, Kinds[p.kind]), [p.from, p.title || p.text].filter(Boolean).join(' · '), p === chosen, () => { chosen = p; drawView(); }, (all, gone) => { def.view = all ?? def.view.filter(x => x !== gone); change(); }, ['big', 'bar'].includes(p.kind) && !p.from)));
            const palette = el('div', null, ...Groups.flatMap(([title, kinds]) => [el('h4', null, title), ...kinds.map(kind => {
                const b = el('button', 'lb-part', icon(PartIcons[kind]), el('span', null, Kinds[kind])); b.type = 'button'; b.disabled = !edit; b.draggable = edit; b.addEventListener('click', () => add(kind));
                b.addEventListener('dragstart', e => { e.dataTransfer.setData('application/x-lb', kind); e.dataTransfer.effectAllowed = 'copy'; }); return b;
            })]));
            const middle = el('div', null, el('h4', null, 'Aufbau, zum Sortieren ziehen'), def.view.length ? list : el('p', 'muted fine lb-empty', 'Klicke links auf einen Baustein oder zieh ihn hierher.'), options);
            const over = e => e.dataTransfer?.types.includes('application/x-lb');
            middle.addEventListener('dragover', e => { if (over(e)) { e.preventDefault(); middle.classList.add('over'); } }); middle.addEventListener('dragleave', e => { if (!middle.contains(e.relatedTarget)) middle.classList.remove('over'); });
            middle.addEventListener('drop', e => { if (!over(e)) return; e.preventDefault(); e.stopPropagation(); const at = [...list.children].findIndex(r => { const b = r.getBoundingClientRect(); return e.clientY < b.top + b.height / 2; }); add(e.dataTransfer.getData('application/x-lb'), at < 0 ? undefined : at); });
            if (chosen && edit) options.append(settings(chosen, () => { touch(); paint(); }, change));
            const paint = () => { note.textContent = wrong; preview.replaceChildren(def.view.length ? K.view(def.view, data, state, summary()) : el('p', 'muted', 'Ohne eigene Anzeige zeigt Bastion die Meldung, die Rückgaben und die Ausgabe untereinander.')); };
            const states = E.segment([['ok', 'OK'], ['warn', 'Warnung'], ['bad', 'Fehler']], state, v => { state = v; paint(); }, 'Vorschau');
            example.oninput = () => { try { const o = JSON.parse(example.value); data = o && typeof o.output === 'object' && o.output ? o.output : o; wrong = ''; } catch { wrong = bastionSay('Das ist noch kein gültiges JSON.'); } paint(); };
            example.onchange = () => { if (!wrong) drawView(); };
            viewBox.replaceChildren(el('div', 'lb-line', el('p', 'muted', 'So sieht das Ergebnis im Verlauf aus. Ohne eigene Anzeige zeigt Bastion Ausgabe und Rückgaben als Liste.'), el('span', 'lb-sp'), edit && withIcon(Icons.eye, 'Beispiel laden', 'secondary small', async () => { if (def.view.length && !await bastionConfirm('Dein jetziger Aufbau wird ersetzt.', { title: 'Beispiel laden?', ok: 'Ersetzen' })) return; def.view = Sample.view.map(p => ({ from: '', title: '', unit: '', text: '', max: null, warn: null, bad: null, columns: [], ...structuredClone(p) })); use(structuredClone(Sample.data)); chosen = def.view[1]; change(); }),
                edit && def.view.length > 0 && withIcon(Icons.bin, 'Leeren', 'secondary small', async () => { if (await bastionConfirm('Bastion zeigt dann wieder Ausgabe und Rückgaben als Liste.', { title: 'Anzeige leeren?', ok: 'Leeren', danger: true })) { def.view = []; change(); } })),
                el('div', 'lb-ui', palette, middle, el('div', null, el('div', 'lb-line', el('h4', null, 'Vorschau'), el('span', 'lb-sp'), states), preview)),
                el('details', 'lb-run-more', el('summary', 'muted fine', 'Beispiel für die Ausgabe ändern'), el('div', 'lb-side', el('p', 'muted fine', 'Die Vorschau nimmt diese Werte. Füge hier ein, was dein Skript ausgibt, dann stehen links seine Namen zur Wahl. Gespeichert wird das Beispiel nicht.'), example, note, last && el('div', null, withIcon(Icons.hist, 'Aus dem letzten Lauf übernehmen', 'secondary small', fromLast)))));
            viewBox.querySelector('details').open = opened; viewBox.querySelector('details').addEventListener('toggle', e => { opened = e.currentTarget.open; });
            example.scrollTop = scroll; paint();
        }
        let opened = false;
        const summary = () => { try { const o = JSON.parse(example.value); return typeof o.summary === 'string' ? o.summary : ''; } catch { return ''; } };
        async function fromLast() {
            const r = await get('Runs', { script: last, take: 20 }), run = r?.runs?.find(x => x.finished); if (!r) return;
            const full = run && await get('Output', { id: run.id, wait: 0 });
            if (!full?.result || typeof full.result !== 'object' || !Object.keys(full.result).length) { bastionToast('Der letzte Lauf hat keine Werte zurückgegeben.'); return; }
            use(full.result); drawView();
        }
        /** Einstellungen eines Bausteins. */
        function settings(p, live, change) {
            const pickFrom = (names, none) => { const s = select([['', none], ...names.map(n => [n, def.outputs.find(o => o.name.toLowerCase() === n.toLowerCase())?.label ? `${n} (${def.outputs.find(o => o.name.toLowerCase() === n.toLowerCase()).label})` : n])], ''); for (const o of [...s.options].slice(1)) o.translate = false; if (p.from && ![...s.options].some(o => o.value === p.from)) s.add(new Option(p.from, p.from)); s.value = p.from; s.addEventListener('change', () => { p.from = s.value; change(); }); return s; };
            const text = (key, max, label, hint, o = {}) => { const i = input(p[key], { max, ...o }); i.addEventListener('input', () => { p[key] = i.value; live(); }); return field(label, i, hint); };
            const number = (key, label, hint) => { const i = E.numberField(p[key]); i.step = 'any'; i.addEventListener('input', () => { p[key] = num(i); live(); }); return field(label, i, hint); };
            const limits = () => el('div', 'lb-2', number('warn', 'Gelb ab'), number('bad', 'Rot ab', 'Liegt Rot unter Gelb, sind kleine Werte schlecht.')), title = () => text('title', 100, 'Titel'), unit = () => text('unit', 20, 'Einheit');
            const box = el('div', 'lb-box', el('h3', null, Kinds[p.kind]));
            if (p.kind === 'status' || p.kind === 'line') box.append(el('p', 'muted fine', p.kind === 'status' ? 'Zeigt OK, Warnung oder Fehler.' : 'Trennt zwei Bereiche.'));
            if (p.kind === 'text') box.append(text('text', 500, 'Text', 'Leer = die kurze Meldung des Skripts. {name} setzt einen Wert ein.', { lines: 2 }));
            if (p.kind === 'note' || p.kind === 'head') box.append(text('text', 500, 'Text', null, { lines: p.kind === 'note' ? 3 : 0 }));
            if (p.kind === 'big' || p.kind === 'bar') box.append(field('Wert aus', pickFrom(values(), 'Bitte wählen …')), el('div', 'lb-2', title(), unit()), p.kind === 'bar' ? number('max', 'Voll bei', 'Leer = 100') : '', limits());
            if (p.kind === 'heat') box.append(field('Werte aus', pickFrom(lists(), 'Alles aus „output“')), el('div', 'lb-2', title(), unit()), number('max', 'Volle Farbe bei', 'Leer = der größte Wert'), limits(), columns(p, live, change, true));
            if (p.kind === 'list' || p.kind === 'table') box.append(field(p.kind === 'table' ? 'Liste aus' : 'Werte aus', pickFrom(lists(), 'Alles aus „output“')), title(), columns(p, live, change));
            return box;
        }
        function columns(p, live, change, heat) {
            const from = K.pull(data, p.from), rows = Array.isArray(from) ? from : from && typeof from === 'object' ? p.kind === 'list' ? [from] : Object.values(from).find(Array.isArray) ?? [from] : [], known = [...new Set(rows.slice(0, 20).flatMap(r => r && typeof r === 'object' ? Object.keys(r) : []))].filter(k => !p.columns.some(c => c.key === k));
            const list = el('div', 'lb-cols', ...p.columns.map(c => { const t = input(c.title, { max: 100, placeholder: c.key, label: 'Überschrift' }), u = input(c.unit, { max: 20, placeholder: 'Einheit', label: 'Einheit' }); t.addEventListener('input', () => { c.title = t.value; live(); }); u.addEventListener('input', () => { c.unit = u.value; live(); }); return el('div', null, raw('code', null, c.key), t, u, iconButton(Icons.close, 'Entfernen', () => { p.columns = p.columns.filter(x => x !== c); change(); }, 'small')); }));
            const add = select([['', p.columns.length ? 'Weitere hinzufügen …' : heat ? 'Erst den Namen, dann den Wert wählen …' : 'Alle, oder einzelne wählen …'], ...known.map(k => [k, k])], ''); for (const o of [...add.options].slice(1)) o.translate = false; add.addEventListener('change', () => { if (add.value) { p.columns = [...p.columns, { key: add.value, title: '', unit: '' }]; change(); } });
            return el('div', 'field', el('span', null, p.kind === 'list' ? 'Zeilen' : 'Spalten'), list, (known.length > 0 || !p.columns.length) && !(heat && p.columns.length > 1) && add);
        }
        return { box, draw: show, problem: () => { const lost = strays(); if (lost.length) { part = 'mask'; seg.set('mask'); show(); return lost.length === 1 ? 'Ein Feld der Eingabemaske gehört zu keiner Eingabe. Wähle eine aus oder entferne das Feld.' : `${lost.length} Felder der Eingabemaske gehören zu keiner Eingabe. Wähle je eine aus oder entferne die Felder.`; } return null; } };
    };
})();
