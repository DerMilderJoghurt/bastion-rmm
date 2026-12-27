// KI-Befehle ausführen und ihre Ausgabe zeigen (ab 0.96.0), am Gerät und im Activity Feed.
//   data-ai-run="Geräte-Id" data-name="Hostname"   öffnet das Fenster
//   bastionCommand.output(id, box)                 zeigt Stand, Ausgabe und Skript einer Ausführung in box und bleibt dran, solange sie läuft
(() => {
    'use strict';
    const { el, iconButton, button, call, copy } = window.bastionDom;
    const Copy = 'M9 9h11v11H9zM5 15H4V4h11v1', Close = 'M6 6l12 12M18 6L6 18';
    const States = { running: ['info', 'Läuft'], ok: ['ok', 'Fertig'], error: ['bad', 'Fehler'], failed: ['bad', 'Nicht ausgeführt'], lost: ['warn', 'Keine Antwort'] };
    const code = (text, cls = '') => { const pre = el('pre', 'ac-code ' + cls, text); pre.tabIndex = 0; return el('div', 'ac-code-box', pre, iconButton(Copy, 'Kopieren', () => copy(text))); };

    function paint(box, r) {
        const [css, label] = States[r.state] ?? ['', r.state];
        const facts = el('div', 'ac-tags', el('span', 'badge ' + css, label), r.exitCode !== null && el('span', 'badge', `Exit-Code ${r.exitCode}`), r.state !== 'running' && r.state !== 'lost' && el('span', 'muted fine', `${r.seconds.toLocaleString(bastionLang.numbers)} s`));
        const script = el('details', 'ac-script', el('summary', 'muted fine', 'Skript ansehen'), code(r.script || ''));
        script.open = !!box.querySelector('.ac-script')?.open;
        box.replaceChildren(facts, ...[
            r.problem && el('p', 'av-error', r.problem), r.state === 'lost' && el('p', 'muted', r.hint),
            r.state === 'running' ? el('p', 'muted ac-wait', 'Das Skript läuft. Die Ausgabe erscheint hier, sobald es fertig ist.') : r.output ? code(r.output) : !r.errors && !r.problem && r.state !== 'lost' && el('p', 'muted', 'Das Skript hat nichts ausgegeben.'),
            r.truncated && el('p', 'muted fine', 'Die Ausgabe war zu lang und wurde gekürzt.'),
            r.errors && el('h3', null, 'Fehlerausgabe'), r.errors && code(r.errors, 'bad'), r.script && script].filter(Boolean));
    }
    async function output(id, box) {
        for (let first = true, bad = 0; first || box.isConnected; first = false) {
            let r;
            try { r = await call(`/ai-commands?handler=Output&id=${id}&wait=${first ? 0 : 25}`); bad = 0; }
            catch (e) { if (++bad > 3) { box.replaceChildren(el('p', 'muted', e.message)); return null; } await new Promise(done => setTimeout(done, 2000 * bad)); continue; }
            paint(box, r);
            if (r.state !== 'running') return r;
        }
        return null;
    }

    async function open(device, name) {
        const d = el('dialog', 'modal wide ac-dialog ac-run'), inner = el('div', 'modal-body'), main = el('div', 'ac-run-main'), foot = el('div', 'modal-actions');
        d.dataset.noDraft = '';
        inner.append(el('div', 'modal-head', el('h2', null, 'KI-Befehl ausführen'), el('small', 'muted', name), el('span', 'remote-spacer'), iconButton(Close, 'Schließen', () => d.close())), main, foot);
        d.append(inner); d.addEventListener('close', () => d.remove()); document.body.append(d); d.showModal();
        main.append(el('p', 'muted', 'Wird geladen …'));
        let data;
        try { data = await call(`/ai-commands?handler=Device&agent=${device}`); } catch (e) { main.replaceChildren(el('p', 'av-error', e.message)); return; }
        const link = Object.assign(el('a', null, 'Zur Seite „KI-Befehle“'), { href: '/ai-commands' });
        if (data.problem || !data.commands.length) { main.replaceChildren(el('p', 'muted', data.problem || 'Für dieses Betriebssystem gibt es noch keinen KI-Befehl.'), data.problem ? '' : link); return; }

        const search = window.bastionDom.input('', { type: 'search', ph: 'Befehl suchen …' }), list = el('div', 'ac-choices'), side = el('div', 'ac-side'), run = button('Ausführen', '', () => start());
        search.placeholder = 'Befehl suchen …'; search.className = 'ac-find';
        const cards = data.commands.map(c => {
            const b = el('button', 'ac-card', el('strong', null, c.name), c.description && el('small', 'muted', c.description), el('span', 'ac-tags', el('span', 'badge ' + (c.changes ? 'warn' : 'ok'), c.changes ? 'Ändert etwas' : 'Nur lesen')));
            b.type = 'button'; b.addEventListener('click', () => select(c, b));
            return { b, text: `${c.name}\n${c.description}`.toLowerCase() };
        });
        let picked = null;
        function select(c, b) {
            picked = c;
            for (const x of cards) x.b.classList.toggle('on', x.b === b);
            side.replaceChildren(el('h3', null, c.name), ...(c.description ? [el('p', 'muted', c.description)] : []), code(c.script));
            run.disabled = false; run.textContent = bastionSay('Ausführen');
        }
        async function start() {
            const c = picked;
            if (c.changes && !await bastionConfirm(`„${c.name}“ ändert etwas auf „${name}“. Das lässt sich nicht von selbst rückgängig machen.`, { title: 'Jetzt ausführen?', ok: 'Ausführen' })) return;
            run.disabled = true;
            const box = el('div', 'ac-result');
            side.replaceChildren(el('h3', null, c.name), box);
            box.append(el('p', 'muted ac-wait', 'Wird gestartet …'));
            try {
                const r = await call('/ai-commands?handler=Run', { agent: device, command: c.id, wait: 0 });
                if (!r.ok) box.replaceChildren(el('p', 'av-error', r.message)); else { paint(box, r); await output(r.id, box); }
            } catch (e) { box.replaceChildren(el('p', 'av-error', e.message)); }
            if (picked === c) { run.disabled = false; run.textContent = bastionSay('Noch einmal ausführen'); }
        }
        search.addEventListener('input', () => { const words = search.value.toLowerCase().split(/\s+/).filter(Boolean); for (const x of cards) x.b.hidden = !words.every(w => x.text.includes(w)); });
        list.append(...cards.map(x => x.b));
        side.append(el('p', 'muted', 'Wähle links einen Befehl.'));
        run.disabled = true;
        main.classList.add('two');
        main.replaceChildren(el('div', 'ac-left', search, list), side);
        foot.append(button('Schließen', 'secondary', () => d.close()), run);
        search.focus();
    }
    document.addEventListener('click', e => { const b = e.target.closest('[data-ai-run]'); if (b) { b.closest('details')?.removeAttribute('open'); open(b.dataset.aiRun, b.dataset.name); } });
    window.bastionCommand = { output, open };
})();
