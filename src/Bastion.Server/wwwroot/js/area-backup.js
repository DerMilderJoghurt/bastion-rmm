// Bastion RMM – Sicherungen im Inventar (ab 0.71.0): starten, abbrechen und Einzelheiten eines Laufs. Fenster und Bausteine stehen seit 0.102.0 in backup-kit.js.
(() => {
    'use strict';
    const { call } = window.bastionDom, { format } = window.bastionAreas, B = window.bastionBackups, Results = { ok: 'Erfolgreich', warn: 'Mit Warnung', bad: 'Fehlgeschlagen' };
    const length = s => s >= 3600 ? `${Math.floor(s / 3600)} Std. ${Math.floor(s % 3600 / 60)} Min.` : s >= 60 ? `${Math.floor(s / 60)} Min.` : `${s} Sek.`;
    /** Zeile aus dem Inventar in der Form, die das Gerät und die Seite „Backups“ benutzen. */
    const job = r => ({ title: r.title, product: r.product, type: r.type, id: r.id, modes: r.modes || '', stops: r.stops || '', locked: r.locked, running: r.running === 1, percent: r.percent, begun: r.begun, next: r.next, target: r.target, note: r.note,
        failed: (r.failed || '').split('\n').filter(Boolean).map(l => { const [id, name] = l.split('\t'); return { id, name: name || id }; }) });

    /** Maschinen und Protokoll holt erst der Klick. */
    async function more(r, device) {
        if (!r.more) return [];
        let d;
        try { d = await call(`/devices/${device}?handler=BackupRun&${new URLSearchParams({ product: r.product, title: r.title, start: r.start, job: r.id ?? '' })}`); }
        catch { window.bastionToast('Die Einzelheiten konnten nicht geladen werden.', 'error'); return []; }
        const objects = (d.objects || '').split('\n').filter(Boolean).map(line => {
            const [name, result, processed, read, sent, seconds, note] = line.split('\t'), size = (label, n) => n && `${label}: ${format('bytes', n)}`;
            return { name, value: [Results[result], size('Verarbeitet', processed), size('Gelesen', read), size('Übertragen', sent), seconds && `Dauer: ${length(+seconds)}`].filter(Boolean).map(B.say).join(' · ') + (note ? '\n' + B.say(note) : '') || '—', mono: false };
        });
        return [d.help?.steps && { title: 'Was hilft', facts: d.help.steps.map((s, i) => ({ name: `${i + 1}.`, value: s })) }, objects.length && { title: 'Gesicherte Systeme', facts: objects }, d.log && { title: 'Protokoll', facts: [{ name: 'Einträge', value: d.log, mono: true, long: true }] }].filter(Boolean);
    }

    window.bastionAreas.add('sys.backup', { row: (r, ctx) => B.actions(job(r), ctx).filter(a => !a.off && ['start', 'failed', 'full', 'stop'].includes(a.key)) });
    window.bastionAreas.add('sys.backupruns', { more });
})();
