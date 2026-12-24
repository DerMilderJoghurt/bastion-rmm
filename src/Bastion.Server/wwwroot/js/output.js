// Bastion RMM – Ausgabe von Installationen und Updates lesbar darstellen (ab 0.65.0): Befehl als Kopf, Fehler, Warnungen und
// Erfolge farbig, Fortschritt als Balken, Ergebnis als Fuß. Der Text kommt vom Gerät und wird nur als Text eingesetzt.
window.bastionOutput = (() => {
    'use strict';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
    const Copy = '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15V5a1 1 0 0 1 1-1h9"/></svg>';
    const Bad = /\b(error|errors|failed|failure|fehler|fehlgeschlagen|exception|fatal|abgebrochen)\b|^E: /i;
    const NoneBad = /\b(0|no|keine)\s+(\S+\s+)?(errors?|failed|fehler)\b/i;
    const Warn = /\b(warning|warnings|warnung|warn|neustart nötig|reboot required|restart)\b|^W: /i;
    const Good = /\b(successfully|successful|erfolgreich|success|was successful)\b/i;
    const Blocks = /[█▓▒░▏▎▍▌▋▊▉■□]/g;

    function kind(line) {
        if (Bad.test(line) && !NoneBad.test(line)) return 'bad';
        if (Warn.test(line)) return 'warn';
        return Good.test(line) ? 'ok' : '';
    }
    /** Balken aus Blockzeichen (winget): Anteil 0 bis 1, sonst null. */
    function progress(line) {
        const blocks = line.match(Blocks);
        if (!blocks || blocks.length < 5) return null;
        const percent = /(\d{1,3})\s*%/.exec(line);
        return percent ? Math.min(1, percent[1] / 100) : blocks.filter(c => c !== '▒' && c !== '░' && c !== '□').length / blocks.length;
    }
    /** Zerlegt die Ausgabe in Zeilen mit Art; mehrere Pakete stehen als Abschnitte untereinander. */
    function parse(text) {
        const out = [];
        for (const raw of text.replace(/\r/g, '').split('\n')) {
            const line = raw.trimEnd(), last = out.at(-1);
            let m;
            if ((m = /^\[start\] (.*?)(?: runAs=(\S+))?$/.exec(line))) { out.push({ type: 'start', text: m[1], account: m[2] }); continue; }
            if ((m = /^\[programm\] (.*)$/.exec(line))) { out.push({ type: 'part', text: m[1] }); continue; }
            if ((m = /^\[fertig\] (.*)$/.exec(line))) { out.push({ type: 'line', kind: 'ok', text: m[1], strong: true }); continue; }
            if ((m = /^\[ende\] Exit-Code (-?\d+)/.exec(line))) { out.push({ type: 'end', code: +m[1] }); continue; }
            // Nach einem Hinweis folgt ein neuer Versuch, nach einem Fehler keiner mehr.
            if ((m = /^\[(fehler|hinweis)\] (.*)$/.exec(line))) {
                const bad = m[1] === 'fehler';
                for (let i = out.length - 1; i >= 0 && out[i].type !== 'start' && out[i].type !== 'part'; i--) if (out[i].type === 'end') { out[i].failed = bad ? 'Fehlgeschlagen' : 'Ohne Treffer'; break; }
                out.push({ type: 'line', kind: bad ? 'bad' : '', text: m[2], strong: true }); continue;
            }
            const part = progress(line);
            if (part !== null) {
                const item = { type: 'bar', part, text: line.replace(Blocks, '').trim() };
                if (last?.type === 'bar') out[out.length - 1] = item; else out.push(item);
                continue;
            }
            if (!line.trim()) { if (last?.type === 'line' && last.text) out.push({ type: 'line', kind: '', text: '' }); continue; }
            out.push({ type: 'line', kind: kind(line), text: line });
        }
        while (out.at(-1)?.type === 'line' && !out.at(-1).text) out.pop();
        return out;
    }
    const EndText = { 0: 'Fertig', 1641: 'Fertig, das Gerät startet neu', 3010: 'Fertig, Neustart nötig' };
    function node(x) {
        if (x.type === 'start') {
            const e = el('div', 'out-start');
            e.append(el('span', 'out-command', x.text));
            if (x.account) e.append(el('span', 'badge', x.account === 'System' ? 'als System' : 'als angemeldeter Benutzer'));
            return e;
        }
        if (x.type === 'part') return el('div', 'out-part', bastionSay(x.text));
        if (x.type === 'end') {
            const e = el('div', 'out-end ' + (x.failed ? 'bad' : 'ok'));
            e.append(el('strong', '', bastionSay(x.failed) || EndText[x.code] || 'Fertig'), el('span', '', `Exit-Code ${x.code}`));
            return e;
        }
        if (x.type === 'bar') {
            const e = el('div', 'out-progress'), bar = el('span', 'out-bar'), fill = el('span');
            fill.style.width = Math.round(x.part * 100) + '%';
            bar.append(fill); e.append(bar, el('span', '', x.text));
            return e;
        }
        return el('div', 'out-line' + (x.kind ? ' ' + x.kind : '') + (x.strong ? ' strong' : ''), x.text || '\u00a0');
    }

    /** Zeigt text in box; empty steht da, solange es keine Ausgabe gibt. Das Ende bleibt im Blick, wenn man nicht hochgescrollt hat. */
    function show(box, text, { running = false, empty = '' } = {}) {
        const state = `${running}|${text || empty}`;
        if (box.bastionState === state) return;
        box.bastionState = state;
        box.classList.add('out');
        let body = box.querySelector('.out-body');
        if (!body) {
            body = el('div', 'out-body'); body.tabIndex = 0; body.setAttribute('role', 'log'); body.setAttribute('aria-label', 'Ausgabe');
            const copy = el('button', 'icon-button out-copy'); copy.type = 'button'; copy.innerHTML = Copy; copy.dataset.tip = 'Ausgabe kopieren'; copy.setAttribute('aria-label', 'Ausgabe kopieren');
            copy.addEventListener('click', async () => {
                try { await navigator.clipboard.writeText(box.bastionText); window.bastionToast('Ausgabe kopiert.', 'ok'); } catch { window.bastionToast('Kopieren hat nicht geklappt.', 'error'); }
            });
            box.replaceChildren(body, copy);
        }
        box.bastionText = text || '';
        box.querySelector('.out-copy').hidden = !text;
        const atEnd = body.scrollTop + body.clientHeight >= body.scrollHeight - 20;
        const lines = text ? parse(text) : [];
        body.replaceChildren(...(lines.length ? lines.map(node) : empty ? [el('div', 'out-line muted', empty)] : []));
        if (running && text) body.append(el('div', 'out-running', 'läuft …'));
        if (atEnd) body.scrollTop = body.scrollHeight;
    }
    return { show, parse };
})();
