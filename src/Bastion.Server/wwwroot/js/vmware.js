// Bastion RMM – ESXi und vCenter (ab 0.105.0): was die Seite zusätzlich zu server-service.js kann. Konsole und Weboberfläche, Sprung vom Alarm zum Betroffenen und „In Bastion melden …“.
(() => {
    'use strict';
    const { el, icon, button, call, field, select, copy } = window.bastionDom;
    const I = {
        console: 'M5 8l4 4-4 4M11 16h8', globe: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18', eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z',
        camera: 'M4 7h3l2-3h6l2 3h3v13H4zM12 16a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7z', bell: 'M6 17V11a6 6 0 0 1 12 0v6l2 2H4zM10 21h4', copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
    };
    const Places = { vms: 'VM anzeigen', stores: 'Datenspeicher anzeigen', hosts: 'Host anzeigen', networks: 'Netzwerk anzeigen' };

    window.bastionServiceExtra = { ...window.bastionServiceExtra, vmware(api) {
        const { root, id, name, base } = api, link = JSON.parse(root.dataset.link), facts = () => api.state?.facts || {};

        /** Öffnet die Weboberfläche des Hosts oder vCenters, wenn möglich gleich an der richtigen Stelle. */
        function web(path = '', how = 'tunnel') { window.bastionNetworkOpen({ ...link, web: link.web.replace(/\/$/, '') + path, vpnWeb: link.vpnWeb.replace(/\/$/, '') + path }, id, name, how); }
        /** null = das Recht fehlt, sonst der Grund, warum es gerade nicht geht, leer = es geht. */
        const may = act => !link.acts.includes(act) ? null : link.acts.find(a => a.startsWith(act + '='))?.slice(act.length + 1) || (link.monitorOnline ? '' : root.dataset.offline);
        const webItem = path => may('web') === null ? [] : [{ key: 'web', label: 'In der Weboberfläche öffnen', icon: I.globe, off: may('web'), run: () => web(path) }];
        const place = (kind, ref) => facts().vcenter ? `/ui/app/${kind === 'VirtualMachine' ? 'vm' : kind === 'HostSystem' ? 'host' : 'datastore'};nav=${kind === 'Datastore' ? 's' : kind === 'HostSystem' ? 'h' : 'v'}/urn:vmomi:${kind}:${ref}:${facts().instance || ''}/summary`
            : kind === 'VirtualMachine' ? `/ui/#/host/vms/${ref}` : kind === 'Datastore' ? `/ui/#/host/storage/datastores/${ref}` : '/ui/';
        const consoleOf = vm => facts().vcenter ? `/ui/webconsole.html?vmId=${encodeURIComponent(vm.id)}&vmName=${encodeURIComponent(vm.title)}&serverGuid=${encodeURIComponent(facts().instance || '')}&locale=${bastionLang.dates}` : `/ui/#/console/${encodeURIComponent(vm.id)}`;

        // ---- „In Bastion melden …“ ----
        const canReport = !!root.dataset.report, canSet = !!root.dataset.reportEdit;
        const toggle = (title, text, on) => {
            const input = el('input'); input.type = 'checkbox'; input.checked = on; input.disabled = !canSet;
            const box = el('label', 'asg-switch vm-switch', el('span', null, el('strong', null, title), el('small', 'muted block', text)), input, el('span', 'asg-switch-track'));
            return { box, input };
        };
        async function report() {
            let now;
            try { now = await call(`${base}?handler=Report`); } catch (e) { api.toast(e.message, 'error'); return; }
            const w = window.bastionDialog('VMware-Alarme in Bastion melden', 'vm-report'), center = now.center || (facts().vcenter ? name : '');
            const on = toggle('Als Alarm in Bastion melden', 'Die Alarme stehen dann auch unter „Alarme“ und lösen dort dasselbe aus wie jeder andere Check. Ab Werk aus.', now.on);
            const choice = (value, title, text) => {
                const i = el('input'); i.type = 'radio'; i.name = 'level'; i.value = value; i.checked = now.level === value; i.disabled = !canSet;
                return el('label', 'vm-choice', i, el('span', null, el('strong', null, title), el('small', 'muted block', text)));
            };
            const levels = el('div', 'vm-choices', choice('red', 'Nur rote', 'Gelbe siehst du weiter nur auf dieser Seite.'), choice('both', 'Rote und gelbe', 'Meldet auch Warnungen, zum Beispiel Datenspeicher, die sich langsam füllen.'));
            const times = [0, 5, 10, 15, 30, 60, 120, 240, 1440], minutes = select([...new Set([...times, now.minutes])].sort((a, b) => a - b).map(m => [String(m), m === 0 ? 'Sofort' : m === 60 ? '1 Stunde' : m === 1440 ? '1 Tag' : m > 60 && m % 60 === 0 ? `${m / 60} Stunden` : `${m} Minuten`]), String(now.minutes));
            minutes.name = 'minutes';
            const scope = now.center ? select([['1', `Alles unter ${now.center}`], ['0', 'Nur dieser Host']], now.all ? '1' : '0') : null;
            const skip = toggle(center ? 'Im vCenter bestätigte nicht melden' : 'Bestätigte nicht melden', center ? 'Hat jemand den Alarm dort schon bestätigt, bleibt Bastion still.' : 'Hat jemand den Alarm hier schon bestätigt, bleibt Bastion still.', now.skip);
            const more = el('div', 'vm-more', levels, el('div', 'sv-fields', field('Erst melden nach', minutes), scope && field('Gilt für', scope)), skip.box);
            const sync = () => { more.hidden = !on.input.checked; };
            on.input.addEventListener('change', sync); sync();
            for (const s of [minutes, scope]) if (s) s.disabled = !canSet;
            w.content.append(on.box, more, el('p', 'fine', 'Dahinter steckt der Check „VMware-Alarme“. Du findest ihn auch bei den Checks des Geräts.'));
            w.ok.textContent = 'Speichern'; w.ok.type = 'submit';
            if (!canSet) { w.ok.disabled = true; w.ok.dataset.tip = 'Dafür fehlt dir das Recht, Checks zu ändern.'; }
            w.d.querySelector('form').addEventListener('submit', async () => {
                w.ok.disabled = true;
                let r;
                try { r = await call(`${base}?handler=Report`, { on: on.input.checked, level: w.d.querySelector('[name=level]:checked')?.value || 'red', minutes: minutes.value, skip: skip.input.checked, all: !scope || scope.value === '1' }); }
                catch (e) { r = { ok: false, message: e.message }; }
                w.ok.disabled = false;
                api.toast(r.message, r.ok ? 'ok' : 'error');
                if (r.ok) w.d.close();
            });
        }
        document.querySelector('[data-vmware-report]')?.addEventListener('click', e => { e.target.closest('details')?.removeAttribute('open'); report(); });
        document.querySelector('[data-vmware-web]')?.addEventListener('click', () => web());

        return {
            rows(table, rows) {
                const row = rows.length === 1 ? rows[0] : null, out = [];
                if (table === 'alarms' && row) {
                    if (Places[row.goTable] && row.goId && api.rowsOf(row.goTable).some(r => r.id === row.goId)) out.push({ key: 'go', label: Places[row.goTable], icon: I.eye, run: () => api.show(row.goTable, row.target) });
                    const snaps = row.goTable === 'vms' && api.rowsOf('snapshots').some(s => s.vmId === row.goId) ? row.target : row.goTable === 'stores' && api.rowsOf('snapshots').length ? '' : null;
                    if (snaps !== null) out.push({ key: 'snaps', label: 'Snapshots anzeigen', icon: I.camera, run: () => api.show('snapshots', snaps) });
                    out.push({ key: 'text', label: 'Text kopieren', icon: I.copy, run: () => copy([`${row.title}: ${row.target || name}`, row.detail].filter(Boolean).join('\n')) });
                }
                if (table === 'alarms' && canReport) out.push({ key: 'report', label: 'In Bastion melden …', icon: I.bell, run: report });
                if (table === 'vms' && row) {
                    if (api.rowsOf('snapshots').some(s => s.vmId === row.id)) out.push({ key: 'snaps', label: 'Snapshots anzeigen', icon: I.camera, run: () => api.show('snapshots', row.title) });
                    // Die Konsole von VMware läuft über eine dauernde Verbindung (WebSocket), die der Weg durch den Browser nicht durchreicht.
                    if (may('vpnnet') !== null) out.push({ key: 'console', label: 'Konsole (über Bastion Connect)', icon: I.console, quick: row.power === 'on', off: row.power === 'on' ? may('vpnnet') : 'Die VM ist aus', run: () => web(consoleOf(row), 'vpn') });
                    out.push(...webItem(place('VirtualMachine', row.id)));
                }
                if (row && (table === 'stores' || table === 'hosts')) out.push(...webItem(place(table === 'stores' ? 'Datastore' : 'HostSystem', row.id)));
                return out;
            },
            bar: table => table === 'alarms' && canReport ? [button('In Bastion melden …', 'secondary small', report)] : [],
            note: table => table !== 'alarms' || !api.state ? '' : facts().center ? `Diese Alarme kommen aus dem vCenter „${facts().center}“. Bestätigst du hier einen, ist er auch dort bestätigt.`
                : facts().vcenter ? 'Bestätigst du hier einen Alarm, ist er auch im vCenter bestätigt.' : 'Dieser Host hängt an keinem vCenter und führt selbst keine Liste mit Alarmen. Bastion bildet sie aus seinen Meldungen zu Hardware, Datenspeichern und Einstellungen. „Bestätigt“ gilt deshalb nur in Bastion.',
            ops: k => k === 'connection' && root.dataset.edit ? button('Ändern …', 'secondary small', () => window.bastionNetworkDevice({ id }, () => location.reload())) : null,
        };
    } };
})();
