// Netzwerkgerät hinzufügen oder bearbeiten (ab 0.66.0), von jeder Seite aus:
// bastionNetworkDevice({ id }) zum Bearbeiten, bastionNetworkDevice({ customer, monitorId, name, host, … }) zum Anlegen. fertig(antwort) nach dem Speichern.
(() => {
    'use strict';
    const Url = '/network-devices/form';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

    window.bastionNetworkDevice = async (values, done) => {
        let html;
        try {
            const r = await fetch(`${Url}?${new URLSearchParams(Object.entries(values).filter(([, v]) => v != null && v !== ''))}`, { cache: 'no-store' });
            if (!r.ok || r.redirected) throw new Error(r.status === 403 ? window.bastionDenied() : 'Der Dialog konnte nicht geladen werden.');
            html = await r.text();
        } catch (e) { window.bastionToast(e.message, 'error'); return; }
        document.querySelector('[data-nd-dialog]')?.remove();
        const dialog = new DOMParser().parseFromString(html, 'text/html').querySelector('[data-nd-dialog]');
        if (!dialog) return;
        document.body.append(dialog);
        bind(dialog, done);
        dialog.showModal();
    };

    /** Weboberfläche, SSH oder RDP eines Netzwerkgeräts (net: NetworkDeviceLink). Der Weg führt immer über das überwachende Gerät. */
    window.bastionNetworkOpen = (net, id, name, how) => {
        if (how === 'tunnel') bastionPopup.post(net.monitor, net.monitorName, `/devices/${net.monitor}/tunnel`, 'bastion-tunnel-' + id.replaceAll('-', ''), '1400x900', { url: net.web });
        else if (how === 'vpn') bastionConnect(net.monitor, net.monitorName, 'network', { web: net.vpnWeb, webName: name });
        else bastionConnect(net.monitor, name, how, { host: net.address });
    };

    function bind(dialog, done) {
        const $ = s => dialog.querySelector(s), $$ = s => [...dialog.querySelectorAll(s)];
        const form = $('[data-nd-form]'), customers = JSON.parse(dialog.dataset.customers);
        // Was der Benutzer nicht ändern darf, bleibt zu sehen und wird unverändert mitgeschickt (NetworkDeviceService.Details sagt, was wozu gehört).
        const Details = ['Name', 'Kind', 'Customer', 'Site', 'WebPort', 'WebScheme', 'AutoRefresh', 'RefreshMinutes', 'SnmpWalkMax', 'SnmpWalkVendor'], shut = dialog.dataset.closed;
        if (shut) for (const e of form.elements) if (e.name && e.type !== 'hidden' && Details.includes(e.name) === (shut === 'details')) (e.closest('label') ?? e).inert = true;
        const customer = $('[data-nd-customer]'), site = $('[data-nd-site]'), monitor = $('[data-nd-monitor]');
        const result = $('[data-nd-result]'), save = $('[data-nd-save]'), test = $('[data-nd-test]');
        $$('[data-nd-close]').forEach(b => b.addEventListener('click', () => dialog.close()));
        dialog.addEventListener('close', () => dialog.remove());

        const fill = (select, empty, options, value) => {
            select.replaceChildren(new Option(empty, ''), ...options);
            select.value = options.some(o => o.value === value) ? value : '';
            select.disabled = !options.length;
        };
        function lists(keepSite, keepMonitor) {
            const c = customers.find(x => x.id === customer.value);
            fill(site, 'Kein Standort', (c?.sites ?? []).map(s => new Option(s.name, s.id)), keepSite);
            const monitors = c?.monitors ?? [];
            fill(monitor, c && !monitors.length ? 'Kein Gerät mit Agent' : 'Gerät wählen …', monitors.map(m => {
                const o = new Option(m.name + ` · ${m.site}` + (m.note ? ` (${m.note})` : ''), m.id);
                return o;
            }), keepMonitor);
        }
        customer.addEventListener('change', () => lists('', ''));
        lists(dialog.dataset.site, dialog.dataset.monitor);

        const field = name => form.elements[name];
        function show() {
            const v3 = field('SnmpVersion').value === '3', level = field('SnmpLevel').value, auth = v3 && level !== 'noAuthNoPriv', priv = v3 && level === 'authPriv';
            const set = (selector, on) => $$(selector).forEach(e => { e.hidden = !on; });
            set('[data-nd-part=snmp]', field('Snmp').checked);
            set('[data-nd-part=tr064]', field('Tr064').checked);
            set('[data-nd-part=ssh]', field('Ssh').checked);
            set('[data-nd-part=rest]', field('Rest').checked);
            set('[data-nd-part=vmware]', field('Vmware').checked);
            $('[data-nd-plain-note]').hidden = field('RestTls').checked;
            set('[data-nd-part=refresh]', field('Snmp').checked || field('Ssh').checked || field('Rest').checked || field('Vmware').checked);
            const byKey = field('SshLogin').value === 'key';
            set('[data-nd-ssh-key]', byKey); set('[data-nd-ssh-password]', !byKey);
            set('[data-nd-v2]', !v3); set('[data-nd-v3]', v3); set('[data-nd-auth]', auth); set('[data-nd-priv]', priv);
            $('[data-nd-weak-note]').hidden = !(auth && field('SnmpAuth').value === 'MD5' || priv && field('SnmpPrivacy').value === 'DES');
            field('RefreshMinutes').disabled = !field('AutoRefresh').checked;
        }
        form.addEventListener('change', show);
        show();
        $('[data-nd-key-file]').addEventListener('change', async e => {
            const file = e.target.files[0];
            e.target.value = '';
            if (!file) return;
            if (file.size > 32768) { window.bastionToast('Das ist kein privater Schlüssel, die Datei ist zu groß.', 'error'); return; }
            field('SshKey').value = await file.text();
            field('SshKey').dispatchEvent(new Event('input', { bubbles: true }));
        });
        // Üblicher Port je nach Verschlüsselung, solange niemand einen eigenen eingetragen hat.
        field('RestTls').addEventListener('change', () => { const port = field('RestPort'); if (['80', '443', ''].includes(port.value)) port.value = field('RestTls').checked ? 443 : 80; });
        for (const name of ['Host', 'RestPort', 'RestTls', 'Monitor']) field(name).addEventListener('input', () => { field('RestCertificate').value = ''; });
        for (const name of ['Host', 'VmwarePort', 'Monitor']) field(name).addEventListener('input', () => { field('VmwareCertificate').value = ''; });
        // Der Schlüssel des Geräts gehört zu dieser Adresse.
        for (const name of ['Host', 'SshPort', 'Monitor']) field(name).addEventListener('input', () => { field('SshHostKey').value = ''; });
        // Ein früheres Testergebnis gilt nach einer Änderung nicht mehr.
        for (const type of ['input', 'change']) form.addEventListener(type, () => { result.hidden = true; });

        async function post(handler) {
            const body = new FormData(form), id = form.dataset.id;
            try {
                const r = await fetch(`${Url}?handler=${handler}${id ? '&id=' + id : ''}`, { method: 'POST', headers: { Accept: 'application/json' }, body });
                return r.ok && !r.redirected ? await r.json() : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
            } catch { return { ok: false, message: 'Bastion ist nicht erreichbar.' }; }
        }
        const report = (lines, busy) => {
            result.replaceChildren(...lines.map(l => {
                const row = el('div', 'nd-line' + (busy ? '' : l.ok ? ' ok' : l.soft ? '' : ' bad'));
                row.append(el('span', 'nd-mark', busy ? '…' : l.ok ? '✓' : l.soft ? '–' : '✕'));
                if (l.label) row.append(el('strong', '', l.label));
                row.append(el('span', '', l.text));
                if (l.key) field('SshHostKey').value = l.key;
                if (l.certificate) field('RestCertificate').value = l.certificate;
                if (l.vmware) field('VmwareCertificate').value = l.vmware;
                const other = l.other ?? l.otherCertificate ?? l.otherVmware;
                if (other) {
                    const accept = el('button', 'button secondary small', l.other ? 'Neuen Schlüssel annehmen' : 'Neues Zertifikat annehmen');
                    accept.type = 'button';
                    accept.addEventListener('click', async () => {
                        if (!await window.bastionConfirm(`${l.other ? 'Neuer Schlüssel' : 'Neues Zertifikat'}: ${other}. Nimm das nur an, wenn du weißt, warum es sich geändert hat, etwa nach einem Werksreset oder Gerätetausch. Sonst könnte jemand das Kennwort abfangen.`, { title: l.other ? 'Neuen SSH-Schlüssel annehmen?' : 'Neues Zertifikat annehmen?', ok: 'Annehmen' })) return;
                        field(l.other ? 'SshHostKey' : l.otherVmware ? 'VmwareCertificate' : 'RestCertificate').value = other;
                        test.click();
                    });
                    row.append(accept);
                }
                return row;
            }));
            result.hidden = false;
            result.scrollIntoView({ block: 'nearest' });
        };
        test.addEventListener('click', async () => {
            test.disabled = true;
            report([{ text: `Test läuft über ${monitor.selectedOptions[0]?.value ? monitor.selectedOptions[0].text.split(' · ')[0] : 'das Überwachungsgerät'}, das kann bis zu 40 Sekunden dauern.` }], true);
            const r = await post('Test');
            test.disabled = false;
            report(r.ok ? r.lines : [{ ok: false, text: r.message }]);
        });
        form.addEventListener('submit', async e => {
            e.preventDefault();
            const ping = field('Ping');
            if (ping.dataset.was && !ping.checked && !await window.bastionConfirm('Der automatische Ping-Check und seine Messungen werden gelöscht. Das Gerät löst dann bei einem Ausfall keinen Alarm mehr aus.', { title: 'Haken „Ping“ entfernen?', ok: 'Entfernen', danger: true })) return;
            save.disabled = true;
            const r = await post('Save');
            save.disabled = false;
            if (!r.ok) { report([{ ok: false, text: r.message }]); return; }
            window.bastionToast(r.message, 'ok');
            dialog.close();
            if (done) done(r); else location.href = r.href;
        });
    }

    document.addEventListener('click', e => {
        const open = e.target.closest?.('[data-network-open]');
        if (open) {
            const box = open.closest('[data-network-link]');
            open.closest('details.menu')?.removeAttribute('open');
            window.bastionNetworkOpen(JSON.parse(box.dataset.networkLink), box.dataset.id, box.dataset.name, open.dataset.networkOpen);
            return;
        }
        const b = e.target.closest?.('[data-network-device]');
        if (b) window.bastionNetworkDevice(JSON.parse(b.dataset.networkDevice || '{}'));
    });
})();
