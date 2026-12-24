// Bastion RMM – Einstellungen „Agent-Version“ (ab 0.59.0): Paket hochladen, Testgeräte wählen, Rückfragen und laufender Stand.
(() => {
    'use strict';
    const state = document.querySelector('[data-av-state]');
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const upload = document.querySelector('[data-av-upload-dialog]'), test = document.querySelector('[data-av-test-dialog]');
    let request = null;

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

    // ---- Testgeräte ----
    const boxes = [...test.querySelectorAll('[name="agents"]')], search = test.querySelector('[data-av-search]');
    const count = () => { const n = boxes.filter(b => b.checked).length; test.querySelector('[data-av-chosen]').textContent = n === 1 ? '1 Gerät ausgewählt' : `${n} Geräte ausgewählt`; };
    function filter() {
        const q = search.value.trim().toLowerCase();
        let shown = 0;
        test.querySelectorAll('.av-device').forEach(l => { l.hidden = !!q && !l.dataset.text.includes(q); if (!l.hidden) shown++; });
        test.querySelector('[data-av-none]').hidden = shown > 0;
    }
    search.addEventListener('input', filter);
    search.addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); });
    boxes.forEach(b => b.addEventListener('change', count));
    state.addEventListener('click', e => {
        const row = e.target.closest('[data-av-test]')?.closest('tr');
        if (!row) return;
        const chosen = row.dataset.tests.split(' ');
        test.querySelector('[name="id"]').value = row.dataset.id;
        test.querySelector('[data-av-version]').textContent = row.dataset.version;
        boxes.forEach(b => { b.checked = chosen.includes(b.value); });
        search.value = '';
        filter(); count();
        test.showModal();
    });

    // ---- Hochladen ----
    const form = upload.querySelector('[data-av-upload-form]'), error = upload.querySelector('[data-av-error]');
    const progress = upload.querySelector('[data-av-progress]'), submit = form.querySelector('[type="submit"]');
    const fail = text => { error.textContent = text; error.hidden = !text; };
    const busy = on => { submit.disabled = on; form.elements.file.disabled = on; form.elements.sha256.disabled = on; progress.hidden = !on; };
    document.querySelector('[data-av-upload]').addEventListener('click', () => { form.reset(); fail(''); busy(false); upload.showModal(); });
    form.addEventListener('submit', e => {
        e.preventDefault();
        const sha = form.elements.sha256.value.trim().split(/\s/)[0];
        if (!/^[0-9a-f]{64}$/i.test(sha)) { fail('Die Prüfsumme hat 64 Zeichen aus 0–9 und a–f.'); return; }
        const file = form.elements.file.files[0], bar = progress.querySelector('i'), text = progress.querySelector('[role="status"]');
        fail(''); busy(true);
        request = new XMLHttpRequest();
        request.open('POST', '?handler=Upload&sha256=' + encodeURIComponent(sha));
        request.setRequestHeader('RequestVerificationToken', token());
        request.setRequestHeader('Content-Type', 'application/octet-stream');
        request.upload.onprogress = p => {
            const percent = p.total ? Math.round(100 * p.loaded / p.total) : 0;
            bar.style.width = percent + '%';
            text.textContent = percent < 100 ? `Lädt hoch, ${percent} %` : 'Wird geprüft …';
        };
        request.onload = () => {
            const status = request.status;
            let answer = {};
            try { answer = JSON.parse(request.responseText); } catch { }
            request = null;
            if (answer.ok) { location.reload(); return; }
            busy(false);
            fail(answer.message || (status === 413 ? 'Der Reverse Proxy lässt eine so große Datei nicht durch.' : `Hochladen nicht möglich (Fehler ${status}). Bitte die Seite neu laden und noch einmal versuchen.`));
        };
        request.onerror = () => { request = null; busy(false); fail('Die Verbindung zum Server ist abgebrochen.'); };
        request.send(file);
    });
    upload.addEventListener('close', () => { request?.abort(); request = null; });

    // ---- Automatisch installieren: Das Einschalten kann sofort eine wartende Version verteilen, dann vorher fragen ----
    const auto = document.querySelector('[data-av-auto]');
    auto.addEventListener('change', async e => {
        const version = auto.dataset.waiting;
        if (e.target.checked && version && !await bastionConfirm(`Agent ${version} wartet noch auf die Freigabe und geht dann ${auto.dataset.ordered === '1' ? 'in der eingestellten Reihenfolge' : 'sofort'} an alle Geräte.`, { title: 'Automatisch installieren?', ok: 'Einschalten' })) { e.target.checked = false; return; }
        auto.submit();
    });

    // ---- Reihenfolge ----
    const stages = document.querySelector('[data-av-stages-dialog]'), list = stages.querySelector('[data-av-stage-list]');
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

    [upload, test, source, stages].forEach(d => d.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => d.close())));
})();
