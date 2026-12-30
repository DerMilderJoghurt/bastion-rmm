// Fertige Aktionen (ab 0.113.0): was sich Jobs, Workflows und Vorgaben beim Auswählen und Ausfüllen teilen.
//   bastionBlocks.tiles(liste, wert, wahl)  Kacheln „Was soll passieren?“, liste = [{ key, label, text, group, icon, allowed, needs }]
//   bastionBlocks.files(eingabe)            Feld zum Hochladen, value ist je Datei eine Zeile „Prüfsumme;Größe;Name“
(() => {
    'use strict';
    const { el, icon, button, iconButton, input, token, finds } = window.bastionDom;
    const Up = 'M12 15V4M8 8l4-4 4 4M5 12v8h14v-8', File = 'M6 3h8l4 4v14H6zM14 3v4h4', Close = 'M6 6l12 12M18 6L6 18';

    function tiles(list, value, pick) {
        const box = el('div', 'bk-pick'), search = input('', { type: 'search', placeholder: 'Suchen …', label: 'Suchen' }), slot = el('div', 'bk-groups');
        search.dataset.noDraft = search.dataset.noDirty = '';
        const draw = () => {
            const hits = list.filter(b => finds(`${bastionSay(b.label)}\n${bastionSay(b.text)}\n${bastionSay(b.group)}`, search.value));
            slot.replaceChildren(...[...new Set(hits.map(b => b.group))].map(g => el('section', null, el('h3', null, g), el('div', 'bk-tiles', ...hits.filter(b => b.group === g).map(b => {
                const t = el('button', 'bk-tile' + (b.key === value ? ' on' : ''), el('span', 'bk-icon', icon(b.icon)), el('span', null, el('strong', null, b.label), el('small', 'muted', b.text), b.disturbs && el('small', 'bk-disturbs', 'Greift ins Gerät ein'), !b.allowed && el('small', 'muted', el('span', null, 'Dafür fehlt das Recht'), b.needs && ': ', b.needs && el('span', null, b.needs))));
                t.type = 'button'; t.disabled = !b.allowed; t.setAttribute('aria-pressed', b.key === value);
                t.addEventListener('click', () => { value = b.key; draw(); pick(b.key); });
                return t;
            })))));
            if (!hits.length) slot.append(el('p', 'muted', 'Nichts gefunden.'));
        };
        for (const n of ['input', 'change']) search.addEventListener(n, e => { e.stopPropagation(); draw(); });
        draw();
        if (list.length > 8) box.append(search);
        box.append(slot);
        return box;
    }

    const url = (handler, args = {}) => `/baselines?${new URLSearchParams({ handler, ...args })}`;
    async function post(handler, args, body, type) {
        try {
            const r = await fetch(url(handler, args), { method: 'POST', body, headers: { RequestVerificationToken: token(), ...(type ? { 'Content-Type': type } : {}) } });
            return r.headers.get('Content-Type')?.includes('json') ? await r.json() : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }
    async function send(file, part) {
        const begun = await post('Upload', {}, new URLSearchParams({ name: file.name, size: file.size }));
        if (!begun.ok) return begun;
        for (let at = 0; at < file.size;) {
            const r = await post('Piece', { upload: begun.upload, offset: at }, file.slice(at, at + begun.piece), 'application/octet-stream');
            if (!r.ok) return r;
            at = r.done; part(at / file.size);
            if (r.line) return r;
        }
        return { ok: false, message: 'Die Datei ist leer.' };
    }
    const bytes = n => { const u = ['Bytes', 'KB', 'MB', 'GB']; let i = 0; while (n >= 1024 && i < 3) { n /= 1024; i++; } return `${n.toLocaleString(bastionLang.numbers, { maximumFractionDigits: i ? 1 : 0 })} ${u[i]}`; };

    function files() {
        const box = el('div', 'bk-files'), list = el('div', 'bk-file-list'), error = el('p', 'av-error'), pick = el('input'), add = button('Dateien wählen', 'secondary small', () => pick.click());
        let lines = [], open = 0;
        pick.type = 'file'; pick.multiple = true; pick.hidden = true; add.prepend(icon(Up)); error.hidden = true;
        const tell = () => box.dispatchEvent(new Event('input', { bubbles: true }));
        const row = (name, note, drop) => { const n = el('strong', null, name); n.translate = false; return el('div', 'bk-file', icon(File), n, note, drop); };
        const draw = () => list.replaceChildren(...lines.map(l => { const [, size, ...name] = l.split(';'); return row(name.join(';'), el('small', 'muted', bytes(Number(size))), iconButton(Close, 'Entfernen', () => { lines = lines.filter(x => x !== l); draw(); tell(); })); }));
        async function take(chosen) {
            error.hidden = true;
            for (const f of chosen) {
                const note = el('small', 'muted', '0 %'), r = row(f.name, note); list.append(r); open++; add.disabled = true;
                const got = await send(f, p => { note.textContent = p < 1 ? `${Math.floor(p * 100)} %` : 'Wird geprüft …'; });
                open--; r.remove();
                if (got.ok) { lines = [...lines.filter(l => l.split(';').slice(2).join(';').toLowerCase() !== f.name.toLowerCase()), got.line]; const rest = [...list.children].slice(lines.length); draw(); list.append(...rest); tell(); }
                else { error.textContent = `${f.name}: ${bastionSay(got.message)}`; error.translate = false; error.hidden = false; }
            }
            add.disabled = open > 0;
        }
        pick.addEventListener('change', e => { e.stopPropagation(); take([...pick.files]); pick.value = ''; });
        box.addEventListener('dragover', e => { e.preventDefault(); box.classList.add('over'); });
        box.addEventListener('dragleave', () => box.classList.remove('over'));
        box.addEventListener('drop', e => { e.preventDefault(); box.classList.remove('over'); take([...e.dataTransfer.files]); });
        box.append(list, el('div', 'bk-file-add', add, el('small', 'muted', 'Oder Dateien hierher ziehen. Ein ganzer Ordner geht als ZIP-Datei.')), pick, error);
        Object.defineProperty(box, 'value', { get: () => lines.join('\n'), set: v => { lines = String(v ?? '').split('\n').filter(l => l.split(';').length > 2); draw(); } });
        return box;
    }
    window.bastionBlocks = { tiles, files };
})();
