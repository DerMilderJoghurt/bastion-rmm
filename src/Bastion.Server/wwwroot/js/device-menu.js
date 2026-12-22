// Rechtsklickmenü pro Gerät (ab 0.34.0 in der Geräteliste, ab 0.45.0 auch auf der Kunden- und Standortseite).
// Gilt für Zeilen mit data-device (Id), data-device-name, data-device-platform, data-device-online (1/0) und data-device-acts (Aktionen mit Recht, durch Leerzeichen getrennt).
(() => {
    'use strict';
    const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const el = (tag, cls) => { const e = document.createElement(tag); if (cls) e.className = cls; return e; };
    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const ctx = el('div', 'ctx-menu');
    ctx.hidden = true;
    ctx.setAttribute('role', 'menu');
    document.body.append(ctx);
    const svg = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const P = {
        remote: 'M3 4h18v12H3zM8 20h8M12 16v4M10 8l4 2-4 2z', files: 'M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z',
        shell: 'M5 8l4 4-4 4M11 16h8', events: 'M4 4h16v16H4zM8 9h8M8 13h8M8 17h5', registry: 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 16.5h7M16.5 13v7',
        wake: 'M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0M12 19.5h.01', tunnel: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18',
        maint: 'M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4l-2.6 2.6-2.4-.6-.6-2.4z',
        open: 'M3 4h18v12H3zM8 20h8M12 16v4', tab: 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5',
    };
    function popupSize(spec) {
        const [pw, ph] = spec.split('x').map(Number);
        const w = Math.min(screen.availWidth, pw), h = Math.min(screen.availHeight, ph);
        return `popup=yes,width=${w},height=${h},left=${Math.max(0, (screen.availWidth - w) / 2)},top=${Math.max(0, (screen.availHeight - h) / 2)}`;
    }
    // POST in ein eigenes Fenster (Fernwartung, Dateien, Shell), wie die Knöpfe auf der Geräteseite.
    function postPopup(url, target, size, fields = {}) {
        window.open('', target, popupSize(size))?.focus();
        const f = el('form'); f.method = 'post'; f.action = url; f.target = target; f.hidden = true;
        for (const [k, v] of Object.entries({ __RequestVerificationToken: token, ...fields })) { const i = el('input'); i.type = 'hidden'; i.name = k; i.value = v; f.append(i); }
        document.body.append(f); f.submit(); f.remove();
    }
    function openMenu(r, x, y) {
        const acts = new Set(r.acts || []);
        const win = r.platform === 'windows', on = r.online, n = r.id.replace(/-/g, '');
        const off = on ? '' : 'disabled data-tip="Gerät ist offline"';
        const sections = [];
        const item = (act, icon, label, attrs = '') => `<button type="button" class="menu-item" data-ctx="${act}" ${attrs}>${svg(icon)}${esc(label)}</button>`;
        const head = t => `<div class="menu-head">${esc(t)}</div>`;
        let first = '';
        if (acts.has('remote')) first += item('remote', P.remote, 'Bildschirm ansehen', off);
        if (acts.has('files')) first += item('files', P.files, 'Datei-Explorer', off);
        if (first) sections.push(first);
        if (acts.has('shell')) {
            const shells = win ? [['cmd', 'Eingabeaufforderung (cmd)'], ['powershell', 'Windows PowerShell'], ['pwsh', 'PowerShell 7+ (pwsh)']] : [['bash', 'bash'], ['sh', 'sh']];
            sections.push(head('Shell') + shells.map(([v, l]) => item('shell:' + v, P.shell, l, off)).join(''));
        }
        if (acts.has('power')) sections.push(item('wake', P.wake, 'Aufwecken (Wake-on-LAN)', on ? 'disabled data-tip="Gerät ist bereits eingeschaltet"' : ''));
        if (acts.has('tunnel')) sections.push(head('Remote') + item('tunnel', P.tunnel, 'URL im Agentennetz öffnen', off));
        if (win && (acts.has('events') || acts.has('registry')))
            sections.push(head('Systemwerkzeuge') + (acts.has('events') ? item('events', P.events, 'Ereignisanzeige', off) : '') + (acts.has('registry') ? item('registry', P.registry, 'Registrierungs-Editor', off) : ''));
        if (acts.has('maintenance')) sections.push(item('maint', P.maint, 'Wartungsmodus setzen …'));
        sections.push(item('open', P.open, 'Gerät öffnen') + item('tab', P.tab, 'In neuem Tab öffnen'));
        ctx.innerHTML = `<div class="ctx-title">${esc(r.name)}</div>` + sections.join('<div class="menu-sep"></div>');
        ctx.dataset.id = r.id;
        ctx.hidden = false;
        // Im Fenster halten.
        const w = ctx.offsetWidth, h = ctx.offsetHeight;
        ctx.style.left = Math.max(4, Math.min(x, window.innerWidth - w - 4)) + 'px';
        ctx.style.top = Math.max(4, Math.min(y, window.innerHeight - h - 4)) + 'px';
        ctx.querySelector('.menu-item:not([disabled])')?.focus();
        ctx._n = n;
    }
    const closeMenu = () => { ctx.hidden = true; };
    document.addEventListener('contextmenu', e => {
        const tr = e.target.closest('table.devices tbody tr[data-device]');
        if (!tr || e.shiftKey) return;   // Umschalt + Rechtsklick = Browsermenü
        const d = tr.dataset;
        const r = { id: d.device, name: d.deviceName, platform: d.devicePlatform, online: d.deviceOnline === '1', acts: (d.deviceActs || '').split(' ').filter(Boolean) };
        e.preventDefault();
        openMenu(r, e.clientX, e.clientY);
    });
    ctx.addEventListener('click', e => {
        const b = e.target.closest('[data-ctx]');
        if (!b || b.disabled) return;
        const id = ctx.dataset.id, n = ctx._n, act = b.dataset.ctx;
        closeMenu();
        if (act === 'remote') postPopup(`/devices/${id}?handler=Remote`, 'bastion-remote-' + n, '1440x900');
        else if (act === 'files') postPopup(`/devices/${id}?handler=Files`, 'bastion-files-' + n, '1200x800');
        else if (act.startsWith('shell:')) postPopup(`/devices/${id}/shell`, 'bastion-shell-' + n, '1100x700', { shell: act.slice(6) });
        else if (act === 'events') window.open(`/devices/${id}/events`, 'bastion-events-' + n, popupSize('1300x820'))?.focus();
        else if (act === 'registry') window.open(`/devices/${id}/registry`, 'bastion-registry-' + n, popupSize('1300x820'))?.focus();
        else if (act === 'tunnel') window.open(`/devices/${id}/tunnel`, 'bastion-tunnel-' + n, popupSize('1400x900'))?.focus();
        else if (act === 'wake') location.href = `/devices/${id}?open=wake-dialog`;
        else if (act === 'maint') location.href = `/devices/${id}?open=maintenance-dialog`;
        else if (act === 'open') location.href = `/devices/${id}`;
        else if (act === 'tab') window.open(`/devices/${id}`, '_blank');
    });
    document.addEventListener('mousedown', e => { if (!ctx.hidden && !ctx.contains(e.target)) closeMenu(); });
    document.addEventListener('keydown', e => {
        if (ctx.hidden) return;
        if (e.key === 'Escape') closeMenu();
        else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            const items = [...ctx.querySelectorAll('.menu-item:not([disabled])')];
            const i = items.indexOf(document.activeElement);
            items[(i + (e.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length]?.focus();
        }
    });
    window.addEventListener('scroll', closeMenu, true);
    window.addEventListener('blur', closeMenu);
})();
