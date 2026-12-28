// Netzwerkscan (ab 0.65.0): Stand abfragen, Geräte zeigen und von dort verbinden (Pages/Devices/Network.cshtml.cs).
(() => {
    'use strict';
    const root = document.querySelector('[data-scan]');
    if (!root) return;
    const $ = s => root.querySelector(s);
    const { base, device, name: deviceName } = root.dataset;
    const known = JSON.parse(root.dataset.ports), canWeb = root.dataset.web === '1', canAdopt = root.dataset.adopt === '1';
    const insecure = new Set(known.insecure);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const startButton = $('[data-scan-start]'), info = $('[data-scan-info]'), rows = $('[data-scan-rows]'), empty = $('[data-scan-empty]');
    const search = $('[data-scan-search]'), onlyNew = $('[data-scan-new]'), noAgent = $('[data-scan-noagent]'), progress = $('[data-scan-progress]');
    const PollRunning = 1500, PollIdle = 15000;
    let state = null, shownId, timer = 0;

    $('[data-scan-close]').addEventListener('click', () => bastionPopup.leave(() => { location.href = `/devices/${device}`; }));
    bastionPopup.tabButton($('[data-tool-tab]'), () => base);

    async function load() {
        clearTimeout(timer);
        try {
            const r = await fetch(`${base}?handler=State`, { cache: 'no-store', headers: { Accept: 'application/json' } });
            if (!r.ok || r.redirected) throw new Error(r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}`);
            state = await r.json();
            show();
        } catch (e) { info.textContent = e.message; }
        timer = setTimeout(load, state?.running ? PollRunning : PollIdle);
    }

    function show() {
        $('[data-scan-networks]').textContent = state.networks.join(', ');
        progress.hidden = !state.running;
        if (state.running) {
            progress.firstElementChild.style.width = `${Math.max(2, state.percent)}%`;
            progress.setAttribute('aria-valuenow', state.percent);
        }
        startButton.disabled = state.running || !state.online;
        startButton.textContent = state.running ? 'Scan läuft …' : state.id ? 'Neu scannen' : 'Netz scannen';
        startButton.title = state.online ? '' : 'Das Gerät ist offline';
        const at = state.at && new Date(state.at).toLocaleString(bastionLang.words, { dateStyle: 'medium', timeStyle: 'short' });
        info.textContent = state.running ? `Scan läuft, ${state.percent} %`
            : state.error ? `Scan fehlgeschlagen: ${state.error}`
            : at ? `${state.hosts.length} Geräte, Stand ${at} Uhr${state.limited ? ', nur der Bereich um das Gerät' : ''}` : 'Noch kein Scan';
        info.title = state.limited ? 'Das Netz ist größer. Durchsucht werden höchstens 1022 Adressen je Netz und 2048 insgesamt.' : '';
        if (state.id !== shownId) { shownId = state.id; draw(); }
        else if (!state.id) draw();
    }

    // Hinter einem selbst angegebenen Port steckt meist eine Weboberfläche. Ein Klick probiert es.
    const webOf = port => known.web.find(w => w.port === port) ?? (known.names[port] ? null : { port, scheme: /443$/.test(port) ? 'https' : 'http' });
    function portChip(port) {
        const label = known.names[port], web = webOf(port);
        const chip = el(web && canWeb ? 'button' : 'span', 'badge' + (insecure.has(port) ? ' warn' : ' outline'), String(port));
        chip.dataset.tip = (label ?? 'Port ' + port) + (insecure.has(port) ? ': überträgt Kennwörter unverschlüsselt' : '') + (web && canWeb ? ', im Browser öffnen' : '');
        if (web && canWeb) { chip.type = 'button'; chip.dataset.scheme = web.scheme; chip.dataset.port = port; }
        return chip;
    }
    function row(h) {
        const tr = el('tr');
        tr.dataset.ip = h.ip;
        const name = el('td'), title = el('strong', '', h.agentName ?? h.networkName ?? h.name ?? h.ip);
        name.append(title);
        if (h.new) name.append(' ', Object.assign(el('span', 'badge brand', 'Neu'), { title: 'Beim letzten Scan noch nie gesehen' }));
        const below = [h.self ? 'führt den Scan aus' : h.kind, (h.agentName ?? h.networkName) && h.name && h.name.split('.')[0].toLowerCase() !== (h.agentName ?? h.networkName).toLowerCase() ? h.name : null].filter(Boolean).join(' · ');
        if (below) name.append(el('small', 'muted', below));
        const ports = el('td', 'scan-ports');
        ports.append(...h.ports.map(portChip));
        if (!h.ports.length) ports.append(el('span', 'muted', 'keine'));
        const inBastion = el('td');
        inBastion.append(h.agentId ? el('span', 'badge ok', 'Mit Agent') : h.networkId ? el('span', 'badge brand', 'Netzwerkgerät') : el('span', 'muted', 'Nein'));
        const go = el('td', 'scan-go'), button = (label, act) => { const b = el('button', 'button secondary small', label); b.type = 'button'; b.dataset.go = act; return b; };
        if (canWeb && known.web.some(w => h.ports.includes(w.port))) go.append(button('Web', 'web'));
        if (!h.self) {
            if (h.ports.includes(22)) go.append(button('SSH', 'ssh'));
            if (h.ports.includes(3389)) go.append(button('RDP', 'rdp'));
        }
        if (h.agentId) { const a = el('a', 'button secondary small', 'Gerät öffnen'); a.href = `/devices/${h.agentId}`; a.target = '_blank'; go.append(a); }
        else if (h.networkId) { const a = el('a', 'button secondary small', 'Gerät öffnen'); a.href = `/network-devices/${h.networkId}`; a.target = '_blank'; go.append(a); }
        else if (canAdopt && !h.self) { const b = button('Übernehmen', 'adopt'); b.dataset.tip = 'Als Netzwerkgerät in Bastion anlegen'; go.append(b); }
        tr.append(name, el('td', 'mono', h.ip), el('td', 'mono', h.mac ?? '–'),
            h.randomMac ? Object.assign(el('td', 'muted', 'Zufällige Adresse'), { title: 'Das Gerät würfelt seine MAC-Adresse, wie Handys im WLAN. Der Hersteller ist daran nicht zu erkennen.' }) : Object.assign(el('td', 'scan-vendor', h.vendor ?? '–'), { title: h.vendor ?? '' }), ports, inBastion, go);
        return tr;
    }
    const matches = (h, words) => {
        const text = [h.agentName, h.networkName, h.name, h.ip, h.mac, h.vendor, h.kind, h.agentId ? 'Mit Agent' : h.networkId ? 'Netzwerkgerät' : '', ...h.ports, ...h.ports.map(p => known.names[p])].join(' ').toLowerCase();
        return words.every(w => text.includes(w)) && (!onlyNew.checked || h.new) && (!noAgent.checked || !h.agentId);
    };
    function draw() {
        const words = search.value.toLowerCase().split(/\s+/).filter(Boolean);
        const list = (state?.hosts ?? []).filter(h => matches(h, words));
        rows.replaceChildren(...list.map(row));
        root.querySelector('table').hidden = !list.length;
        empty.hidden = list.length > 0;
        empty.textContent = state?.id ? 'Nichts gefunden, das zur Suche passt.'
            : `Der Scan zeigt, welche Geräte im Netz von ${deviceName} antworten. Er startet nur, wenn du ihn anstößt, und dauert etwa eine halbe Minute. Ein Schutzprogramm oder eine Firewall beim Kunden kann ihn melden.`;
    }
    [search, onlyNew, noAgent].forEach(i => i.addEventListener('input', draw));

    // Ohne eigene Bereiche wird immer das Netz des Geräts durchsucht.
    const form = $('[data-scan-form]'), ranges = $('[data-scan-ranges]'), local = $('[data-scan-local]');
    const showLocal = () => { local.closest('label').hidden = !ranges.value.trim(); };
    // Weitere Netze des Geräts mit einem Klick dazunehmen oder wieder weglassen.
    const nets = [...root.querySelectorAll('[data-scan-net]')], list = () => ranges.value.split(/[,;]/).map(x => x.trim()).filter(Boolean);
    const showNets = () => nets.forEach(b => { const on = list().includes(b.dataset.scanNet); b.classList.toggle('active', on); b.setAttribute('aria-pressed', on); });
    nets.forEach(b => b.addEventListener('click', () => {
        const net = b.dataset.scanNet, now = list();
        ranges.value = (now.includes(net) ? now.filter(x => x !== net) : [...now, net]).join(', ');
        ranges.dispatchEvent(new Event('input', { bubbles: true }));
    }));
    ranges.addEventListener('input', () => { showLocal(); showNets(); });
    showLocal(); showNets();

    form.addEventListener('submit', async e => {
        e.preventDefault();
        if (startButton.disabled) return;
        startButton.disabled = true;
        const body = new URLSearchParams({ ranges: ranges.value, extra: $('[data-scan-extra]').value, local: local.checked || !ranges.value.trim(), __RequestVerificationToken: root.querySelector('input[name="__RequestVerificationToken"]').value });
        try {
            const r = await fetch(`${base}?handler=Start`, { method: 'POST', body });
            const j = r.ok && !r.redirected ? await r.json() : { ok: false, message: `Fehler ${r.status}` };
            if (!j.ok) window.bastionToast?.(j.message, 'error');
        } catch { window.bastionToast?.('Bastion ist nicht erreichbar.', 'error'); }
        load();
    });
    rows.addEventListener('click', e => {
        const b = e.target.closest('[data-go], [data-scheme]');
        if (!b) return;
        const h = state.hosts.find(x => x.ip === b.closest('tr').dataset.ip);
        const web = b.dataset.scheme ? { scheme: b.dataset.scheme, port: b.dataset.port } : b.dataset.go === 'web' ? known.web.find(w => h.ports.includes(w.port)) : null;
        if (b.dataset.go === 'adopt') {
            const ui = known.web.find(w => h.ports.includes(w.port));
            bastionNetworkDevice({ customer: root.dataset.customer, site: root.dataset.site, monitorId: device, name: (h.name ?? h.ip).split(/\.(?!\d)/)[0], host: h.ip, kind: h.deviceKind, webPort: ui?.port, webScheme: ui?.scheme }, () => { shownId = undefined; load(); });
            return;
        }
        if (web) bastionPopup.post(device, deviceName, `/devices/${device}/tunnel`, 'bastion-tunnel-' + h.ip.replaceAll('.', '-'), '1400x900', { url: `${web.scheme}://${h.ip}:${web.port}` });
        else bastionConnect(device, h.agentName ?? h.name ?? h.ip, b.dataset.go, { host: h.ip });
    });
    load();
})();
