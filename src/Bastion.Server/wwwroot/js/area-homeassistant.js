// Bastion RMM – Home Assistant OS (ab 0.83.0): Sicherung anlegen, Apps steuern und Protokolle lesen.
(() => {
    'use strict';
    const { el, field, check, input, select } = window.bastionDom, { send, notice, submit } = window.bastionAreas;
    const System = 'ha.system', Apps = 'ha.apps', Backups = 'ha.backups', Parts = [['core', 'Home Assistant Core'], ['supervisor', 'Home Assistant Supervisor'], ['host', 'Betriebssystem']];
    const running = r => r.state === 'Läuft' || r.state === 'Startet';

    // ---- Protokolle ----
    function logs(ctx, area, ident) {
        const w = window.bastionDialog(`Protokoll von ${ctx.name}`, 'wide'), apps = (ctx.area?.(Apps) || []).map(a => [a.ident, a.title]);
        const source = select(area === System ? [...Parts, ...apps] : [[ident.ident, ident.title]], ident?.ident || 'core'), lines = select([['200', '200'], ['500', '500'], ['2000', '2.000'], ['5000', '5.000']], '500');
        const view = el('pre', 'logs-view', 'Lade …');
        let asked = 0;
        async function load() {
            const mine = ++asked;
            w.ok.disabled = true;
            const r = await send(ctx, area, 'log', { ident: source.value, lines: +lines.value }, { quiet: true });
            if (mine !== asked || !w.d.isConnected) return;
            w.ok.disabled = false;
            view.textContent = r.ok ? r.data?.text || 'Das Protokoll ist leer.' : r.message;
            view.scrollTop = view.scrollHeight;
        }
        w.d.dataset.noDraft = ''; source.disabled = area !== System;
        source.addEventListener('change', load); lines.addEventListener('change', load);
        w.content.append(el('div', 'token-pair', field('Quelle', source), field('Zeilen', lines)), view);
        w.cancel.textContent = 'Schließen'; w.ok.textContent = 'Neu laden'; w.ok.addEventListener('click', load);
        load();
    }

    // ---- Sicherung ----
    function backup(ctx) {
        const w = window.bastionDialog(`Sicherung auf ${ctx.name} anlegen`, 'backup-dialog');
        const name = input('', { max: 100, placeholder: 'Bastion mit Datum und Uhrzeit' }), kind = select([['full', 'Vollständig'], ['part', 'Nur ausgewählte Teile']], 'full');
        const core = check('Home Assistant Core mit allen Einstellungen', true), apps = (ctx.area?.(Apps) || []).map(a => ({ ident: a.ident, box: check(a.title, false) }));
        const history = check('Ohne den Verlauf (Datenbank)', false, null, 'Die Sicherung wird deutlich kleiner. Nach dem Zurückspielen fehlen dafür die alten Werte.');
        const parts = el('div', 'ha-parts', core, ...apps.map(a => a.box)), draw = () => { parts.hidden = kind.value === 'full'; };
        kind.addEventListener('change', draw); draw();
        w.content.append(field('Name', name), field('Umfang', kind), parts, history, notice('info-box', 'Die Sicherung liegt danach auf dem Gerät und in Home Assistant unter „Sicherungen“. Sie ist nicht mit einem Kennwort geschützt und wird nicht von selbst gelöscht.'));
        w.ok.textContent = 'Sicherung starten';
        submit(w, ctx, Backups, 'create', () => {
            const full = kind.value === 'full', chosen = apps.filter(a => a.box.input.checked).map(a => a.ident);
            if (!full && !core.input.checked && !chosen.length) { window.bastionToast('Bitte mindestens einen Teil auswählen.', 'error'); return null; }
            return { name: name.value.trim(), full, core: core.input.checked, apps: chosen, withoutHistory: history.input.checked };
        });
    }

    async function control(r, ctx, op) {
        const verb = op === 'stop' ? 'stoppen' : 'neu starten';
        if (op !== 'start' && !await window.bastionConfirm(`„${r.title}“ ${verb}? Solange die App nicht läuft, fehlt in Home Assistant, was sie dort erledigt.`, { ok: op === 'stop' ? 'Stoppen' : 'Neu starten' })) return;
        await send(ctx, Apps, op, { ident: r.ident, title: r.title });
    }

    window.bastionAreas.add(System, { extra: ctx => ctx.online && ctx.can('log') ? [{ label: 'Protokolle …', run: () => logs(ctx, System) }] : [] });
    window.bastionAreas.add(Backups, { extra: ctx => ctx.online && ctx.can('create') ? [{ label: 'Jetzt sichern …', run: () => backup(ctx) }] : [] });
    window.bastionAreas.add(Apps, {
        row: (r, ctx) => !ctx.online ? [] : [
            !r.own && !running(r) && ctx.can('start') && { key: 'start', label: 'Starten', run: () => control(r, ctx, 'start') },
            !r.own && running(r) && ctx.can('restart') && { key: 'restart', label: 'Neu starten …', run: () => control(r, ctx, 'restart') },
            !r.own && running(r) && ctx.can('stop') && { key: 'stop', label: 'Stoppen …', run: () => control(r, ctx, 'stop') },
            ctx.can('log') && { key: 'log', label: 'Protokoll …', run: () => logs(ctx, Apps, r) },
        ].filter(Boolean),
    });
})();
