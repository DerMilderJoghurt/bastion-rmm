// Schwachstellen-Scan starten (ab 0.69.0), von überall: <button data-vuln-scan="customer" data-target="…">.
(() => {
    'use strict';
    window.bastionVulnScan = async (level, target, customer) => {
        const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
        const body = new URLSearchParams({ level });
        if (target) body.set('target', target);
        if (customer) body.set('customer', customer);
        try {
            const r = await fetch('/security?handler=Scan', { method: 'POST', headers: { RequestVerificationToken: token }, body });
            if (!r.ok) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
            const res = await r.json();
            window.bastionToast(res.message, res.ok ? 'ok' : 'warn');
            return res.ok;
        } catch (e) { window.bastionToast(e.message || 'Der Scan ließ sich nicht starten.', 'error'); return false; }
    };
    document.addEventListener('click', e => {
        const b = e.target.closest('[data-vuln-scan]');
        if (b) window.bastionVulnScan(b.dataset.vulnScan, b.dataset.target);
    });
})();
