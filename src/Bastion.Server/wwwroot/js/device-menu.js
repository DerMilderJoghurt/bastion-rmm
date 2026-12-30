// Rechtsklickmenü pro Gerät (ab 0.34.0 in der Geräteliste, ab 0.45.0 auch auf der Kunden- und Standortseite).
// Gilt für Zeilen mit data-device (Id), data-device-name, data-device-platform, data-device-online (1/0) und data-device-acts (Aktionen mit Recht, je Zeile eine; Gesperrtes zusätzlich mit Grund: „shell=Gesperrt (…)“).
// Netzwerkgeräte ohne Agent haben zusätzlich data-device-net (NetworkDeviceLink als JSON). Der Weg zu ihnen führt über das überwachende Gerät.
(() => {
    'use strict';
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const P = {
        rustdesk: 'M3 4h18v12H3zM8 20h8M12 16v4M9 7.5L6.5 10 9 12.5M15 7.5l2.5 2.5-2.5 2.5',
        remote: 'M3 4h18v12H3zM8 20h8M12 16v4M10 8l4 2-4 2z', files: 'M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z',
        shell: 'M5 8l4 4-4 4M11 16h8', events: 'M4 4h16v16H4zM8 9h8M8 13h8M8 17h5', registry: 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 16.5h7M16.5 13v7',
        wake: 'M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0M12 19.5h.01', tunnel: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18',
        maint: 'M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4l-2.6 2.6-2.4-.6-.6-2.4z',
        vpn: 'M12 3l8 3v6c0 4.5-3.2 7.8-8 9-4.8-1.2-8-4.5-8-9V6z', net: 'M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4',
        autostart: 'M12 3v7M7.5 5.8a8 8 0 1 0 9 0', tasks: 'M12 7v5l3 3M12 21a9 9 0 1 1 0-18 9 9 0 0 1 0 18z',
        speed: 'M4.5 18a9 9 0 1 1 15 0M12 14l4-5M12 14h.01', scan: 'M12 12l6-6M4.9 4.9a10 10 0 1 0 14.2 0M8 8a5.7 5.7 0 1 0 8 0',
        power: 'M12 3v9M6.3 6.3a8 8 0 1 0 11.4 0', restart: 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', plan: 'M12 7v5l3 3M12 21a9 9 0 1 1 0-18 9 9 0 0 1 0 18z',
        script: 'M8 7l-5 5 5 5M16 7l5 5-5 5M13.500 5l-3 14', workflows: 'M4 4h6v6H4zM14 14h6v6h-6zM7 10v4a3 3 0 0 0 3 3h4',
        edit: 'M4 20l1-5L16 4l4 4L9 19zM14 6l4 4', open: 'M3 4h18v12H3zM8 20h8M12 16v4', tab: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5',
    };
    const show = window.bastionMenu, { item, sub } = show;

    /** Was zusammengehört, steht in einem Untermenü (ab 0.98.0). Ein einzelner Eintrag steht direkt im Menü. */
    const group = (icon, label, items) => { const own = items.filter(Boolean); return own.length > 1 ? sub(icon, label, own.join('')) : own.join(''); };

    /** extra = weitere Blöcke am Ende, other(act) bekommt deren Einträge. */
    function openMenu(r, x, y, extra = [], other = null) {
        const acts = new Set(), locked = new Map();
        for (const a of r.acts || []) { const at = a.indexOf('='); if (at < 0) acts.add(a); else locked.set(a.slice(0, at), a.slice(at + 1)); }
        /** Eine Regel für die Fernwartung geht vor, sonst gilt other (offline). */
        const lock = (fn, other = '') => locked.has(fn) ? `disabled data-tip="${esc(locked.get(fn))}"` : other;
        const win = r.platform === 'windows', on = r.online, net = r.net;
        const off = on ? '' : 'disabled data-tip="Gerät ist offline"', has = (act, make) => acts.has(act) ? make() : '';
        const sections = [item('open', P.open, 'Gerät öffnen') + item('tab', P.tab, 'In neuem Tab öffnen') + (!net && window.bastionAiAsk ? item('ai', window.bastionAiAsk.icon, 'KI fragen') : '') + window.bastionFavorite.item(net ? 'network' : 'device', r.id)];
        if (net) {
            const away = net.monitorOnline ? '' : 'disabled data-tip="Das überwachende Gerät ist offline"';
            sections.push(has('web', () => item('net:tunnel', P.tunnel, 'URL im Agentennetz öffnen', lock('web', away)))
                + has('vpnnet', () => item('net:vpn', P.vpn, 'Über VPN öffnen', lock('vpnnet', away)) + item('net:ssh', P.shell, 'SSH', lock('vpnnet', lock('ssh', away))) + item('net:rdp', P.open, 'RDP', lock('vpnnet', lock('rdp', away)))));
        }
        const shells = win ? [['cmd', 'Eingabeaufforderung (cmd)'], ['powershell', 'Windows PowerShell'], ['pwsh', 'PowerShell 7+ (pwsh)']] : [['bash', 'bash'], ['sh', 'sh']];
        const start = !net && acts.has('autostart'), tasks = !net && acts.has('tasks'), way = act => acts.has(act);
        sections.push([
            has('remote', () => item('remote', P.remote, 'Bildschirm ansehen', lock('remote', off))),
            has('rustdesk', () => item('rustdesk', P.rustdesk, 'RustDesk', lock('rustdesk'))),
            has('files', () => item('files', P.files, 'Datei-Explorer', lock('files', off))),
            has('shell', () => group(P.shell, 'Shell', shells.map(([v, l]) => item('shell:' + v, P.shell, l, lock('shell', off))))),
            !net && has('script', () => item('script', P.script, 'Skript ausführen …', lock('shell', off))),
            !net && group(P.vpn, 'VPN, SSH und RDP', [way('ports') && item('connect:ssh', P.shell, 'SSH', lock('ssh', off)), way('ports') && item('connect:rdp', P.open, 'RDP', lock('rdp', off)),
                way('vpn') && item('connect:device', P.vpn, 'VPN zum Gerät', lock('vpn', off)), way('vpnnet') && item('connect:network', P.net, 'VPN ins Agent-Netzwerk', lock('vpnnet', off))]),
            group(win ? P.events : P.autostart, win ? 'Windows ansehen' : 'Autostart und Aufgaben', [win && has('events', () => item('events', P.events, 'Ereignisanzeige', lock('events', off))),
                win && has('registry', () => item('registry', P.registry, 'Registrierungs-Editor', lock('registry', off))),
                start && item('autostart', P.autostart, 'Autostart', lock('autostart')), tasks && item('tasks', P.tasks, 'Geplante Aufgaben', lock('autostart'))]),
            group(P.net, 'Netzwerk', [!net && has('scan', () => item('scan', P.scan, 'Netzwerkscan', lock('vpnnet', off))), !net && has('speedtest', () => item('speedtest', P.speed, 'Speedtest')),
                has('tunnel', () => item('tunnel', P.tunnel, 'URL im Agentennetz öffnen', lock('web', off)))]),
        ].filter(Boolean).join(''));
        sections.push([
            !net && has('checks', () => item('checks', 'M4 12l5 5L20 6', 'Alle Checks ausführen', off)),
            has('workflows', () => item('workflows', P.workflows, 'Workflows …')),
            has('maintenance', () => item('maint', P.maint, 'Wartungsmodus setzen …')),
            !net && group(P.power, 'Neustart & Strom', [way('restart') && item('power:restart', P.restart, 'Sofort neu starten …', off), way('schedule') && item('schedule', P.plan, 'Neustart planen …'), way('shutdown') && item('power:shutdown', P.power, 'Sofort herunterfahren …', off),
                way('wake') && item('wake', P.wake, 'Aufwecken (Wake-on-LAN)', on ? 'disabled data-tip="Gerät ist bereits eingeschaltet"' : '')]),
            has('bitlocker', () => item('bitlocker', 'M6 11h12v9H6zM8 11V8a4 4 0 0 1 8 0v3', 'BitLocker …')),
            net && has('edit', () => item('net:edit', P.edit, 'Bearbeiten …')),
            has('move', () => item('move', 'M4 8h14M14 4l4 4-4 4M20 16H6M10 12l-4 4 4 4', 'Zu anderem Kunden verschieben …')),
        ].filter(Boolean).join(''));
        show(x, y, r.name, [...sections, ...extra], act => run(r, act) || other?.(act));
    }
    window.bastionDeviceMenu = openMenu;
    document.addEventListener('contextmenu', e => {
        const tr = e.target.closest('table.devices tbody tr[data-device]');
        if (!tr || e.shiftKey) return;   // Umschalt + Rechtsklick = Browsermenü
        const d = tr.dataset;
        const r = { id: d.device, name: d.deviceName, site: d.deviceSite || d.site, platform: d.devicePlatform, online: d.deviceOnline === '1', acts: (d.deviceActs || '').split('\n').filter(Boolean), net: d.deviceNet ? JSON.parse(d.deviceNet) : null };
        e.preventDefault();
        openMenu(r, e.clientX, e.clientY);
    });
    /** Alle eingeschalteten Checks eines Geräts, auch aus seinem Menü (ab 0.76.0). */
    async function runChecks(id, name) {
        // Offene Listen zeigen so lange „Ausführung angefordert“ (checks.js, alarms.js).
        const tell = busy => document.dispatchEvent(new CustomEvent('bastion:checks', { detail: { device: id, busy } }));
        window.bastionToast(`Die Checks auf „${name}“ laufen …`, 'info');
        tell(true);
        let r;
        try { r = await window.bastionDom.call(`/devices/${id}?handler=CheckRun`, {}); } catch (e) { r = { ok: false, message: e.message }; }
        if (!r.ok || document.body.dataset.quietRuns !== '1') window.bastionToast(r.message, r.ok ? { bad: 'error', warn: 'warn', unknown: 'warn' }[r.extra?.status] || 'ok' : 'error', 8000, { link: r.ok && !document.querySelector('[data-checks]') ? { href: `/devices/${id}?tab=checks`, text: bastionSay('Checks öffnen') } : null });
        tell(false);
    }
    document.querySelector('[data-checks-run]')?.addEventListener('click', e => { const b = e.currentTarget; b.closest('details')?.removeAttribute('open'); runChecks(b.dataset.checksRun, b.dataset.name); });
    /** false = das ist kein Eintrag eines Geräts. */
    function run({ id, name, site, net }, act) {
        const n = id.replace(/-/g, ''), href = net?.href ?? `/devices/${id}`;
        if (act === 'remote') bastionPopup.post(id, name, `/devices/${id}?handler=Remote`, 'bastion-remote-' + n, 'max');
        else if (act === 'ai') { const ask = `#ask=device:${id}`; if (window.bastionAiDock) window.bastionAiDock(ask); else location.href = '/assistant' + ask; }
        else if (act === 'rustdesk') bastionRustDesk(id);
        else if (act === 'files') bastionPopup.post(id, name, `/devices/${id}?handler=Files`, 'bastion-files-' + n, '1200x800');
        else if (act.startsWith('shell:')) bastionPopup.post(id, name, `/devices/${id}/shell`, 'bastion-shell-' + n, '1100x700', { shell: act.slice(6) });
        else if (act === 'events') bastionPopup.open(id, name, `/devices/${id}/events`, 'bastion-events-' + n, '1300x820');
        else if (act === 'registry') bastionPopup.open(id, name, `/devices/${id}/registry`, 'bastion-registry-' + n, '1300x820');
        else if (act === 'autostart') bastionPopup.open(id, name, `/devices/${id}/autostart`, 'bastion-autostart-' + n, '1300x820', true);
        else if (act === 'tasks') bastionPopup.open(id, name, `/devices/${id}/tasks`, 'bastion-tasks-' + n, '1400x820', true);
        else if (act === 'checks') runChecks(id, name);
        else if (act === 'script') window.bastionScripts.run(id, name);
        else if (act === 'workflows') window.bastionWorkflows.device(id, name);
        else if (act === 'speedtest') location.href = `/devices/${id}?open=speedtest-dialog`;
        else if (act === 'scan') bastionPopup.open(id, name, `/devices/${id}/network`, 'bastion-scan-' + n, '1500x900');
        else if (act === 'tunnel') bastionPopup.open(id, name, `/devices/${id}/tunnel`, 'bastion-tunnel-' + n, '1400x900');
        else if (act.startsWith('connect:')) bastionConnect(id, name, act.slice(8));
        else if (act === 'wake') location.href = `/devices/${id}?open=wake-dialog`;
        // Das Fenster auf der Geräteseite fragt nach, bevor etwas passiert.
        else if (act.startsWith('power:')) location.href = `/devices/${id}?open=power-dialog:${act.slice(6)}`;
        else if (act === 'schedule') location.href = `/devices/${id}?open=schedule-dialog`;
        else if (act === 'maint') bastionMaintain(`${net ? 'network' : 'device'}:${id}`);
        else if (act === 'bitlocker') location.href = `/devices/${id}?open=bitlocker-dialog`;
        else if (act === 'move') bastionMove([{ id, name, site: site || '' }]);
        else if (act === 'favorite') window.bastionFavorite.toggle(net ? 'network' : 'device', id);
        else if (act === 'open') location.href = href;
        else if (act === 'tab') window.open(href, '_blank');
        else if (act === 'net:edit') bastionNetworkDevice({ id }, () => location.reload());
        else if (act.startsWith('net:')) bastionNetworkOpen(net, id, name, act.slice(4));
        else return false;
        return true;
    }
})();
