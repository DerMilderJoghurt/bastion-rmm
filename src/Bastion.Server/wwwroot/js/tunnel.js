// Bastion RMM – URL im Agentennetz: Adresszeile, zuletzt benutzte Ziele, Tunnel schließen.
(() => {
    'use strict';
    const root = document.querySelector('[data-tunnel]');
    if (!root) return;
    const token = root.dataset.token, target = root.dataset.target, device = root.dataset.device;
    const form = root.querySelector('[data-tunnel-form]'), input = form.querySelector('input[name="url"]');
    const frame = root.querySelector('[data-tunnel-frame]');
    const key = 'bastion-tunnel-recent-' + device;
    const recent = JSON.parse(localStorage.getItem(key) || '[]');
    root.querySelector('[data-tunnel-recent]').replaceChildren(...recent.map(u => Object.assign(document.createElement('option'), { value: u })));
    if (target) localStorage.setItem(key, JSON.stringify([target, ...recent.filter(u => u !== target)].slice(0, 12)));

    // Die Seite des Geräts meldet, wenn sie am Rahmen scheitert (siehe Shim in TunnelProxy.cs). Mehr als ein Hinweis folgt daraus nicht.
    const framed = root.querySelector('[data-tunnel-framed]');
    window.addEventListener('message', ev => {
        if (framed && ev.source === frame?.contentWindow && ev.data?.bastionTunnel === 'frame') framed.hidden = false;
    });

    form.addEventListener('submit', ev => {
        // Gleiches Ziel: nur im Rahmen navigieren, kein neuer Tunnel.
        if (!token || !frame) return;
        const value = input.value.trim();
        const withScheme = value.includes('://') ? value : 'http://' + value;
        let url;
        try { url = new URL(withScheme); } catch { return; }
        if (url.origin.toLowerCase() === target.toLowerCase()) {
            ev.preventDefault();
            frame.src = `/tunnel/${token}${url.pathname}${url.search}${url.hash}`;
            root.querySelectorAll('[data-tunnel-newtab]').forEach(a => { a.href = frame.src; });
            if (framed) framed.hidden = true;
        }
    });
    root.querySelector('[data-tunnel-reload]')?.addEventListener('click', () => { frame.src = frame.src; });
    // Umzug in den Tab: Das eigene Fenster wird nicht mehr gebraucht. Kurz warten, damit der Browser den Link noch öffnet.
    root.querySelectorAll('[data-tunnel-newtab]').forEach(a => a.addEventListener('click', () => {
        if (bastionPopup.floating()) setTimeout(() => bastionPopup.leave(() => { }), 300);
    }));
    // Im Overlay teilt sich der Verlauf mit der Seite darunter: nicht weiter zurück, als hier geblättert wurde.
    const before = history.length;
    root.querySelector('[data-tunnel-back]')?.addEventListener('click', () => { if (!window.bastionOverlay.self || history.length > before) history.back(); });

    const csrf = root.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
    const close = () => {
        if (!token) return;
        const body = new URLSearchParams({ t: token, __RequestVerificationToken: csrf });
        navigator.sendBeacon?.(`/devices/${device}/tunnel?handler=Close`, body);
    };
    bastionFresh.each(root, '[data-tunnel-end]', b => b.addEventListener('click', async () => {
        b.disabled = true;
        const body = new URLSearchParams({ t: b.dataset.tunnelEnd, __RequestVerificationToken: csrf });
        const ok = await fetch(`/devices/${device}/tunnel?handler=Close`, { method: 'POST', body }).then(r => r.ok, () => false);
        if (!ok) { b.disabled = false; return; }
        const list = b.closest('[data-tunnel-open]');
        b.closest('[data-tunnel-open-row]').remove();
        if (!list.querySelector('[data-tunnel-open-row]')) list.remove();
    }));
    root.querySelector('[data-tunnel-close]').addEventListener('click', () => {
        close();
        bastionPopup.leave(() => { location.href = `/devices/${device}`; });
    });
})();
