// Einstellungen → „Agent-Version“ und „Sensoren“ (ab 0.78.0): Automatik, Reihenfolge, Paketquelle, Rückfragen und laufender Stand der Geräte.
(() => {
    'use strict';
    const state = document.querySelector('[data-av-state]');

    // ---- Stand: alle 3 Sekunden, solange etwas läuft oder gerade verteilt wurde, sonst alle 20 ----
    let timer = 0;
    const opened = Date.now();
    const plan = () => { clearTimeout(timer); timer = setTimeout(refresh, state.querySelector('[data-av-busy="1"]') || Date.now() - opened < 120000 ? 3000 : 20000); };
    async function refresh() {
        try {
            if (!document.hidden && !document.querySelector('dialog[open]') && !state.querySelector('.bulk-on')) {
                const r = await fetch('?handler=State', { headers: { 'X-Requested-With': 'fetch' } });
                if (r.ok && !r.redirected && !document.querySelector('dialog[open]')) { state.innerHTML = await r.text(); window.bastionBulk.scan(); }
            }
        } catch { /* nächster Versuch folgt */ }
        plan();
    }
    plan();

    // ---- Rückfragen vor Freigeben, Zurückziehen und Löschen ----
    state.addEventListener('submit', async e => {
        const form = e.target;
        if (!form.dataset.confirm) return;
        e.preventDefault();
        if (await bastionConfirm(form.dataset.confirm, { title: form.dataset.confirmTitle, ok: form.dataset.confirmOk, danger: 'confirmDanger' in form.dataset })) form.submit();
    });

    // ---- Automatisch installieren: Das Einschalten kann sofort eine wartende Version verteilen, dann vorher fragen ----
    const auto = document.querySelector('[data-av-auto]');
    auto.addEventListener('change', async e => {
        const version = auto.dataset.waiting;
        if (e.target.checked && version && !await bastionConfirm(`${version} wartet noch auf die Freigabe und geht dann ${auto.dataset.ordered === '1' ? 'in der eingestellten Reihenfolge' : 'sofort'} an alle Geräte.`, { title: 'Automatisch installieren?', ok: 'Einschalten' })) { e.target.checked = false; return; }
        auto.submit();
    });

    document.querySelector('[data-av-internet]')?.addEventListener('change', e => e.currentTarget.submit());

    // ---- Reihenfolge ----
    const stages = document.querySelector('[data-av-stages-dialog]');
    if (!stages) return; // nur ansehen
    const list = stages.querySelector('[data-av-stage-list]');
    function syncStages() {
        const selects = [...list.querySelectorAll('[name="rule"]')];
        selects.forEach(s => {
            const taken = selects.filter(o => o !== s).map(o => o.value);
            [...s.options].forEach(o => { o.disabled = !!o.value && taken.includes(o.value); });
        });
        stages.querySelectorAll('[data-av-stage]').forEach(row => {
            const [from, to] = row.querySelectorAll('input[type="time"]'), manual = row.querySelector('[data-av-days]').value === '-1';
            // Nicht abschalten, sonst fehlen die Felder beim Absenden und die Zeilen verrutschen.
            row.querySelector('[data-av-times]').style.visibility = manual ? 'hidden' : '';
            if (manual) from.value = to.value = '';
            from.required = !!to.value; to.required = !!from.value;
            to.setCustomValidity(from.value && from.value === to.value ? 'Bitte zwei verschiedene Uhrzeiten angeben.' : '');
        });
    }
    stages.addEventListener('input', syncStages);
    stages.addEventListener('click', async e => {
        if (e.target.closest('[data-av-stage-del]')) {
            const row = e.target.closest('[data-av-stage]');
            if (!await window.bastionConfirm('Das gilt, sobald du speicherst.', { title: 'Zeile entfernen?', ok: 'Entfernen', danger: true })) return;
            row.remove();
        }
        else if (e.target.closest('[data-av-stage-add]')) list.append(stages.querySelector('[data-av-stage-new]').content.cloneNode(true));
        else return;
        syncStages();
    });
    document.querySelector('[data-av-stages]').addEventListener('click', () => { syncStages(); stages.showModal(); });

    // ---- Paketquelle ----
    const source = document.querySelector('[data-av-source-dialog]');
    document.querySelector('[data-av-source]').addEventListener('click', () => source.showModal());
    document.querySelector('[data-av-check]').addEventListener('submit', e => { const b = e.target.querySelector('button'); b.disabled = true; b.textContent = 'Sucht und lädt …'; });

    [source, stages].forEach(d => d.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => d.close())));
})();
