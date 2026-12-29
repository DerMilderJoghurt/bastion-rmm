// Bedingungen mit UND und ODER (ab 0.28.0 in den Zuweisungen, ab 0.76.0 auch in Check-Paketen): Felder, Gruppen, Vorschläge und Ziehen.
(() => {
    'use strict';
    const { toast, esc, ico } = window.bastionAssignments;
    const Icons = {
        plus: 'M12 5v14M5 12h14', trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', close: 'M6 6l12 12M18 6L6 18',
        grip: 'M9 5h.01M15 5h.01M9 12h.01M15 12h.01M9 19h.01M15 19h.01',
    };
    /**
     * o = { area: Element mit allen Bedingungen, data: Katalog, Kunden, Geräte …, canEdit, emptyText, roots(): oberste Gruppen, render(): alles neu zeichnen, changed(preview): etwas wurde geändert, host: Fenster, in dem die Bedingungen stehen }.
     * Jeder Block mit Bedingungen steckt in einem .asg-rule.
     */
    window.bastionConditions = ({ area, data, canEdit, emptyText, roots, render, changed, host, waits = true }) => {
        const fields = Object.fromEntries(data.catalog.fields.map(f => [f.key, f])), ops = data.catalog.operators, customers = data.customers;
        const sites = customers.flatMap(c => c.sites.map(s => ({ ...s, sub: c.name })));
        // Wer nur lesen darf, sieht dieselben Felder gesperrt.
        const picker = (box, items, selected, opts) => window.bastionAssignments.picker(box, items, selected, { ...opts, disabled: opts.disabled || !canEdit });
        const PickItems = { devicePick: data.devices, customerPick: customers, sitePick: sites };
        const scripts = data.conditionScripts || data.scripts || [];
        const names = new Map([...data.devices, ...customers, ...sites, ...data.rules, ...(data.customFields || []), ...scripts].map(x => [x.id, x.name]));
        const nameOf = id => names.get(id) || '(gelöscht)';
        const SuggestFields = new Set(data.catalog.fields.filter(f => f.suggest).map(f => f.key));
        /** Felder, deren Wert für sich nichts sagt (ab 0.71.0): Suchen geht nach dem Namen, unter dem Feld steht, wofür der Wert steht. */
        const Known = {
            id: { what: 'Gerät', items: data.devices.map(d => ({ value: d.id, name: d.name, sub: d.sub })) },
            customerNumber: { what: 'Kunde', items: customers.map(c => ({ value: c.number || '', name: c.name, sub: c.number ? null : 'keine Kundennummer hinterlegt' })) },
        };
        const meaning = (field, value) => { const v = (value || '').trim().toLowerCase(); return v ? Known[field].items.filter(i => i.value.toLowerCase() === v).map(i => field === 'id' && i.sub ? `${i.name} (${i.sub})` : i.name).join(', ') : ''; };
        function meaningText(node) {
            const value = (node.value || '').trim();
            if (!value) return `${Known[node.field].what} nach dem Namen suchen oder den Wert eintippen`;
            const name = meaning(node.field, value);
            return name ? `— ${name}` : ['eq', 'neq'].includes(node.cmp) ? `Kein ${Known[node.field].what} mit diesem Wert` : '';
        }
        /** crypto.randomUUID gibt es nur mit HTTPS. */
        function uuid() {
            const b = crypto.getRandomValues(new Uint8Array(16));
            b[6] = b[6] & 15 | 64; b[8] = b[8] & 63 | 128;
            const h = [...b].map(x => x.toString(16).padStart(2, '0')).join('');
            return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
        }
        let seq = 0;

        // ---------------- Stand ----------------
        // Im Editor merkt sich jeder Eintrag, wie er mit dem davor verknüpft ist. Gespeichert wird „and“, „or“ oder gemischt „mix“.
        function prepare(node) {
            node._id = ++seq;
            if (node.items) {
                node.items.forEach((c, i) => { c.join = i === 0 ? 'and' : node.op === 'mix' ? (c.join === 'or' ? 'or' : 'and') : node.op === 'or' ? 'or' : 'and'; prepare(c); });
                node.op = 'and';
            }
            return node;
        }
        function strip(node) {
            if (node.items) {
                const items = node.items.map(strip), joins = node.items.slice(1).map(c => c.join), mixed = new Set(joins).size > 1;
                if (mixed) items.slice(1).forEach((c, i) => { c.join = joins[i]; });
                return { op: mixed ? 'mix' : joins[0] || 'and', items };
            }
            const o = { field: node.field, cmp: node.cmp, value: node.value ?? '' };
            if (node.version != null) o.version = node.version;
            if (waits && fields[node.field]?.settles) o.wait = node.wait ?? DefaultWait;
            if (node.field === 'custom' && node.key) o.key = node.key;
            return o;
        }
        const emptyGroup = () => ({ op: 'and', items: [] });
        const known = n => n.items ? { ...n, items: n.items.filter(c => c && (c.items || fields[c.field])).map(known) } : n;

        function find(id) {
            const walk = (node, parent) => {
                if (node._id === id) return { node, parent };
                for (const c of node.items || []) { const r = walk(c, node); if (r) return r; }
                return null;
            };
            for (const root of roots()) { const hit = walk(root, null); if (hit) return hit; }
            return null;
        }
        const contains = (node, id) => node._id === id || (node.items || []).some(c => contains(c, id));

        // ---------------- Bedingungen ----------------
        const grouped = [...new Set(data.catalog.fields.map(f => f.group))];
        const fieldOptions = grouped.map(g => `<optgroup label="${esc(g)}">${data.catalog.fields.filter(f => f.group === g).map(f => `<option value="${esc(f.key)}" ${f.hint ? `data-find="${esc(f.hint)}"` : ''}>${esc(f.label)}</option>`).join('')}</optgroup>`).join('');
        // Bei diesen sagt der erste Wert, worum es geht, und der zweite, womit verglichen wird.
        const Named = { version: 'Version, z. B. 24.1', registry: 'Wert', used: 'Tage', path: '', script: '' };
        const DefaultWait = 60, Waits = [[0, 'sofort'], [5, 'nach 5 Minuten'], [15, 'nach 15 Minuten'], [30, 'nach 30 Minuten'], [60, 'nach 1 Stunde'], [240, 'nach 4 Stunden'], [1440, 'nach 1 Tag'], [10080, 'nach 7 Tagen']];
        const Hours = [[1, 'jede Stunde'], [4, 'alle 4 Stunden'], [12, 'alle 12 Stunden'], [24, 'jeden Tag'], [168, 'jede Woche'], [720, 'alle 30 Tage']];
        const pickOf = (list, value, text) => (list.some(x => x[0] === value) ? list : [...list, [value, text(value)]].sort((a, b) => a[0] - b[0])).map(([v, t]) => `<option value="${v}" ${v === value ? 'selected' : ''}>${t}</option>`).join('');
        const customFields = data.customFields || [];
        const CustomKinds = { number: 'number', bool: 'bool', list: 'choice', date: 'date' };
        const customOf = node => customFields.find(c => c.id === node.key);
        // Filterart einer Bedingung; bei eigenen Feldern nach dem Typ des gewählten Felds.
        function kindOf(node) {
            const f = fields[node.field];
            if (!f) return 'text';
            if (f.kind !== 'custom') return f.kind;
            const c = customOf(node);
            return c ? CustomKinds[c.type] || 'text' : 'text';
        }
        function opsFor(node) { return ops[kindOf(node)] || []; }
        const newCondition = () => Object.assign(prepare({ field: 'name', cmp: 'eq', value: '' }), { join: 'and' });
        const newGroup = () => Object.assign(prepare(emptyGroup()), { join: 'and' });

        // --- Zeitfenster: Wochentage als Knöpfe, dazu von und bis ---
        const Days = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'], AnyTime = '1234567|22:00|06:00';
        function timeParts(value) { const [days = '', from = '', to = ''] = String(value || AnyTime).split('|'); return { days, from, to }; }
        function timeInput(node, dis) {
            const t = timeParts(node.value);
            return `<div class="asg-time" data-time><span class="asg-days" role="group" aria-label="Wochentage">${Days.map((d, i) => `<button type="button" class="${t.days.includes(i + 1) ? 'on' : ''}" data-day="${i + 1}" aria-pressed="${t.days.includes(i + 1)}" ${dis}>${d}</button>`).join('')}</span>
                <input type="time" class="asg-in" data-k="from" value="${esc(t.from)}" aria-label="von" ${dis} /> <span class="muted">bis</span> <input type="time" class="asg-in" data-k="to" value="${esc(t.to)}" aria-label="bis" ${dis} />
                <span class="muted fine">${t.from === t.to ? 'ganztägig' : t.from > t.to ? 'bis zum nächsten Morgen' : ''}</span></div>`;
        }
        const timeText = value => {
            const t = timeParts(value), list = [...t.days].map(d => Days[d - 1]);
            const days = t.days.length === 7 ? 'täglich' : t.days.length > 2 && '1234567'.includes(t.days) ? `${list[0]} bis ${list.at(-1)}` : list.join(', ');
            return t.from === t.to ? `${days}, ganztägig` : `${days}, ${t.from} bis ${t.to} Uhr`;
        };

        function valueInput(node) {
            const f = fields[node.field];
            const op = opsFor(node).find(o => o.key === node.cmp);
            const dis = canEdit ? '' : 'disabled';
            if (!f) return '';
            const kind = kindOf(node);
            if (f.kind === 'script') {
                const list = scripts, gone = node.value && !list.some(s => s.id === node.value);
                return `<select class="select asg-in" data-k="value" ${dis}><option value="">Skript wählen</option>${gone ? `<option value="${esc(node.value)}" selected>${esc(nameOf(node.value))}</option>` : ''}${list.map(s => `<option value="${esc(s.id)}" ${s.id === node.value ? 'selected' : ''}>${esc(s.name)}</option>`).join('')}</select>
                    <select class="select asg-in asg-version" data-k="version" aria-label="Wie oft das Skript läuft" ${dis}>${pickOf(Hours, +node.version || 24, h => `alle ${h} Stunden`)}</select>`;
            }
            if (f.kind in Named) {
                return `<input type="text" class="asg-in" data-k="value" value="${esc(node.value)}" placeholder="${esc(f.placeholder)}" ${f.suggest ? 'data-suggest' : ''} ${dis} autocomplete="off" />` +
                    (op && op.needsValue ? `<input type="text" class="asg-in asg-version" data-k="version" value="${esc(node.version)}" placeholder="${Named[f.kind]}" ${f.kind === 'used' ? 'inputmode="numeric"' : ''} ${dis} />` : '');
            }
            if (f.kind === 'pick') return `<div class="asg-picker asg-in-pick" data-pick></div>`;
            if (f.kind === 'time') return timeInput(node, dis);
            if (op && !op.needsValue) return '<span class="asg-in asg-novalue"></span>';
            if (f.kind === 'custom' && !customOf(node)) return '<span class="asg-in asg-novalue"></span>';
            if (kind === 'choice' && op && !op.multi) {
                const c = customOf(node);
                return `<select class="select asg-in" data-k="value" ${dis}><option value="">Bitte wählen</option>${c.options.map(o => `<option ${o === node.value ? 'selected' : ''}>${esc(o)}</option>`).join('')}</select>`;
            }
            if (kind === 'date') return `<input type="date" class="asg-in" data-k="value" value="${esc(node.value)}" ${dis} />`;
            if (kind === 'number' || kind === 'percent') {
                const input = `<input type="text" inputmode="decimal" class="asg-in" data-k="value" value="${esc(node.value)}" placeholder="${esc(f.placeholder && f.kind !== 'custom' ? f.placeholder : 'Zahl')}" ${dis} autocomplete="off" />`;
                return f.unit ? `<span class="asg-with-unit">${input}<span class="muted">${esc(f.unit)}</span></span>` : input;
            }
            if (f.kind === 'enum' || f.kind === 'level' || f.kind === 'class' && !op?.multi) {
                return `<select class="select asg-in" data-k="value" ${dis}><option value="">Bitte wählen</option>${(f.choices || f.options.map(o => ({ value: o, label: o }))).map(o => `<option value="${esc(o.value)}" ${o.value === node.value ? 'selected' : ''}>${esc(o.label)}</option>`).join('')}</select>`;
            }
            if (kind === 'bool') {
                return `<select class="select asg-in" data-k="value" ${dis}><option value="true" ${node.value !== 'false' ? 'selected' : ''}>Ja</option><option value="false" ${node.value === 'false' ? 'selected' : ''}>Nein</option></select>`;
            }
            if (f.kind === 'rule') {
                const opts = data.rules.map(r => `<option value="${esc(r.id)}" ${r.id === node.value ? 'selected' : ''}>${esc(r.name)}</option>`).join('');
                const missing = node.value && !data.rules.some(r => r.id === node.value) ? '<option value="" selected>(gelöschte Zuweisung)</option>' : '';
                return `<select class="select asg-in" data-k="value" ${dis}><option value="">Zuweisung wählen</option>${missing}${opts}</select>`;
            }
            if (op && op.multi) {
                // Mehrere Werte: Chips mit ×, Eingabe dahinter, Vorschläge darunter.
                const values = splitValues(node.value);
                return `<div class="asg-chips ${canEdit ? '' : 'disabled'}" data-chips ${TagFields.has(node.field) ? 'data-tags' : ''} ${Known[node.field] ? `data-known="${node.field}"` : ''}>
                    ${values.map(v => chipHtml(v, TagFields.has(node.field), node.field)).join('')}
                    <input type="text" class="asg-chip-input" placeholder="${['ip', 'port'].includes(f.kind) ? esc(f.placeholder) : `${esc(f.label)} tippen zum Filtern …`}" ${SuggestFields.has(node.field) || f.kind === 'class' ? 'data-suggest' : ''} ${dis} autocomplete="off" />
                    <input type="hidden" class="asg-in" data-k="value" value="${esc(values.join(', '))}" />
                </div>`;
            }
            const ph = f.placeholder ? f.placeholder + ' …' : '';
            const input = `<input type="text" class="asg-in" data-k="value" value="${esc(node.value)}" placeholder="${esc(ph)}" ${SuggestFields.has(node.field) ? 'data-suggest' : ''} ${dis} autocomplete="off" />`;
            return Known[node.field] ? `<div class="asg-known">${input}<small data-known-as>${esc(meaningText(node))}</small></div>` : input;
        }

        const TagFields = new Set(['tags', 'customerTags']);
        function splitValues(v) {
            const seen = new Set();
            return String(v ?? '').split(/[,;]/).map(x => x.trim()).filter(x => x && !seen.has(x.toLowerCase()) && seen.add(x.toLowerCase()));
        }
        function chipHtml(v, tag, field) { const name = Known[field] && meaning(field, v); return `<span class="tag" ${tag ? `data-tag-name="${esc(v)}"` : ''} ${name ? `title="${esc(v)}"` : ''} data-chip="${esc(v)}">${name ? `${field === 'id' ? '' : `${esc(v)} `}<b>${esc(name)}</b>` : esc(v)}${canEdit ? `<button type="button" data-chip-remove aria-label="${esc(v)} entfernen">×</button>` : ''}</span>`; }
        // Werte eines Chip-Felds setzen und wie eine normale Eingabe melden.
        function setChips(box, values) {
            const hidden = box.querySelector('input.asg-in');
            hidden.value = values.join(', ');
            box.querySelectorAll('[data-chip]').forEach(c => c.remove());
            box.querySelector('.asg-chip-input').insertAdjacentHTML('beforebegin', values.map(v => chipHtml(v, box.hasAttribute('data-tags'), box.dataset.known)).join(''));
            hidden.dispatchEvent(new Event('change', { bubbles: true }));
        }
        function addChip(input, v) {
            const box = input.closest('[data-chips]');
            const values = splitValues(box.querySelector('input.asg-in').value);
            // Geräteklassen gibt es nur diese, ein angefangenes Wort zählt nicht.
            const field = fields[find(+input.closest('[data-node]').dataset.node)?.node.field], real = x => field?.kind === 'class' ? field.options.find(o => o.toLowerCase() === x.toLowerCase()) : x;
            for (const x of splitValues(v).map(real).filter(Boolean)) if (!values.some(y => y.toLowerCase() === x.toLowerCase())) values.push(x);
            input.value = '';
            setChips(box, values);
            input.focus();
        }

        function renderCondition(node) {
            const dis = canEdit ? '' : 'disabled', f = fields[node.field];
            const opOptions = opsFor(node).map(o => `<option value="${esc(o.key)}" ${o.key === node.cmp ? 'selected' : ''}>${esc(o.label)}</option>`).join('');
            return `<div class="asg-cond ${f?.kind === 'time' ? 'wide-value' : ''}">
                ${canEdit ? `<span class="asg-grip" data-grip title="Ziehen zum Verschieben">${ico(Icons.grip)}</span>` : '<span></span>'}
                <select class="select asg-in" data-k="field" ${dis}>${fieldOptions.replace(`value="${esc(node.field)}"`, m => m + ' selected')}</select>
                ${node.field === 'custom' ? (customFields.length
                    ? `<select class="select asg-in" data-k="key" ${dis}>${customOf(node) ? '' : '<option value="" selected>Feld wählen</option>'}${customFields.map(c => `<option value="${esc(c.id)}" ${c.id === node.key ? 'selected' : ''}>${esc(c.name)}</option>`).join('')}</select>`
                    : '<span class="asg-in asg-novalue muted fine">Noch keine eigenen Felder angelegt (Einstellungen).</span>') : ''}
                <select class="select asg-in" data-k="cmp" ${dis}>${opOptions}</select>
                ${valueInput(node)}
                ${canEdit ? `<button type="button" class="icon-button danger" data-del data-tip="Bedingung löschen">${ico(Icons.trash)}</button>` : ''}
                ${f?.hint || waits && f?.settles ? `<div class="asg-more muted fine">${waits && f.settles ? `<label>Zählt, wenn es so bleibt: <select class="select asg-in" data-k="wait" ${dis}>${pickOf(Waits, node.wait ?? DefaultWait, m => `nach ${m} Minuten`)}</select></label>` : ''}${f.hint ? `<span>${esc(f.hint)}</span>` : ''}</div>` : ''}
            </div>`;
        }

        /** UND bindet stärker: Zusammengehöriges bekommt einen Rahmen, sobald in der Gruppe auch ein ODER steht. */
        function framed(items) {
            const parts = [];
            items.forEach((c, i) => { if (i === 0 || c.join === 'or') parts.push([]); parts.at(-1).push(c); });
            const frames = new Map();
            if (parts.length > 1) for (const p of parts) if (p.length > 1) p.forEach((c, i) => frames.set(c, 'part ' + (i === 0 ? 'part-first' : i === p.length - 1 ? 'part-last' : 'part-mid')));
            return frames;
        }
        function renderLine(node, i, frame, root) {
            const join = i > 0 ? `<button type="button" class="asg-join-button ${node.join}" data-join ${canEdit ? '' : 'disabled'} data-tip="${node.join === 'or' ? 'Umschalten auf UND' : 'Umschalten auf ODER'}">${node.join === 'or' ? 'ODER' : 'UND'}</button>` : root ? '<span class="asg-if">Wenn</span>' : '';
            return `<div class="asg-line ${frame || ''}" data-node="${node._id}"><div class="asg-join">${join}</div>${node.items ? renderGroup(node) : renderCondition(node)}</div>`;
        }
        function renderGroup(node, root = false) {
            const frames = framed(node.items);
            return `<div class="asg-group ${root ? 'root' : ''}" data-group="${node._id}">
                ${root ? '' : `<div class="asg-group-head">${canEdit ? `<span class="asg-grip" data-grip title="Gruppe ziehen zum Verschieben">${ico(Icons.grip)}</span>` : ''}<strong>Gruppe</strong> <span class="muted fine">gehört zusammen, wie in Klammern</span>
                    ${canEdit ? `<button type="button" class="icon-button asg-group-del" data-del data-tip="Gruppe löschen">${ico(Icons.close)}</button>` : ''}</div>`}
                <div class="asg-items" data-items="${node._id}">
                    ${node.items.map((c, i) => renderLine(c, i, frames.get(c), root)).join('') || `<p class="muted fine asg-empty">${root ? emptyText : `Noch leer.${canEdit ? ' Füge etwas hinzu oder zieh es hierher.' : ''}`}</p>`}
                </div>
                ${canEdit ? `<div class="asg-group-foot">
                    <button type="button" class="button small asg-add" data-add="cond">${ico(Icons.plus)} Bedingung</button>
                    <button type="button" class="button small secondary" data-add="group">${ico(Icons.plus)} Gruppe</button>
                </div>` : ''}
            </div>`;
        }

        // --- Auswahlfelder der Bedingungen zum Tippen und Suchen (Feld, Vergleich, eigenes Feld, Auswahlwerte) ---
        // Die eigentliche <select> bleibt (versteckt) im Baum, damit Auswertung und Speichern unverändert bleiben.
        function enhance() {
            area.querySelectorAll('select.asg-in:not([data-combo])').forEach(sel => {
                window.bastionCombo(sel, {
                    skip: o => o.value === '' && o.text.startsWith('('),
                    // Gleicher Wert: weiter zum nächsten Eingabefeld der Bedingung.
                    onSame: input => {
                        const row = input.closest('.asg-cond');
                        const all = row ? [...row.querySelectorAll('.asg-combo-input, input.asg-in, .asg-picker-input')] : [];
                        all[all.indexOf(input) + 1]?.focus();
                    },
                });
            });
            area.querySelectorAll('[data-pick]:not([data-ready])').forEach(box => {
                box.dataset.ready = '1';
                const node = find(+box.closest('[data-node]').dataset.node).node, items = PickItems[node.field];
                const chosen = new Set(splitValues(node.value));
                // Gelöschte bleiben sichtbar, damit man sie entfernen kann.
                const all = [...items, ...[...chosen].filter(id => !items.some(i => i.id === id)).map(id => ({ id, name: '(gelöscht)' }))];
                const draw = () => picker(box, all, chosen, { single: node.cmp === 'eq' || node.cmp === 'neq', placeholder: `${fields[node.field].placeholder} …`, onChange() { node.value = [...chosen].join(', '); draw(); box.querySelector('.asg-picker-input')?.focus(); changed(); } });
                draw();
            });
        }
        // Fokus auf ein Feld einer Bedingung; bei Auswahlfeldern auf das Suchfeld.
        function focusK(node, k) {
            const line = area.querySelector(`[data-node="${node._id}"]`), el = line?.querySelector(`[data-k="${k}"]`) || (k === 'value' ? line?.querySelector('.asg-picker-input, [data-day]') : null);
            (el?.closest('.asg-combo')?.querySelector('.asg-combo-input') || el?.closest('[data-chips]')?.querySelector('.asg-chip-input') || el)?.focus();
        }
        /** Nur die eine Bedingung neu zeichnen, damit der Rest stehen bleibt. */
        function redraw(node) {
            area.querySelector(`[data-node="${node._id}"] > .asg-cond`).outerHTML = renderCondition(node);
            enhance();
        }

        area.addEventListener('click', async e => {
            if (!canEdit) return;
            const day = e.target.closest('[data-day]');
            if (day) {
                const node = find(+day.closest('[data-node]').dataset.node).node, t = timeParts(node.value), d = day.dataset.day;
                const days = t.days.includes(d) ? t.days.replace(d, '') : [...t.days, d].sort().join('');
                if (!days) { toast('Mindestens ein Tag muss bleiben.', 'info'); return; }
                node.value = `${days}|${t.from}|${t.to}`;
                redraw(node);
                area.querySelector(`[data-node="${node._id}"] [data-day="${d}"]`).focus();
                changed();
                return;
            }
            const add = e.target.closest('[data-add]');
            if (add) {
                const node = add.dataset.add === 'group' ? newGroup() : newCondition();
                const into = find(+add.closest('[data-group]').dataset.group).node;
                // Wer eine reine ODER-Liste baut, will wohl so weitermachen.
                if (into.items.length > 1 && into.items.slice(1).every(c => c.join === 'or')) node.join = 'or';
                into.items.push(node);
                render();
                changed(!node.items);
                if (!node.items) focusK(node, 'field');
                return;
            }
            const line = e.target.closest('[data-node]'), hit = line && find(+line.dataset.node);
            if (!hit) return;
            if (e.target.closest('[data-join]')) {
                hit.node.join = hit.node.join === 'or' ? 'and' : 'or';
                render(); changed();
                area.querySelector(`[data-node="${hit.node._id}"] > .asg-join [data-join]`)?.focus();
            } else if (e.target.closest('[data-del]')) {
                const inside = hit.node.items?.length;
                if (!await bastionConfirm(hit.node.items ? inside ? `Ihre ${inside === 1 ? 'Bedingung fällt' : `${inside} Bedingungen fallen`} beim Speichern mit weg.` : '' : 'Das gilt, sobald du speicherst.', { title: hit.node.items ? 'Gruppe löschen?' : 'Bedingung löschen?', ok: 'Löschen', danger: true })) return;
                hit.parent.items.splice(hit.parent.items.indexOf(hit.node), 1);
                render(); changed();
            }
        });
        function onEdit(e) {
            const input = e.target.closest('.asg-in');
            if (!input?.dataset.k) return;
            const hit = find(+input.closest('[data-node]').dataset.node);
            if (!hit) return;
            const node = hit.node, k = input.dataset.k;
            if (k === 'from' || k === 'to') {
                if (!input.value) return;
                const t = { ...timeParts(node.value), [k]: input.value };
                node.value = `${t.days}|${t.from}|${t.to}`;
                input.closest('[data-time]').querySelector('.fine').textContent = t.from === t.to ? 'ganztägig' : t.from > t.to ? 'bis zum nächsten Morgen' : '';
                changed();
                return;
            }
            const was = node[k];
            node[k] = k === 'wait' ? +input.value : input.value;
            const known = k === 'value' && input.closest('.asg-known')?.querySelector('[data-known-as]');
            if (known) known.textContent = meaningText(node);
            if (k === 'field' || k === 'key') {
                // Neues Feld: ersten passenden Vergleich wählen, Wert leeren.
                if (k === 'field') node.key = node.field === 'custom' ? customFields[0]?.id : undefined;
                node.cmp = opsFor(node)[0]?.key || 'eq';
                node.value = kindOf(node) === 'bool' ? 'true' : kindOf(node) === 'time' ? AnyTime : '';
                node.version = fields[node.field]?.kind in Named ? fields[node.field].kind === 'script' ? '24' : '' : undefined;
                node.wait = undefined;
                redraw(node);
                focusK(node, k === 'field' && node.field === 'custom' ? 'key' : 'cmp');
            } else if (k === 'cmp') {
                if (fields[node.field]?.kind in Named && node.version === undefined) node.version = '';
                // Wechsel zwischen „ist gleich“ (Auswahl) und „ist eines von“ (Text) bei Auswahlfeldern: Wert passt nicht mehr.
                if (kindOf(node) === 'choice' && was !== node.cmp) node.value = '';
                if (['pick', 'class'].includes(kindOf(node)) && (node.cmp === 'eq' || node.cmp === 'neq')) node.value = splitValues(node.value)[0] || '';
                redraw(node);
                focusK(node, 'value');
            }
            changed();
        }
        area.addEventListener('change', onEdit);
        area.addEventListener('input', e => { if (e.target.matches('input.asg-in')) onEdit(e); });

        // ---------------- In Worten ----------------
        function describe(n) {
            const f = fields[n.field], op = opsFor(n).find(o => o.key === n.cmp);
            if (!f) return 'unbekannte Bedingung';
            const label = f.kind === 'custom' ? customOf(n)?.name || 'Eigenes Feld' : f.label;
            if (f.kind === 'path') return `${label} „${n.value}“ ${op?.label || ''}`;
            if (f.kind === 'registry') return `${label} „${n.value}“ ${op?.label || ''}${op?.needsValue ? ` „${n.version || '?'}“` : ''}`;
            if (f.kind === 'used') return n.cmp === 'used' ? `„${n.value}“ in den letzten ${n.version || '?'} Tagen benutzt` : `„${n.value}“ seit ${n.version || '?'} Tagen nicht benutzt`;
            if (f.kind === 'percent') return `${label}: ${n.cmp === 'neq' ? 'nicht bei' : 'bei'} ${n.value || '?'} % der Geräte`;
            if (f.kind === 'script') return `Skript ${n.value ? `„${nameOf(n.value)}“` : '…'} ${op?.label || ''}`;
            if (f.kind === 'version') return `„${n.value}“ ${op?.label || ''}${op?.needsValue ? ` ${n.version || '?'}` : ''}`;
            if (op && !op.needsValue) return `${label} ${op.label}`;
            let values;
            if (f.kind === 'time') return `${label} ${op.label} ${timeText(n.value)}`;
            if (f.kind === 'pick') values = splitValues(n.value).map(nameOf);
            else if (f.kind === 'rule') values = n.value ? [nameOf(n.value)] : [];
            else if (kindOf(n) === 'bool') return `${label}: ${n.value === 'false' ? 'Nein' : 'Ja'}`;
            else if (Known[n.field]) values = (op?.multi ? splitValues(n.value) : [n.value]).filter(v => v).map(v => { const name = meaning(n.field, v); return name ? n.field === 'id' ? name : `${v} (${name})` : v; });
            else values = (op?.multi ? splitValues(n.value) : [n.value]).filter(v => v).map(v => f.choices?.find(c => c.value === v)?.label || v);
            return `${label} ${op?.label || ''} ${values.length ? values.slice(0, 4).map(v => `„${v}“`).join(', ') + (values.length > 4 ? ` und ${values.length - 4} weitere` : '') : '…'}${f.unit ? ` ${f.unit}` : ''}`;
        }
        function groupText(items) {
            const parts = [];
            items.filter(c => !c.items || c.items.length).forEach((c, i) => { if (i === 0 || c.join === 'or') parts.push([]); parts.at(-1).push(c.items && c.items.length > 1 ? `(${groupText(c.items)})` : c.items ? groupText(c.items) : describe(c)); });
            return parts.map(p => p.length > 1 && parts.length > 1 ? `(${p.join(' und ')})` : p.join(' und ')).join(' oder ');
        }

        // --- Vorschläge beim Tippen: passende Werte aus den Geräten (Software, Dienste, Rollen, Betriebssysteme …) ---
        const sg = document.createElement('div');
        sg.className = 'asg-suggest';
        sg.hidden = true;
        sg.setAttribute('role', 'listbox');
        (host || document.body).append(sg);
        if (host) sg.style.position = 'fixed';
        let sgInput = null, sgItems = [], sgActive = -1, sgRun = 0, sgTimer = 0;
        function sgPlace() {
            if (!sgInput) return;
            const r = (sgInput.closest('[data-chips]') || sgInput).getBoundingClientRect();
            sg.style.left = (r.left + (host ? 0 : window.scrollX)) + 'px';
            sg.style.top = (r.bottom + (host ? 0 : window.scrollY) + 4) + 'px';
            sg.style.minWidth = r.width + 'px';
        }
        function sgClose() { sg.hidden = true; sgInput = null; sgItems = []; sgActive = -1; }
        function sgDraw() {
            if (!sgInput || !sgItems.length) { sg.hidden = true; return; }
            const q = sgQuery(sgInput).toLowerCase();
            sg.innerHTML = sgItems.map((v, n) => {
                const mark = t => { const i = q ? t.toLowerCase().indexOf(q) : -1; return i < 0 ? esc(t) : esc(t.slice(0, i)) + '<mark>' + esc(t.slice(i, i + q.length)) + '</mark>' + esc(t.slice(i + q.length)); };
                // Bei Kennungen steht der Name vorn, eingetragen wird der Wert.
                const text = v.name ? `${mark(v.name)}<small>${[v.value, v.sub].filter(Boolean).map(mark).join(' · ')}</small>` : mark(v);
                return `<button type="button" class="${n === sgActive ? 'active' : ''}" data-n="${n}" role="option" ${v.name && !v.value ? 'disabled' : ''}>${text}</button>`;
            }).join('');
            sgPlace();
            sg.hidden = false;
        }
        // Bei „ist eines von“ zählt nur der Teil nach dem letzten Komma.
        function sgMulti(input) {
            if (input.closest('[data-chips]')) return false;
            const node = find(+input.closest('[data-node]').dataset.node)?.node;
            return !!(node && opsFor(node).find(o => o.key === node.cmp)?.multi);
        }
        function sgQuery(input) { const v = input.value; return sgMulti(input) ? v.slice(v.lastIndexOf(',') + 1).trim() : v.trim(); }
        async function sgLoad(input) {
            const node = find(+input.closest('[data-node]').dataset.node)?.node;
            if (!node) return;
            const mine = ++sgRun;
            if (Known[node.field]) {
                const words = sgQuery(input).toLowerCase().split(/\s+/).filter(Boolean), taken = new Set(splitValues(input.closest('[data-chips]')?.querySelector('input.asg-in').value).map(x => x.toLowerCase()));
                const exact = !input.closest('[data-chips]') && !!meaning(node.field, input.value);
                // Steht schon ein bekannter Wert im Feld, zeigt der Klick alle zur Auswahl.
                sgItems = Known[node.field].items.filter(i => (exact || words.every(w => `${i.name} ${i.sub || ''} ${i.value}`.toLowerCase().includes(w))) && !taken.has(i.value.toLowerCase())).slice(0, 50);
                sgActive = -1; sgDraw(); return;
            }
            if (fields[node.field]?.kind === 'class') {
                const q = sgQuery(input).toLowerCase(), taken = splitValues(input.closest('[data-chips]')?.querySelector('input.asg-in').value);
                sgItems = fields.class.options.filter(o => o.toLowerCase().includes(q) && !taken.includes(o));
                sgActive = -1; sgDraw(); return;
            }
            const params = new URLSearchParams({ handler: 'Suggest', field: node.field, q: input.value });
            if (node.key) params.set('key', node.key);
            const res = await fetch(location.pathname + '?' + params, { headers: { Accept: 'application/json' } }).catch(() => null);
            const list = res && res.ok ? await res.json() : [];
            if (mine !== sgRun || sgInput !== input) return;
            const q = sgQuery(input).toLowerCase();
            const chosen = new Set(splitValues(input.closest('[data-chips]')?.querySelector('input.asg-in').value).map(x => x.toLowerCase()));
            sgItems = list.filter(v => v.toLowerCase() !== q && !chosen.has(v.toLowerCase())).slice(0, 50);
            sgActive = -1;
            sgDraw();
        }
        function sgPick(n) {
            const input = sgInput, v = sgItems[n]?.name ? sgItems[n].value : sgItems[n];
            if (!input || v == null || v === '') return;
            if (input.closest('[data-chips]')) {
                sgClose();
                addChip(input, v);
                sgInput = input;
                sgLoad(input);
                return;
            }
            if (sgMulti(input)) {
                const parts = input.value.split(',').map(x => x.trim()).filter(Boolean);
                if (!input.value.trim().endsWith(',')) parts.pop();
                parts.push(v);
                input.value = parts.join(', ');
            } else input.value = v;
            input.dispatchEvent(new Event('input', { bubbles: true }));
            sgClose();
            input.focus();
        }
        // Der Fokus allein öffnet nichts, nur Klick, Pfeil nach unten oder Tippen.
        function sgOpen(input) { if (!input || !canEdit) return; sgInput = input; sgLoad(input); }
        area.addEventListener('click', e => {
            if (e.target.closest('[data-chip-remove]')) return;
            const input = e.target.closest('input[data-suggest]') || e.target.closest('[data-chips]')?.querySelector('input[data-suggest]');
            if (input && (sg.hidden || sgInput !== input)) sgOpen(input);
        });
        area.addEventListener('input', e => {
            const input = e.target.closest('input[data-suggest]');
            if (!input) return;
            sgInput = input;
            clearTimeout(sgTimer);
            sgTimer = setTimeout(() => sgLoad(input), 120);
        });
        area.addEventListener('focusout', e => { if (e.target === sgInput) setTimeout(() => { if (document.activeElement !== sgInput) sgClose(); }, 150); });
        area.addEventListener('keydown', e => {
            if (e.key === 'ArrowDown' && e.target.matches('input[data-suggest]') && (sg.hidden || e.target !== sgInput)) { e.preventDefault(); sgOpen(e.target); return; }
            if (!sgInput || e.target !== sgInput || sg.hidden) return;
            if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault();
                sgActive = (sgActive + (e.key === 'ArrowDown' ? 1 : -1) + sgItems.length + 1) % (sgItems.length + 1);
                if (sgActive === sgItems.length) sgActive = -1;
                sgDraw();
                sg.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
            } else if (e.key === 'Enter' && sgActive >= 0) { e.preventDefault(); sgPick(sgActive); }
            else if (e.key === 'Escape') sgClose();
        });
        sg.addEventListener('mousedown', e => { e.preventDefault(); const b = e.target.closest('[data-n]'); if (b) sgPick(+b.dataset.n); });
        window.addEventListener('resize', sgPlace);
        window.addEventListener('scroll', sgPlace, true);

        // --- Chip-Felder („ist eines von“): Enter oder Komma übernimmt, Rücktaste entfernt den letzten Wert ---
        area.addEventListener('keydown', e => {
            const input = e.target.closest('.asg-chip-input');
            if (!input) return;
            if ((e.key === 'Enter' || e.key === ',' || e.key === ';') && input.value.trim()) {
                e.preventDefault();
                sgClose();
                addChip(input, input.value);
            } else if (e.key === 'Enter') e.preventDefault();
            else if (e.key === 'Backspace' && input.value === '') {
                const box = input.closest('[data-chips]');
                const values = splitValues(box.querySelector('input.asg-in').value);
                if (values.length) { values.pop(); setChips(box, values); if (!sg.hidden) sgLoad(input); }
            }
        });
        area.addEventListener('click', e => {
            const rm = e.target.closest('[data-chip-remove]');
            const box = e.target.closest('[data-chips]');
            if (!box || !canEdit) return;
            if (rm) {
                const v = rm.closest('[data-chip]').dataset.chip;
                setChips(box, splitValues(box.querySelector('input.asg-in').value).filter(x => x !== v));
            }
            box.querySelector('.asg-chip-input').focus();
        });
        // Beim Verlassen: angefangenen Text als Wert übernehmen.
        area.addEventListener('focusout', e => {
            const input = e.target.closest?.('.asg-chip-input');
            if (input && input.value.trim()) setTimeout(() => { if (document.activeElement !== input && input.isConnected && input.value.trim()) addChip(input, input.value), input.blur(); }, 160);
        });

        // --- Ziehen: Bedingungen und Gruppen verschieben, auch in andere Gruppen und Blöcke ---
        // Wie bei „Spalten anpassen“: Die Zeile folgt dem Zeiger, die anderen rutschen zur Seite, an der Zielstelle bleibt eine Lücke.
        // Der Filter selbst ändert sich erst beim Loslassen, Esc bricht ab. Gruppen klappen dabei auf ihre Kopfzeile zusammen.
        area.addEventListener('pointerdown', start => {
            const grip = start.target.closest('[data-grip]');
            if (!grip || !canEdit || start.button || area.querySelector('.asg-lift')) return;
            start.preventDefault();
            const row = grip.closest('[data-node]'), hit = find(+row.dataset.node);
            if (!hit?.parent) return;
            const Edge = 14, calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
            const gap = document.createElement('div');
            gap.className = 'asg-gap';
            let x = start.clientX, y = start.clientY, frame = 0, lifted = false, over = false, left = 0, top = 0, half = 0, home = null;
            area.setPointerCapture(start.pointerId);
            /** Lage ohne laufende Verschiebungen, sonst springt das Ziel während der Bewegung hin und her. */
            function place(el) {
                const base = area.getBoundingClientRect(), h = el.offsetHeight, w = el.offsetWidth;
                let t = 0, l = 0;
                for (let n = el; n && n !== area && area.contains(n); n = n.offsetParent) { t += n.offsetTop; l += n.offsetLeft; }
                if (getComputedStyle(area).position === 'static') { t -= area.offsetTop; l -= area.offsetLeft; }
                return { top: base.top + t, left: base.left + l, bottom: base.top + t + h, right: base.left + l + w, middle: base.top + t + h / 2 };
            }
            const listOf = group => group.querySelector(':scope > [data-items]'), groupOf = line => line.querySelector(':scope > .asg-group');
            const rowsOf = list => [...list.children].filter(c => c.dataset.node);
            /** Umstellen und alles, was dadurch seinen Platz wechselt, dorthin gleiten lassen. */
            function shift(change) {
                const parts = new Set([...area.querySelectorAll('.asg-rule, .asg-line, .asg-group-foot, .asg-then')].filter(e => !row.contains(e)));
                const before = new Map([...parts].map(e => [e, e.getBoundingClientRect().top]));
                for (const e of parts) e.getAnimations().forEach(a => a.effect?.target === e && a.id === 'asg-shift' && a.cancel());
                change();
                if (calm) return;
                const way = new Map([...parts].map(e => [e, before.get(e) - e.getBoundingClientRect().top]));
                for (const e of parts) {
                    let around = e.parentElement;
                    while (around && !parts.has(around)) around = around.parentElement;
                    const d = way.get(e) - (way.get(around) || 0);
                    if (Math.abs(d) > .5) e.animate([{ transform: `translateY(${d}px)` }, { transform: 'none' }], { duration: 160, easing: 'ease', id: 'asg-shift' });
                }
            }
            function lift() {
                lifted = true;
                sgClose();
                document.activeElement?.blur?.();
                const r = row.getBoundingClientRect();
                left = r.left; top = r.top;
                home = { list: row.parentElement, next: row.nextElementSibling };
                if (hit.node.items) row.dataset.count = hit.node.items.length === 1 ? '1 Eintrag' : hit.node.items.length + ' Einträge';
                shift(() => {
                    row.before(gap);
                    row.classList.add('asg-lift');
                    Object.assign(row.style, { left: left + 'px', top: top + 'px', width: r.width + 'px' });
                    area.append(row);
                    gap.style.height = row.offsetHeight + 'px';
                });
                half = row.offsetHeight / 2;
                area.classList.add('asg-sorting');
                mark();
                frame = requestAnimationFrame(step);
            }
            function mark() {
                const target = gap.closest('.asg-group');
                area.querySelectorAll('.asg-group.drop').forEach(g => g !== target && g.classList.remove('drop'));
                target.classList.add('drop');
            }
            function aim() {
                // Innerste Gruppe unter dem Zeiger. Ihr oberer und unterer Rand zählen noch zur Gruppe darüber, damit auch davor und dahinter Platz bleibt.
                const roots = [...area.querySelectorAll('.asg-rule:not(.closed) .asg-group.root')];
                let group = roots.find(r => { const p = place(r); return y >= p.top && y <= p.bottom; }) || roots.find(r => r.contains(gap));
                const all = place(group), px = Math.min(Math.max(x, all.left + 1), all.right - 1);
                for (let next = group; next;) {
                    group = next;
                    next = rowsOf(listOf(group)).map(groupOf).find(c => {
                        if (!c) return false;
                        const r = place(c);
                        return px >= r.left && px <= r.right && y >= r.top + Edge && y <= r.bottom - Edge;
                    });
                }
                const list = listOf(group), rows = rowsOf(list), same = gap.parentElement === list;
                const passed = c => {
                    const reach = !same ? 0 : gap.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING ? half : -half;
                    return place(c).middle < y + reach;
                };
                const next = rows.find(c => !passed(c)) || null;
                const now = same ? rows.find(c => gap.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING) || null : undefined;
                if (next === now) return;
                shift(() => { if (next) next.before(gap); else list.append(gap); });
                mark();
            }
            function step() {
                if (y < 110) scrollBy(0, -9); else if (y > innerHeight - 70) scrollBy(0, 9);
                row.style.transform = `translate(${x - start.clientX}px, ${y - start.clientY}px)`;
                aim();
                frame = requestAnimationFrame(step);
            }
            const move = e => {
                x = e.clientX; y = e.clientY;
                if (!lifted && Math.hypot(x - start.clientX, y - start.clientY) > 4) lift();
            };
            const key = e => { if (e.key === 'Escape') { e.preventDefault(); e.stopImmediatePropagation(); end(false); } };
            const drop = () => end(true), stop = () => end(false);
            const wires = [['pointermove', move], ['pointerup', drop], ['pointercancel', stop], ['lostpointercapture', stop]];
            function end(keep) {
                if (over) return;
                over = true;
                cancelAnimationFrame(frame);
                for (const [kind, fn] of wires) area.removeEventListener(kind, fn);
                document.removeEventListener('keydown', key, true);
                if (!lifted) return;
                if (!keep) shift(() => { if (home.next) home.next.before(gap); else home.list.append(gap); });
                mark();
                const target = find(+gap.parentElement.dataset.items).node, after = rowsOf(gap.parentElement).find(c => gap.compareDocumentPosition(c) & Node.DOCUMENT_POSITION_FOLLOWING);
                const spot = place(gap);
                row.classList.add('asg-settle');
                row.style.transform = `translate(${spot.left - left}px, ${spot.top - top}px)`;
                row.style.width = gap.offsetWidth + 'px';
                setTimeout(() => {
                    const from = hit.parent.items.indexOf(hit.node);
                    let moved = false;
                    if (keep && !contains(hit.node, target._id)) {
                        hit.parent.items.splice(from, 1);
                        const at = after ? target.items.findIndex(n => n._id === +after.dataset.node) : target.items.length;
                        target.items.splice(at, 0, hit.node);
                        // Was bisher ganz vorn stand, hatte noch keine Verknüpfung.
                        if (at > 0 && from === 0) hit.node.join = 'and';
                        moved = target !== hit.parent || at !== from;
                    }
                    area.classList.remove('asg-sorting');
                    render();
                    if (moved) changed();
                }, calm ? 0 : 140);
            }
            for (const [kind, fn] of wires) area.addEventListener(kind, fn);
            document.addEventListener('keydown', key, true);
        });

        // Reihenfolge der Blöcke ziehen: Erst klappen alle auf ihre Kopfzeile zusammen, dann läuft es wie bei „Spalten anpassen“.
        /** done(kennungen) bekommt die neue Reihenfolge aller Blöcke mit einem [data-rule-grip] und zeichnet neu. */
        function sortable(done) {
            const blocks = () => [...area.querySelectorAll('.asg-rule')].filter(x => x.querySelector('[data-rule-grip]'));
            area.addEventListener('pointerdown', start => {
                const grip = start.target.closest('[data-rule-grip]');
                if (!grip || !canEdit || start.button || blocks().length < 2) return;
                start.preventDefault();
                grip.setPointerCapture(start.pointerId);
                const off = () => { grip.removeEventListener('pointermove', move); grip.removeEventListener('pointerup', off); grip.removeEventListener('pointercancel', off); };
                const move = e => {
                    if (Math.abs(e.clientY - start.clientY) < 5) return;
                    off();
                    const item = grip.closest('.asg-rule'), y = grip.getBoundingClientRect().top;
                    area.classList.add('asg-rule-sorting');
                    scrollBy(0, grip.getBoundingClientRect().top - y);
                    window.bastionSortDrag({
                        start: { target: grip, button: 0, pointerId: start.pointerId, clientY: e.clientY, preventDefault() { } }, item, items: blocks(), scroll: null,
                        done(moved) {
                            const at = item.getBoundingClientRect().top;
                            area.classList.remove('asg-rule-sorting');
                            if (moved) done(blocks().map(x => x.dataset.rule));
                            scrollBy(0, document.getElementById(item.id).getBoundingClientRect().top - at);
                        },
                    });
                };
                grip.addEventListener('pointermove', move); grip.addEventListener('pointerup', off); grip.addEventListener('pointercancel', off);
            });
        }

        return { nameOf, uuid, prepare, strip, known, emptyGroup, renderGroup, enhance, groupText, sortable };
    };
})();
