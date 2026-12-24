// Bastion RMM – Ausnahmen in Microsoft Defender anlegen und entfernen (ab 0.74.0), an einem Gerät oder für mehrere auf einmal aus dem Inventar.
(() => {
    'use strict';
    const { el, call, button, field, input, select } = window.bastionDom, { send, later, notice, confirmAnd, each } = window.bastionAreas;
    const Area = 'sys.defender', Kinds = { 'Ordner oder Datei': 'path', 'Dateiendung': 'extension', 'Programm': 'process' };
    const Hints = {
        path: 'Bei einem Ordner gilt die Ausnahme auch für alles darin. Platzhalter wie * und ? gehen, höchstens sechs.',
        extension: 'Gilt für jede Datei mit dieser Endung, auf allen Laufwerken.',
        process: 'Defender prüft dann keine Dateien, die dieses Programm öffnet. Das Programm selbst prüft er weiter.',
    };
    const Examples = { path: 'D:\\Datenbank', extension: 'bak', process: 'C:\\Beispiel\\programm.exe' };
    const order = r => ({ kind: Kinds[r.kind], value: r.title }), editable = r => !!Kinds[r.kind] && r.origin === 'Dieses Gerät';

    function dialog(targets) {
        const many = targets.length > 1, ctx = targets[0], w = window.bastionDialog(many ? `Defender-Ausnahme für ${targets.length} Geräte` : `Neue Defender-Ausnahme auf ${ctx.name}`, 'wide');
        const kind = select(Object.entries(Kinds).map(([label, key]) => [key, bastionSay(label)]), 'path'), value = input('', { mono: true, max: 1000 }), hint = el('p', 'muted fine'), risk = el('div');
        const browse = button('Durchsuchen …', 'secondary', () => window.bastionFolder({
            devices: [{ id: ctx.id, name: ctx.name, platform: ctx.platform }], start: value.value, title: `Ordner auf ${ctx.name} auswählen`,
            list: async (id, to) => { const r = await call(`/devices/${id}?handler=Folders`, { path: to }).catch(e => ({ ok: false, message: e.message })); return { ok: r.ok, message: r.message, list: r.data }; },
            pick(p) { value.value = p; check(); },
        }));
        let turn = 0, state = null;
        async function check() {
            const mine = ++turn, text = value.value.trim();
            if (!text) { state = null; risk.replaceChildren(); return null; }
            const r = await call(`/api/defender?kind=${kind.value}&value=${encodeURIComponent(text)}`).catch(e => ({ error: e.message }));
            if (mine !== turn) return null;
            state = { ...r, for: kind.value + '|' + text };
            risk.replaceChildren(...[r.error ? el('span', 'field-error', r.error) : r.tone && notice(r.tone === 'bad' ? 'error-box' : 'warn-box', el('strong', null, r.text), r.tone === 'bad' ? el('p', null, 'Schadsoftware bleibt dort unbemerkt. Nimm lieber einen einzelnen Ordner oder ein Programm mit ganzem Pfad.') : '')].filter(Boolean));
            return state;
        }
        const show = () => { hint.textContent = Hints[kind.value]; value.placeholder = Examples[kind.value]; browse.hidden = kind.value !== 'path' || many || !ctx.online || !window.bastionFolder; check(); };
        let wait; value.addEventListener('input', () => { clearTimeout(wait); wait = setTimeout(check, 250); });
        kind.addEventListener('change', show); show();
        w.content.append(...[
            many && el('p', 'muted fine', targets.map(t => t.name).join(', ')),
            many ? notice('info-box', 'Geräte, die offline sind, bekommen die Ausnahme beim nächsten Verbinden.') : later(ctx),
            field('Was soll Defender nicht prüfen?', kind), el('div', 'field', el('span', null, 'Ausgenommen'), el('div', 'share-path', value, browse)), hint, risk,
        ].filter(Boolean));
        value.setAttribute('aria-label', 'Ausgenommen');
        w.ok.textContent = many ? 'Für alle anlegen' : 'Anlegen';
        w.ok.addEventListener('click', async () => {
            const text = value.value.trim();
            if (!text) { window.bastionToast('Die Angabe fehlt.', 'error'); value.focus(); return; }
            const s = state?.for === kind.value + '|' + text ? state : await check();
            if (!s) return;
            if (s.error) { window.bastionToast(s.error, 'error'); value.focus(); return; }
            if (s.tone === 'bad' && !await window.bastionConfirm('Diese Ausnahme öffnet Schadsoftware ein großes Tor. Trotzdem anlegen?', { title: 'Riskante Ausnahme', ok: 'Trotzdem anlegen', danger: true, items: [s.value] })) return;
            const label = w.ok.textContent, data = { kind: kind.value, value: s.value };
            w.ok.disabled = true; w.ok.textContent = 'Wird ausgeführt …';
            if (many) { await each(targets.map(ctx => ({ ctx })), Area, data, n => { w.ok.textContent = `${n} von ${targets.length} …`; }); w.d.close(); ctx.reload?.(); return; }
            const r = await send(ctx, Area, 'save', data);
            w.ok.disabled = false; w.ok.textContent = label;
            if (r.ok) w.d.close();
        });
        value.focus();
    }

    window.bastionAreas.add(Area, {
        create: ctx => ctx.can('save') && (!ctx.platform || ctx.platform === 'windows') ? { label: 'Neue Ausnahme …', run: () => dialog([ctx]) } : null,
        createMany: list => dialog(list),
        row: (r, ctx) => ctx.can('delete') && editable(r) ? [{ key: 'delete', label: 'Entfernen …', danger: true, run: confirmAnd(ctx, Area, 'delete', `Diese Ausnahme von ${ctx.name} entfernen? Defender prüft dann dort wieder alles.`, { ok: 'Entfernen', danger: true, items: [r.title] }, order(r)) }] : [],
        bulk: ctx => ctx.can('delete') ? { one: 'Ausnahme', many: 'Ausnahmen', text: () => 'Defender prüft dann dort wieder alles.', name: r => r.title, locked: r => !editable(r), send: r => send(ctx, Area, 'delete', order(r), { quiet: true }) } : null,
    });
})();
