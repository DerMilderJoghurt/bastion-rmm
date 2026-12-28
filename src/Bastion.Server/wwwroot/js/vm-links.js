// Bastion RMM – Sprung von der VM auf dem Host zu ihrem Gerät (ab 0.76.1), für die Reiter Hyper-V und Proxmox.
// Die Geräte stehen als JSON in data-vm-devices am Reiter. „?guest=…“ in der Adresse öffnet genau diese VM.
(() => {
    'use strict';
    const Icon = '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/></svg>';
    window.bastionVmLinks = root => {
        const devices = JSON.parse(root.dataset.vmDevices || '{}');
        let wanted = new URLSearchParams(location.search).get('guest');
        const link = (id, cls, text) => {
            const device = devices[id];
            if (!device) return null;
            const a = document.createElement('a');
            a.className = cls; a.href = `/devices/${device.id}`; a.dataset.menu = 'Gerät öffnen'; a.dataset.tip = bastionSay(`Gerät „${device.name}“ öffnen`);
            a.innerHTML = Icon; a.append(text || device.name);
            a.addEventListener('click', e => e.stopPropagation());
            return a;
        };
        return {
            // In der Zeile steht der Name des Geräts nur, wenn er anders ist als der der VM.
            row: (id, name) => link(id, 'vm-device', devices[id] && devices[id].name.toLowerCase() === (name || '').toLowerCase() ? 'Zum Gerät' : ''),
            button: id => link(id, 'button secondary small', 'Zum Gerät'),
            /** Öffnet einmal die VM aus der Adresse. */
            open(items, show) {
                if (!wanted || !items.length) return;
                const item = items.find(i => i.id === wanted), missing = !item;
                wanted = null;
                history.replaceState(history.state, '', location.pathname + location.search.replace(/[?&]guest=[^&]*/, ''));
                if (missing) window.bastionToast('Diese VM meldet der Host gerade nicht.', 'error', 6000);
                else show(item);
            },
        };
    };
})();
