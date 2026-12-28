// Bastion RMM – Speedtest auf der Geräteseite (ab 0.68.7). Er startet nur per Klick.
(() => {
    'use strict';
    const dialog = document.querySelector('[data-speedtest]');
    if (!dialog) return;
    const form = dialog.querySelector('form'), base = dialog.dataset.base;
    const $ = name => dialog.querySelector(`[data-st-${name}]`);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
    const Targets = { server: 'Bastion-Server', mlab: 'Internet (M-Lab)' }, Phases = { connect: 'Verbinde …', download: 'Lädt herunter …', upload: 'Lädt hoch …' };
    const Key = 'bastion.speedtest.target';
    const mode = v => !v ? '' : v === 1 ? 'Einzeln' : 'Mehrfach';
    let state = null, timer = 0, starting = false, stopping = false;
    const number = (v, digits) => v.toLocaleString(bastionLang.numbers, { maximumFractionDigits: digits });
    const rate = v => !v ? '–' : v >= 1e9 ? `${number(v / 1e9, 2)} Gbit/s` : v >= 1e7 ? `${number(v / 1e6, 0)} Mbit/s` : `${number(v / 1e6, 1)} Mbit/s`;
    const bytes = v => v >= 1e9 ? `${number(v / 1e9, 2)} GB` : v >= 1e7 ? `${number(v / 1e6, 0)} MB` : `${number(v / 1e6, 1)} MB`;
    const latency = v => v == null ? '–' : `${number(v, v < 10 ? 1 : 0)} ms`;
    try { const last = localStorage.getItem(Key); if (Targets[last]) form.elements.target.value = last; if (localStorage.getItem(Key + '.single') === 'true') form.elements.single.value = 'true'; } catch { }

    async function load() {
        clearTimeout(timer);
        try {
            const res = await fetch(`${base}?handler=SpeedTest`, { cache: 'no-store', headers: { Accept: 'application/json' } });
            if (!res.ok) throw new Error(res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}`);
            const before = state?.running;
            state = await res.json();
            // Während der Messung ist die Leitung voll, dann kann eine Nachfrage auch einmal ohne Antwort bleiben.
            if (before && !state.running && !state.history.some(h => h.id === before.id) && state.online && Date.now() - before.seen < 90000) state.running = before;
            else if (state.running) state.running.seen = Date.now();
            render();
        } catch (e) { $('info').textContent = e.message; }
        if (dialog.open && state?.running) timer = setTimeout(load, 1000);
    }
    function usage() {
        $('public').hidden = form.elements.target.value !== 'mlab';
        const target = form.elements.target.value, last = state?.history.find(h => h.target === target && !h.error && (h.streams === 1) === (form.elements.single.value === 'true'));
        $('usage').replaceChildren(el('b', '', 'Datenverbrauch: '), last
            ? `Der letzte Test hat ${bytes(last.bytesDown + last.bytesUp)} übertragen, diesmal wird es ähnlich viel. Jede Richtung läuft etwa 10 Sekunden.`
            : 'Jede Richtung läuft etwa 10 Sekunden, so schnell die Leitung kann. Das sind je Richtung rund 125 MB bei 100 Mbit/s und 1,25 GB bei 1 Gbit/s. Vorsicht bei Mobilfunk und Tarifen mit Datenmenge.');
    }
    function render() {
        // Ein abgebrochener Test hat keine Werte, oben bleibt der letzte vollständige stehen.
        const run = state.running, last = state.history.find(h => !h.cancelled), shown = run || last, cancelled = state.history[0]?.cancelled;
        $('down').textContent = rate(shown?.down); $('up').textContent = rate(shown?.up); $('latency').textContent = latency(shown?.latency);
        $('progress').hidden = !run;
        if (run) { $('progress').firstElementChild.style.width = `${Math.max(2, run.percent)}%`; $('progress').setAttribute('aria-valuenow', run.percent); }
        const halt = stopping || run?.stopping;
        $('info').textContent = halt ? 'Der Test wird abgebrochen …' : run ? `${Phases[run.phase] || 'Misst …'} (${Targets[run.target]}, ${mode(run.streams)})`
            : !state.online ? 'Das Gerät ist offline, ein Test geht erst wieder, wenn es online ist.'
                : !last ? cancelled ? 'Der Test wurde abgebrochen. Messwerte gibt es für dieses Gerät noch keine.' : 'Für dieses Gerät gibt es noch keinen Test.'
                    : last.error ? `Der letzte Test ist fehlgeschlagen: ${last.error}`
                        : `${cancelled ? 'Der Test wurde abgebrochen. Letzter vollständiger' : 'Letzter'} Test ${when(last.at)}, ${[Targets[last.target], mode(last.streams)].filter(Boolean).join(', ')}${last.place ? `, ${last.place}` : ''}, ${bytes(last.bytesDown + last.bytesUp)} übertragen`;
        const start = $('start'), old = run && !state.canStop;
        start.disabled = starting || halt || old || !state.online;
        start.textContent = halt ? 'Wird abgebrochen …' : run ? 'Abbrechen' : starting ? 'Test startet …' : 'Test starten';
        start.classList.toggle('danger', !!run);
        // An einem gesperrten Knopf zeigt der Browser keinen Hinweis, deshalb sitzt er außen herum.
        if (old) start.parentElement.dataset.tip = 'Abbrechen geht erst mit einem neueren Agent\nBitte aktualisiere den Agent auf diesem Gerät. Dieser Test endet nach etwa 20 Sekunden von selbst.';
        else delete start.parentElement.dataset.tip;
        for (const r of [...form.elements.target, ...form.elements.single]) r.disabled = starting || !!run;
        $('history').hidden = !state.history.length;
        $('rows').replaceChildren(...state.history.map(h => {
            const tr = el('tr');
            const where = el('td', '', Targets[h.target] || h.target);
            if (h.place) where.append(el('span', 'muted fine st-place', h.place));
            tr.append(el('td', 'nowrap', when(h.at)), where, el('td', '', mode(h.streams) || '–'));
            if (h.cancelled) { const td = el('td', 'muted st-stopped', 'Abgebrochen'); td.colSpan = 3; tr.append(td); }
            else if (h.error && !h.down) { const td = el('td', 'st-error', h.error); td.colSpan = 3; tr.append(td); }
            else tr.append(el('td', 'num', rate(h.down)), el('td', 'num', rate(h.up)), el('td', 'num', latency(h.latency)));
            tr.append(el('td', 'num', bytes(h.bytesDown + h.bytesUp)), el('td', '', h.by || '–'));
            return tr;
        }));
        usage();
    }
    const when = v => new Date(v).toLocaleString(bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' });

    async function post(handler, values) {
        try {
            const res = await fetch(`${base}?handler=${handler}`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: form.elements.__RequestVerificationToken.value }, body: new URLSearchParams(values) });
            return res.ok ? await res.json() : { ok: false, message: res.status === 403 ? window.bastionDenied() : `Fehler ${res.status}` };
        } catch { return { ok: false, message: 'Bastion ist gerade nicht erreichbar.' }; }
    }
    async function stop() {
        stopping = true; render();
        const r = await post('SpeedTestStop', {});
        // Bis hier kann der Test von selbst fertig geworden sein, dann steht das Ergebnis schon in der Liste.
        if (r.ok) state.running = null;
        await load();
        stopping = false;
        if (!r.ok && state.running) window.bastionToast(r.message, 'error', 12000);
        render();
    }
    form.addEventListener('submit', async ev => {
        ev.preventDefault();
        if (state?.running) { stop(); return; }
        const target = form.elements.target.value, single = form.elements.single.value;
        try { localStorage.setItem(Key, target); localStorage.setItem(Key + '.single', single); } catch { }
        starting = true; render();
        const r = await post('SpeedTest', { target, single });
        starting = false;
        if (!r.ok) window.bastionToast(r.message, 'error', 12000);
        await load();
    });
    form.addEventListener('change', usage);
    // Der Dialog öffnet sich über data-open-dialog oder über ?open= in der Adresse.
    new MutationObserver(() => { if (dialog.open) load(); else clearTimeout(timer); }).observe(dialog, { attributes: true, attributeFilter: ['open'] });
})();
