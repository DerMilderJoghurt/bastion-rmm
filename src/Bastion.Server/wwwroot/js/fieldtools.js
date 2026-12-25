// Eigene Felder für viele auf einmal (ab 0.70.2): Werte aus einer CSV-Datei übernehmen und ein Feld bei allen markierten Geräten setzen.
// Die Datei zerlegt der Browser, geprüft und zugeordnet wird am Server.
(() => {
    'use strict';
    const el = (tag, cls, ...kids) => { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...kids.filter(k => k != null && k !== false)); return e; };
    const svg = d => { const x = el('span'); x.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return x.firstChild; };
    const button = (text, cls, click) => { const b = el('button', 'button ' + cls, text); b.type = 'button'; if (click) b.addEventListener('click', click); return b; };
    const plural = (n, one, many) => `${n.toLocaleString(bastionLang.numbers)} ${n === 1 ? one : many}`;
    const MaxLines = 5000, MaxShown = 300;

    async function post(handler, body) {
        try {
            const r = await fetch('/custom-field-value?handler=' + handler, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]').value }, body: JSON.stringify(body) });
            return r.ok && !r.redirected ? await r.json() : { ok: false, message: `Fehler ${r.status}` };
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }
    async function known() {
        const r = await fetch('/custom-field-value?handler=Fields', { headers: { Accept: 'application/json' } }).catch(() => null);
        if (r?.ok) return r.json();
        window.bastionToast('Die eigenen Felder ließen sich nicht laden.', 'error');
        return null;
    }
    function dialog(title, cls) {
        const d = el('dialog', 'modal ' + cls), close = el('button', 'icon-button', svg('M6 6l12 12M18 6L6 18')), content = el('div', 'cft-body'), actions = el('div', 'modal-actions');
        close.type = 'button'; close.setAttribute('aria-label', 'Schließen'); close.addEventListener('click', () => d.close());
        d.dataset.noDirty = '';
        d.append(el('div', 'modal-body', el('div', 'modal-head', el('h2', null, title), close), content, actions));
        d.addEventListener('close', () => d.remove());
        document.body.append(d); d.showModal();
        return { d, content, actions };
    }
    const combo = select => window.bastionCombo(select);

    // ---- CSV ----
    /** Excel speichert je nach Weg als UTF-8 oder in der alten Windows-Kodierung. */
    function decode(bytes) { try { return new TextDecoder('utf-8', { fatal: true }).decode(bytes); } catch { return new TextDecoder('windows-1252').decode(bytes); } }
    function parse(text) {
        text = text.replace(/^\uFEFF/, '').replace(/^sep=.\r?\n/i, '');
        const head = text.slice(0, (text.search(/[\r\n]/) + 1 || text.length + 1) - 1), split = [';', '\t', ','].map(c => [c, head.split(c).length]).sort((a, b) => b[1] - a[1])[0][0];
        const rows = []; let row = [], cell = '', quoted = false;
        for (let i = 0; i < text.length; i++) {
            const c = text[i];
            if (quoted) { if (c !== '"') cell += c; else if (text[i + 1] === '"') { cell += c; i++; } else quoted = false; }
            else if (c === '"' && cell === '') quoted = true;
            else if (c === split) { row.push(cell); cell = ''; }
            else if (c === '\n' || c === '\r') { if (c === '\r' && text[i + 1] === '\n') i++; row.push(cell); cell = ''; rows.push(row); row = []; }
            else cell += c;
        }
        if (cell || row.length) { row.push(cell); rows.push(row); }
        return rows;
    }
    const plain = s => s.toLowerCase().normalize('NFD').replace(/[^a-z0-9]/g, '');
    const Levels = { device: ['Geräte', 'Gerät (Name, Seriennummer oder ID)', ['geraet', 'gerat', 'geratename', 'hostname', 'computer', 'computername', 'seriennummer', 'serial', 'name', 'id']],
        site: ['Standorte', 'Standort (Name oder ID)', ['standort', 'site', 'name', 'id']], customer: ['Kunden', 'Kunde (Name, Nummer oder ID)', ['kunde', 'kundennummer', 'nummer', 'customer', 'name', 'id']] };
    const KindsOf = { device: ['server', 'client', 'mac', 'linux', 'network', 'netagent'], site: ['site'], customer: ['customer'] };

    async function importCsv() {
        const info = await known();
        if (!info) return;
        const { d, content, actions } = dialog('Werte aus CSV übernehmen', 'cft-import');
        const file = el('input'), level = el('select', 'select', ...Object.entries(Levels).map(([k, v]) => new Option(v[0], k))), drop = el('div', 'cft-drop', el('strong', null, 'CSV-Datei hierher ziehen'), el('span', 'muted', 'Erste Zeile mit Überschriften, höchstens 5.000 Zeilen'));
        file.type = 'file'; file.accept = '.csv,.txt,text/csv'; file.hidden = true;
        drop.append(button('Datei wählen', 'secondary', () => file.click()), file);
        let rows = [], heads = [], name = '';
        async function take(f) {
            if (!f) return;
            if (f.size > 20 * 1024 * 1024) return window.bastionToast('Die Datei ist größer als 20 MB.', 'error');
            const all = parse(decode(new Uint8Array(await f.arrayBuffer())));
            [heads = [], ...rows] = all;
            rows = rows.map((r, i) => ({ line: i + 2, cells: r })).filter(r => r.cells.some(c => c.trim()));
            if (!rows.length) return window.bastionToast('In der Datei stehen keine Werte.', 'error');
            if (rows.length > MaxLines) return window.bastionToast(`Die Datei hat ${rows.length.toLocaleString(bastionLang.numbers)} Zeilen, höchstens ${MaxLines.toLocaleString(bastionLang.numbers)} gehen auf einmal.`, 'error');
            name = f.name; assign();
        }
        file.addEventListener('change', () => take(file.files[0]));
        drop.addEventListener('dragover', e => { e.preventDefault(); drop.classList.add('over'); });
        drop.addEventListener('dragleave', () => drop.classList.remove('over'));
        drop.addEventListener('drop', e => { e.preventDefault(); drop.classList.remove('over'); take(e.dataTransfer.files[0]); });
        function begin() {
            content.replaceChildren(el('label', 'field', 'Die Zeilen sind', level), drop, el('p', 'muted fine', 'Vor dem Übernehmen siehst du, was sich ändert. Leere Zellen ändern nichts. Passwörter lassen sich nicht importieren, sie stünden in der Datei im Klartext.'));
            actions.replaceChildren(button('Abbrechen', 'secondary', () => d.close()));
            combo(level);
        }
        function assign() {
            const scope = level.value, [, keyLabel, guesses] = Levels[scope], fields = info.fields.filter(f => f.type !== 'password' && f.targets.some(t => KindsOf[scope].includes(t)));
            const words = heads.map(plain);
            const key = guesses.map(g => words.indexOf(g)).find(i => i >= 0) ?? 0;
            const selects = heads.map((h, i) => {
                const s = el('select', 'select', new Option('Nicht übernehmen', ''), new Option(keyLabel, 'key'), ...(scope === 'customer' ? [] : [new Option('Kunde, falls ein Name mehrfach vorkommt', 'customer')]));
                const group = document.createElement('optgroup'); group.label = 'Eigene Felder'; group.append(...fields.map(f => new Option(f.name, f.id))); if (fields.length) s.append(group);
                const hit = fields.find(f => plain(f.name) === words[i] || plain(f.tech) === words[i]);
                s.value = i === key ? 'key' : hit ? hit.id : scope !== 'customer' && words[i] === 'kunde' ? 'customer' : '';
                return s;
            });
            const body = el('tbody', null, ...heads.map((h, i) => el('tr', null, el('td', null, el('strong', null, h || `Spalte ${i + 1}`)), el('td', 'muted cft-example', rows.map(r => r.cells[i]?.trim()).filter(Boolean).slice(0, 2).join(' · ') || '–'), el('td', null, selects[i]))));
            const table = el('table', 'devices', el('thead', null, el('tr', null, el('th', null, 'Spalte'), el('th', null, 'Beispiel'), el('th', null, 'Wird zu'))), body);
            table.dataset.cols = 'off'; table.dataset.filter = 'own';
            content.replaceChildren(el('p', 'muted', `${name}, ${plural(rows.length, 'Zeile', 'Zeilen')}. Welche Spalte gehört wohin?`), el('div', 'table-scroll cft-scroll', table), ...(fields.length ? [] : [el('p', 'cf-error', `Für ${Levels[scope][0]} gibt es kein passendes eigenes Feld.`)]));
            const next = button('Prüfen', '', async () => {
                const at = v => selects.findIndex(s => s.value === v), used = selects.map(s => s.value).filter(v => v && v !== 'customer');
                if (at('key') < 0 || used.filter(v => v === 'key').length > 1) return window.bastionToast(`Bitte genau eine Spalte als „${keyLabel}“ zuordnen.`, 'error');
                const chosen = selects.map((s, i) => [s.value, i]).filter(([v]) => v && v !== 'key' && v !== 'customer'), customer = at('customer');
                const request = { scope, fields: chosen.map(([v]) => v), lines: rows.map(r => ({ line: r.line, key: r.cells[at('key')], customer: customer >= 0 ? r.cells[customer] : null, values: chosen.map(([, i]) => r.cells[i] ?? '') })) };
                next.disabled = true;
                const answer = await post('ImportCheck', request);
                next.disabled = false;
                if (!answer.ok) return window.bastionToast(answer.message, 'error');
                preview(request, answer);
            });
            actions.replaceChildren(button('Andere Datei', 'secondary', () => { file.value = ''; begin(); }), next);
            selects.forEach(combo);
        }
        function preview(request, answer) {
            const problems = answer.rows.filter(r => r.problem), faulty = answer.rows.flatMap(r => r.cells.filter(c => c.error)).length;
            const changes = answer.rows.filter(r => !r.problem && r.cells.some(c => c.error || c.before !== c.after));
            const text = parts => parts.filter(Boolean).join(', ');
            const summary = el('div', 'cft-summary', el('span', 'badge ok', plural(answer.changes, 'Änderung', 'Änderungen')), answer.same > 0 && el('span', 'badge', `${answer.same.toLocaleString(bastionLang.numbers)} unverändert`),
                problems.length > 0 && el('span', 'badge warn', `${plural(problems.length, 'Zeile', 'Zeilen')} ohne Treffer`), faulty > 0 && el('span', 'badge bad', `${plural(faulty, 'Wert passt', 'Werte passen')} nicht`));
            const tbody = el('tbody'), shown = [...problems, ...changes];
            for (const r of shown.slice(0, MaxShown)) {
                if (r.problem) { tbody.append(el('tr', null, el('td', 'num', String(r.line)), el('td', null, r.key || '–'), el('td', 'muted', '–'), el('td', 'muted', '–'), el('td', null, el('span', 'badge warn', r.problem)))); continue; }
                for (const c of r.cells.filter(c => c.error || c.before !== c.after))
                    tbody.append(el('tr', null, el('td', 'num', String(r.line)), el('td', null, r.name, r.customer && r.customer !== r.name && el('div', 'muted fine', r.customer)), el('td', null, c.field), el('td', 'muted', c.before || '–'), el('td', null, el('span', 'cf-lines', c.after), c.error && el('div', 'cf-run bad', c.error))));
            }
            if (!shown.length) { const td = el('td', 'empty-row', 'Alles steht schon so in Bastion.'); td.colSpan = 5; tbody.append(el('tr', null, td)); }
            const table = el('table', 'devices', el('thead', null, el('tr', null, el('th', 'num', 'Zeile'), ...[Levels[request.scope][0].replace(/e$|n$/, '') || 'Name', 'Feld', 'Bisher', 'Neu'].map(h => el('th', null, h)))), tbody);
            table.dataset.cols = 'field-import';
            content.replaceChildren(summary, el('div', 'table-scroll cft-scroll', table), ...(shown.length > MaxShown ? [el('p', 'muted fine', `Es stehen nur die ersten ${MaxShown} Zeilen da.`)] : []));
            const missing = problems.length > 0 && button('Nicht gefundene speichern', 'secondary cft-left', () => {
                const quote = s => /[";\r\n]/.test(s) ? `"${s.replaceAll('"', '""')}"` : s, safe = s => /^[=+@\t]/.test(s) ? "'" + s : s;
                const csv = [['Zeile', 'Name', 'Grund'], ...problems.map(p => [String(p.line), safe(p.key), p.problem])].map(r => r.map(quote).join(';')).join('\r\n');
                const a = el('a'); a.href = URL.createObjectURL(new Blob(['\uFEFF' + csv], { type: 'text/csv' })); a.download = 'nicht-gefunden.csv'; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 1000);
            });
            const go = button(answer.changes ? `${plural(answer.changes, 'Wert', 'Werte')} übernehmen` : 'Nichts zu übernehmen', '', async () => {
                go.disabled = true; go.textContent = 'Wird übernommen …';
                const r = await post('Import', request);
                if (!r.ok) { go.disabled = false; go.textContent = 'Noch einmal versuchen'; return window.bastionToast(r.message, 'error'); }
                d.close(); window.bastionToast(`${plural(r.values, 'Wert', 'Werte')} bei ${plural(r.targets, 'Eintrag', 'Einträgen')} übernommen.`, 'ok');
                setTimeout(() => location.reload(), 900);
            });
            go.disabled = !answer.changes;
            actions.replaceChildren(...[missing, button('Zurück', 'secondary', assign), go].filter(Boolean));
        }
        begin();
    }
    document.querySelectorAll('[data-cf-import]').forEach(b => b.addEventListener('click', importCsv));

    // ---- Ein Feld bei mehreren Geräten ----
    /** devices = [{ id, name }] aus der Geräteliste. */
    window.bastionFieldBulk = async devices => {
        const info = await known();
        if (!info) return false;
        const fields = info.fields.filter(f => f.targets.some(t => KindsOf.device.includes(t)));
        if (!fields.length) { window.bastionAlert('Es gibt noch kein eigenes Feld für Geräte. Anlegen kannst du es unter Einstellungen, Eigene Felder.'); return false; }
        const { d, content, actions } = dialog('Eigenes Feld setzen', 'cft-bulk');
        const select = el('select', 'select'), holder = el('div'), hint = el('p', 'muted fine');
        for (const c of [...new Set(fields.map(f => f.category || ''))]) { const g = document.createElement('optgroup'); g.label = c || 'Ohne Kategorie'; g.append(...fields.filter(f => (f.category || '') === c).map(f => new Option(f.name, f.id))); select.append(g); }
        let input;
        const field = () => fields.find(f => f.id === select.value);
        const show = () => { input = window.bastionField.input(field(), '', { users: info.users, empty: true }); holder.replaceChildren(input.el); hint.textContent = `Gilt für: ${field().targetText}. Andere Geräte werden übersprungen. Ohne Wert wird der eigene Wert der Geräte entfernt.`; };
        select.addEventListener('change', show); show();
        content.append(el('p', null, `${plural(devices.length, 'Gerät', 'Geräte')} markiert.`), el('label', 'field', 'Feld', select), el('div', 'field', 'Wert', holder), hint);
        return new Promise(done => {
            let changed = false;
            d.addEventListener('close', () => done(changed));
            const go = button('Setzen', '', async () => {
                const value = input.get();
                if (!value.trim() && !await window.bastionConfirm(`Eigenen Wert von „${field().name}“ bei ${plural(devices.length, 'Gerät', 'Geräten')} entfernen?`)) return;
                go.disabled = true;
                const r = await post('Bulk', { field: select.value, value, ids: devices.map(x => x.id) });
                go.disabled = false;
                if (!r.ok) return window.bastionToast(r.message, 'error');
                changed = r.done > 0;
                window.bastionToast(r.message, 'ok');
                if (!r.skipped) return d.close();
                content.replaceChildren(el('p', null, `Bei ${plural(r.done, 'Gerät', 'Geräten')} erledigt, ${plural(r.skipped, 'Gerät', 'Geräte')} übersprungen:`), el('ul', 'ask-items', ...r.rows.filter(x => !x.ok).map(x => el('li', null, `${x.name}: ${x.text}`))));
                actions.replaceChildren(button('Schließen', '', () => d.close()));
            });
            actions.append(button('Abbrechen', 'secondary', () => d.close()), go);
            combo(select);
        });
    };
})();
