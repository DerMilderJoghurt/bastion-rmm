// Bastion RMM – Cronjobs anlegen und bearbeiten, Benutzerprofile löschen, Netzlaufwerke öffnen (ab 0.71.0). Dieselben Fenster am Gerät und im Inventar.
(() => {
    'use strict';
    const { el, call, field, check, input, select } = window.bastionDom, { send, read: load, submit, later, confirmAnd, size, format } = window.bastionAreas;
    const Cron = 'sys.cron';
    const key = r => ({ file: r.source, line: r.id, wasOn: r.state !== 'Aus', user: r.account || '', when: r.expr || '', command: '', comment: r.note || null, enabled: r.state !== 'Aus' });
    const system = r => r.kind === 'system';
    const pad = n => String(n).padStart(2, '0');

    /** Einfache Zeitpläne erkennt das Fenster wieder, alles andere bleibt ein eigener Ausdruck. */
    function read(expr) {
        if (expr === '@reboot') return { kind: 'reboot' };
        const short = { '@hourly': '0 * * * *', '@daily': '0 0 * * *', '@midnight': '0 0 * * *', '@weekly': '0 0 * * 0', '@monthly': '0 0 1 * *' }[expr] || expr || '0 3 * * *';
        const [m, h, d, mo, w] = short.split(/\s+/), num = /^\d+$/, time = num.test(m) && num.test(h) ? `${pad(h)}:${pad(m)}` : null;
        if (mo === '*') {
            if (d === '*' && w === '*' && h === '*' && (m === '*' || /^\*\/\d+$/.test(m))) return { kind: 'minutes', every: m === '*' ? 1 : Number(m.slice(2)) };
            if (d === '*' && w === '*' && num.test(m) && (h === '*' || /^\*\/\d+$/.test(h))) return { kind: 'hours', every: h === '*' ? 1 : Number(h.slice(2)), minute: Number(m) };
            if (time && d === '*' && w === '*') return { kind: 'daily', time };
            if (time && d === '*' && (w === '1-5' || /^[0-7](,[0-7])*$/.test(w))) return { kind: 'weekly', time, days: w === '1-5' ? [1, 2, 3, 4, 5] : w.split(',').map(x => Number(x) % 7) };
            if (time && w === '*' && num.test(d)) return { kind: 'monthly', time, day: Number(d) };
        }
        return { kind: 'custom' };
    }

    async function dialog(ctx, old) {
        const w = window.bastionDialog(old ? 'Cronjob bearbeiten' : `Neuer Cronjob auf ${ctx.name}`, 'wide');
        const fixed = old && !system(old), account = old?.account || 'root';
        let user = input(account, { max: 33, mono: true });
        // Die Benutzer kommen vom Gerät nach, so lange steht hier der jetzige.
        user.disabled = !!fixed || ctx.online;
        const userField = () => field('Benutzer', user, fixed ? 'Der Job steht in der Tabelle dieses Benutzers.' : null), who = userField();
        const command = input(old?.title, { mono: true, lines: 2, max: 900, placeholder: '/usr/local/bin/sicherung.sh >> /var/log/sicherung.log 2>&1' }), note = input(old?.note, { max: 200, placeholder: 'Wofür ist der Job da?' }), enabled = check('Eingeschaltet', !old || old.state !== 'Aus');
        const plan = read(old?.expr);
        const kind = select([['minutes', 'Alle X Minuten'], ['hours', 'Alle X Stunden'], ['daily', 'Täglich'], ['weekly', 'Wöchentlich'], ['monthly', 'Monatlich'], ['reboot', 'Beim Start des Geräts'], ['custom', 'Eigener Cron-Ausdruck']], plan.kind);
        const time = input(plan.time || '03:00', { type: 'time' }), minutes = select([1, 2, 5, 10, 15, 20, 30].concat([1, 2, 5, 10, 15, 20, 30].includes(plan.every) || plan.kind !== 'minutes' ? [] : [plan.every]).map(n => [n, n === 1 ? 'Jede Minute' : `Alle ${n} Minuten`]), plan.kind === 'minutes' ? plan.every : 15);
        const hours = select([1, 2, 3, 4, 6, 8, 12].concat([1, 2, 3, 4, 6, 8, 12].includes(plan.every) || plan.kind !== 'hours' ? [] : [plan.every]).map(n => [n, n === 1 ? 'Jede Stunde' : `Alle ${n} Stunden`]), plan.kind === 'hours' ? plan.every : 1);
        const minute = input(plan.minute ?? 0, { type: 'number' }), day = input(plan.day ?? 1, { type: 'number' }), expr = input(old?.expr || '0 3 * * *', { mono: true, max: 100 });
        minute.min = 0; minute.max = 59; day.min = 1; day.max = 31;
        const picked = new Set(plan.days || [1]);
        const days = el('div', 'day-picks', ...[['Mo', 1], ['Di', 2], ['Mi', 3], ['Do', 4], ['Fr', 5], ['Sa', 6], ['So', 0]].map(([t, n]) => check(t, picked.has(n), on => { if (on) picked.add(n); else picked.delete(n); update(); })));
        const parts = { time: field('Uhrzeit', time), minutes: field('Abstand', minutes), hours: field('Abstand', hours), minute: field('In Minute', minute), day: field('Am Tag', day, 'Gibt es den Tag in einem Monat nicht, fällt der Lauf aus.'), days: el('div', 'field', el('span', null, 'Wochentage'), days), expr: field('Cron-Ausdruck', expr, 'Minute, Stunde, Tag, Monat, Wochentag') };
        const shows = { minutes: ['minutes'], hours: ['hours', 'minute'], daily: ['time'], weekly: ['days', 'time'], monthly: ['day', 'time'], reboot: [], custom: ['expr'] };
        const preview = el('div', 'cron-preview');
        const build = () => {
            const [h, m] = (time.value || '00:00').split(':').map(Number);
            switch (kind.value) {
                case 'minutes': return minutes.value === '1' ? '* * * * *' : `*/${minutes.value} * * * *`;
                case 'hours': return `${Number(minute.value) || 0} ${hours.value === '1' ? '*' : '*/' + hours.value} * * *`;
                case 'daily': return `${m} ${h} * * *`;
                case 'weekly': return `${m} ${h} * * ${[...picked].sort((a, b) => a - b).join(',')}`;
                case 'monthly': return `${m} ${h} ${Number(day.value) || 1} * *`;
                case 'reboot': return '@reboot';
                default: return expr.value.trim();
            }
        };
        let turn = 0, good = false;
        async function update() {
            for (const [k, f] of Object.entries(parts)) f.hidden = !shows[kind.value].includes(k);
            const mine = ++turn, when = build();
            if (kind.value !== 'custom') expr.value = when;
            if (kind.value === 'weekly' && !picked.size) { good = false; preview.replaceChildren(el('span', 'field-error', 'Wähl mindestens einen Wochentag.')); return; }
            const r = await call('/api/cron?when=' + encodeURIComponent(when)).catch(e => ({ error: e.message }));
            if (mine !== turn) return;
            good = !r.error;
            preview.replaceChildren(...(r.error ? [el('span', 'field-error', r.error)] : [el('strong', null, r.text), el('code', null, when), r.runs?.length > 0 && el('small', 'muted', 'Nächste Läufe: ' + r.runs.join(' · '))].filter(Boolean)));
        }
        for (const i of [kind, time, minutes, hours, minute, day, expr]) { i.addEventListener('change', update); if (i.tagName === 'INPUT') i.addEventListener('input', update); }
        const warn = old && system(old) && window.bastionDom.el('div', 'notice warn-box', old.source === '/etc/crontab' ? 'Diese Zeile steht in der Cron-Tabelle des Systems. Ein Fehler darin kann die Wartung des Geräts lahmlegen.' : `Die Datei ${old.source} gehört meist zu einem Paket. Ein Update des Pakets kann deine Änderung überschreiben.`);
        w.content.append(...[later(ctx), warn, field('Befehl', command, 'Läuft mit der Shell /bin/sh. Ein %-Zeichen braucht in cron einen umgekehrten Schrägstrich davor.'), who,
            field('Wie oft', kind), ...Object.values(parts), preview, field('Kommentar', note), enabled].filter(Boolean));
        w.ok.textContent = old ? 'Speichern' : 'Anlegen';
        submit(w, ctx, Cron, 'save', () => {
            if (!good) { window.bastionToast('Der Zeitplan passt noch nicht.', 'error'); return null; }
            if (!command.value.trim()) { window.bastionToast('Der Befehl fehlt.', 'error'); command.focus(); return null; }
            return { file: old?.source ?? null, line: old?.id ?? null, wasOn: old ? old.state !== 'Aus' : true, user: user.value.trim(), when: build(), command: command.value.replace(/\s*\n\s*/g, ' ').trim(), comment: note.value.trim() || null, enabled: enabled.input.checked };
        });
        update(); command.focus();
        if (!ctx.online) return;
        const info = await load(w, ctx, Cron, 'inspect', {});
        if (!info) return;
        if (!info.cron && !old) w.content.prepend(el('div', 'notice error-box', 'Auf diesem Gerät ist cron nicht installiert.'));
        const users = [...new Set([...(info.users || []), old?.account].filter(Boolean))];
        if (fixed) return;
        if (users.length) { user = select(users.map(u => [u, u]), account); who.replaceWith(userField()); } else user.disabled = false;
    }

    const short = r => (r.title || '').length > 90 ? r.title.slice(0, 90) + ' …' : r.title;
    window.bastionAreas.add(Cron, {
        create: ctx => ctx.can('save') && ctx.platform !== 'windows' ? { label: 'Neuer Cronjob …', run: () => dialog(ctx, null) } : null,
        row: (r, ctx) => r.kind !== 'user' && r.kind !== 'system' ? [] : [
            ctx.can('save') && { key: 'edit', label: 'Bearbeiten …', run: () => dialog(ctx, r) },
            ctx.can('run') && ctx.online && ctx.platform === 'linux' && { key: 'run', label: 'Jetzt ausführen …', run: confirmAnd(ctx, Cron, 'run', `Diesen Befehl jetzt als „${r.account}“ auf ${ctx.name} ausführen?`, { ok: 'Ausführen', items: [short(r)] }, key(r)) },
            ctx.can('toggle') && { key: 'toggle', label: r.state === 'Aus' ? 'Einschalten' : 'Ausschalten', run: () => send(ctx, Cron, 'toggle', key(r)) },
            ctx.can('delete') && { key: 'delete', label: 'Löschen …', danger: true, run: confirmAnd(ctx, Cron, 'delete', `Diesen Cronjob von ${ctx.name} löschen? Die alte Fassung der Datei hebt der Agent auf dem Gerät auf.${system(r) ? ' Die Zeile gehört zum System oder zu einem Paket.' : ''}`, { ok: 'Löschen', danger: true, items: [short(r)] }, key(r)) },
        ].filter(Boolean),
        bulk: ctx => ctx.can('delete') ? { one: 'Cronjob', many: 'Cronjobs', text: () => 'Die alte Fassung der Dateien hebt der Agent auf dem Gerät auf.', name: short, locked: r => r.kind !== 'user' && r.kind !== 'system', send: r => send(ctx, Cron, 'delete', key(r), { quiet: true }) } : null,
    });

    // ---------------- Netzlaufwerke ----------------
    // Ein Netzlaufwerk gehört zur Anmeldung des Benutzers, der Dienst sieht es nicht. Deshalb läuft der Dateibrowser hier mit seinen Rechten.
    window.bastionAreas.add('sys.drives', {
        row: (r, ctx) => ctx.can('open') && ctx.online && ctx.platform === 'windows' && r.session ? [{ key: 'open', label: 'Im Dateibrowser öffnen', run: () => window.bastionPopup.post(ctx.id, ctx.name, `/devices/${ctx.id}?handler=Files#${encodeURIComponent(r.title + '\\')}`, 'bastion-files-' + ctx.id.replace(/-/g, ''), '1200x800', { account: r.account }) }] : [],
    });

    // ---------------- Standardprogramme ----------------
    const Defaults = 'sys.defaults';
    async function defaultsDialog(ctx) {
        if (ctx.platform !== 'windows' || !ctx.online) { window.bastionAlert(ctx.platform !== 'windows' ? 'Standardprogramme lassen sich nur unter Windows vorgeben.' : `${ctx.name} ist offline. Welche Programme zur Auswahl stehen, weiß nur das Gerät selbst.`); return; }
        const w = window.bastionDialog(`Standardprogramme auf ${ctx.name}`, 'wide');
        w.ok.textContent = 'Speichern';
        const info = await load(w, ctx, Defaults, 'inspect', {}, 'Installierte Programme werden vom Gerät gelesen …');
        if (!info) return;
        const picks = new Map(), note = (cls, ...kids) => window.bastionAreas.notice(cls, ...kids);
        const once = check('Nur einmal umstellen, danach darf jeder selbst wechseln', info.once && info.canOnce, null, info.canOnce ? 'Ohne Haken stellt Windows bei jeder Anmeldung wieder auf deine Auswahl um.' : 'Das geht erst ab Windows 11 22H2. Hier stellt Windows bei jeder Anmeldung wieder um.');
        once.input.disabled = !info.canOnce;
        const grid = el('div', 'power-grid');
        for (const t of info.types) {
            if (!t.programs.length) continue;
            const s = select([['', 'Nicht vorgeben'], ...t.programs.map(p => [p.id, p.name])], t.chosen || '');
            s.setAttribute('aria-label', t.title); s.disabled = !!info.locked; picks.set(t.key, s); grid.append(el('span', 'power-label', t.title), s);
        }
        w.content.append(...[info.locked ? note('warn-box', info.locked) : note('info-box', info.joined ? 'Windows übernimmt die Vorgabe, wenn sich ein Benutzer das nächste Mal anmeldet.' : 'Dieses Gerät ist in keiner Domäne und nicht in Entra ID. Windows übernimmt die Vorgabe dann nur für Benutzer, die sich zum ersten Mal anmelden. Wer schon ein Profil hat, muss selbst wechseln: Einstellungen, Apps, Standard-Apps.'),
            grid, info.joined && !info.locked && once].filter(Boolean));
        w.ok.disabled = !!info.locked;
        const had = info.types.some(t => t.chosen);
        submit(w, ctx, Defaults, 'save', () => {
            const choices = Object.fromEntries([...picks].filter(([, s]) => s.value).map(([k, s]) => [k, s.value]));
            if (!Object.keys(choices).length && !had) { window.bastionToast('Du hast nichts ausgewählt.', 'info'); return null; }
            return { choices, once: info.joined && once.input.checked };
        });
    }
    window.bastionAreas.add(Defaults, { create: ctx => ctx.can('save') && (!ctx.platform || ctx.platform === 'windows') ? { label: 'Standardprogramme vorgeben …', run: () => defaultsDialog(ctx) } : null });

    // ---------------- Benutzerprofile ----------------
    const Profiles = 'sys.profiles', gone = 'Der ganze Ordner mit Desktop, Dokumenten und Einstellungen wird endgültig gelöscht, das lässt sich nicht rückgängig machen. Das Benutzerkonto selbst bleibt.';
    const about = r => [r.title, r.size ? size(r.size) : 'Größe unbekannt', r.used ? `zuletzt benutzt ${format('date', r.used)}` : 'nie benutzt'].join(', ');
    window.bastionAreas.add(Profiles, {
        row: (r, ctx) => ctx.can('delete') && ctx.online && ctx.platform === 'windows' && !r.locked ? [{ key: 'delete', label: 'Profil löschen …', danger: true, run: confirmAnd(ctx, Profiles, 'delete', `Dieses Profil von ${ctx.name} löschen? ${gone}`, { ok: 'Endgültig löschen', danger: true, items: [about(r), r.path] }, { id: r.id, path: r.path, title: r.title }) }] : [],
        bulk: ctx => ctx.can('delete') && ctx.platform === 'windows' ? { one: 'Profil', many: 'Profile', text: () => gone, name: about, locked: r => !!r.locked || !ctx.online, send: r => send(ctx, Profiles, 'delete', { id: r.id, path: r.path, title: r.title }, { quiet: true }) } : null,
    });
})();
