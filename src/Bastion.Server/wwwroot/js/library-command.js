// Skript aus der Bibliothek als KI-Befehl speichern (ab 0.113.0). Der Befehl ist eine Kopie der freigegebenen Fassung, das Skript bleibt, wie es ist.
//   bastionScripts.command(id)    öffnet auf der Seite „KI-Befehle“ einen neuen Befehl, gespeichert und für die KI freigegeben wird er erst dort
// Ein KI-Befehl kennt keine Eingaben. Ihre Vorgaben stehen deshalb oben im Skript und lassen sich dort ändern, Kennwörter bleiben leer.
(() => {
    'use strict';
    const S = window.bastionScripts, Max = 30000;
    const quote = t => `'${String(t).replaceAll("'", "''")}'`, line = t => String(t ?? '').replace(/\s*\r?\n\s*/g, ' ');

    /** Der param-Block bis zur schließenden Klammer, leer = keiner. */
    function params(text) {
        const start = /^(?:\s|#[^\n]*\n|<#[\s\S]*?#>|\[[^\n]*\]\s*\n)*param\s*\(/i.exec(text);
        if (!start) return '';
        let depth = 0;
        for (let i = start[0].length - 1; i < text.length; i++) {
            if (text[i] === '(') depth++;
            else if (text[i] === ')' && --depth === 0) return text.slice(0, i + 1);
        }
        return text;
    }

    function powershell(text, inputs) {
        const value = i => i.type === 'number' ? String(Number(i.default) || 0) : i.type === 'bool' ? (i.default === 'true' ? '$true' : '$false') : i.type === 'date' ? `[datetime]${quote(i.default)}` : quote(i.default);
        const head = params(text), inside = i => new RegExp(`\\$${i.name}\\b`, 'i').test(head), left = i => i.type === 'password' || !i.default;
        const one = (i, pre, name) => `${pre}${left(i) ? '# ' : ''}${name} = ${left(i) ? "''" : value(i)}  # ${line(i.label || i.name)}`;
        const own = inputs.filter(inside), top = inputs.filter(i => !inside(i)).map(i => one(i, '', '$' + i.name)).join('\n');
        if (!own.length) return top ? `${top}\n\n${text}` : text;
        // Der param-Block muss am Anfang stehen, deshalb läuft das Skript als Block und bekommt die Werte als Parameter.
        return `${top ? top + '\n' : ''}$werte = @{\n${own.map(i => one(i, '    ', i.name)).join('\n')}\n}\n. {\n${text}\n} @werte`;
    }

    const after = (text, first, top) => first ? `${first}\n${top}\n\n${text.slice(first.length).replace(/^\r?\n/, '')}` : `${top}\n\n${text}`;
    function fill(d) {
        const text = d.script.replaceAll('\r\n', '\n'), list = d.inputs ?? [];
        if (!list.length) return text;
        if (d.shell === 'powershell') return powershell(text, list);
        const value = i => i.type === 'password' ? '' : line(i.default);
        if (d.shell === 'cmd') return after(text, /^@?echo off[^\n]*/i.exec(text)?.[0], list.map(i => `rem ${line(i.label || i.name)}\nset "${i.name}=${value(i)}"`).join('\n'));
        return after(text, /^#![^\n]*/.exec(text)?.[0], list.map(i => `export ${i.name}='${value(i).replaceAll("'", "'\\''")}'  # ${line(i.label || i.name)}`).join('\n'));
    }

    async function command(id) {
        const now = await S.get('Script', { id });
        if (!now) return;
        const active = now.versions.find(v => v.active);
        if (!active) { bastionToast('Dieses Skript ist noch nicht freigegeben. Prüfe es zuerst.', 'warn'); return; }
        const s = active.id === now.version ? now : await S.get('Script', { id, version: active.id });
        if (!s) return;
        const d = s.definition, text = fill(d);
        if (text.length > Max) { bastionToast('Das Skript ist zu lang. Ein KI-Befehl fasst höchstens 30.000 Zeichen.', 'warn'); return; }
        const given = { name: s.name.slice(0, 100), description: String(s.description ?? ''), seconds: Math.min(d.seconds, 3600), windowsShell: d.shell === 'cmd' ? 'cmd' : 'powershell' };
        if (d.shell !== 'bash') given.windows = text;
        else {
            if (d.platforms.includes('linux')) given.linux = text;
            if (d.platforms.includes('macos')) given.mac = text;
            if (!given.linux && !given.mac) given.linux = text;
        }
        const notes = [];
        if (d.inputs?.length) notes.push('Die Eingaben stehen mit ihren Vorgaben oben im Skript.');
        if (d.inputs?.some(i => i.type === 'password')) notes.push('Kennwörter sind nicht dabei und gehören auch nicht in einen KI-Befehl.');
        if (d.user) notes.push('Der KI-Befehl läuft als SYSTEM, nicht als angemeldeter Benutzer.');
        if (d.shell === 'powershell' && (d.edition === '7' || d.bits === 32)) notes.push('Der KI-Befehl läuft mit PowerShell 5.1 in 64 Bit.');
        given.note = notes.map(n => bastionSay(n)).join(' ');
        sessionStorage.setItem('bastion.command.new', JSON.stringify(given));
        window.open('/ai-commands?new=ai', '_blank');
        sessionStorage.removeItem('bastion.command.new');
    }
    Object.assign(S, { command, commandText: fill });
})();
