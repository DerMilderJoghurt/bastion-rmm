// Ersteinrichtung in drei Schritten (ab 0.64.0), wahlweise aus einer Sicherung. Geprüft wird jeder Schritt auf dem Server, ohne JavaScript bleibt es ein einziges Formular.
(() => {
    'use strict';
    const form = document.querySelector('[data-setup]');
    if (!form) return;
    const $ = s => form.querySelector(s);
    const sets = [...form.querySelectorAll('[data-setup-step]')], steps = $('[data-setup-steps]'), error = $('[data-setup-error]');
    const next = $('[data-setup-next]'), back = $('[data-setup-back]'), zone = $('[data-setup-zone]');
    const offer = $('[data-setup-offer]'), backup = document.querySelector('[data-setup-backup]');
    let step = Number(form.dataset.step) || 1;

    // Vorschlag: die Zeitzone des Browsers. Ob es sie auf dem Server gibt, prüft er beim Absenden.
    const mine = Intl.DateTimeFormat().resolvedOptions().timeZone;
    if (mine && !zone.dataset.chosen && zone.value !== mine) {
        if (![...zone.options].some(o => o.value === mine)) zone.append(new Option(mine.replaceAll('_', ' '), mine));
        zone.value = mine;
    }
    function fail(text) { error.textContent = text || ''; error.hidden = !text; }
    function show(focus) {
        sets.forEach((f, i) => f.hidden = i + 1 !== step);
        [...steps.children].forEach((li, i) => { li.classList.toggle('done', i + 1 < step); if (i + 1 === step) li.setAttribute('aria-current', 'step'); else li.removeAttribute('aria-current'); });
        back.hidden = step === 1;
        offer.hidden = step !== 2;
        next.textContent = step === sets.length ? 'Anlegen und anmelden' : 'Weiter';
        if (focus) sets[step - 1].querySelector('input, select').focus();
    }
    back.addEventListener('click', () => { step--; fail(); show(true); });
    form.addEventListener('submit', async e => {
        if (step === sets.length) return;
        e.preventDefault();
        next.disabled = true;
        try {
            const r = await fetch(`/setup?handler=Check&step=${step}`, { method: 'POST', body: new FormData(form) });
            if (r.status === 429) fail('Zu viele Versuche. Warte eine Minute.');
            else if (r.redirected) location.href = r.url;
            else if (!r.ok) fail('Das hat nicht geklappt. Lade die Seite neu.');
            else { const d = await r.json(); fail(d.error); if (!d.error) { step++; show(true); } }
        } catch { fail('Der Server ist nicht erreichbar.'); }
        next.disabled = false;
    });
    // Statt neu anzufangen eine Sicherung einspielen (ab 0.75.0). Der Code aus dem ersten Schritt gilt weiter.
    const restore = window.bastionUpkeep('/api/setup', () => ({ 'X-Setup-Code': form.elements.Code.value.trim() })).restore(backup.querySelector('[data-restore]'));
    const swap = on => { form.hidden = on; backup.hidden = !on; };
    $('[data-setup-restore]').addEventListener('click', () => { restore.reset(); swap(true); });
    backup.querySelector('[data-restore]').addEventListener('restore:back', () => swap(false));
    backup.querySelector('[data-setup-fresh]').addEventListener('click', () => { if (!restore.busy()) swap(false); });
    steps.hidden = false;
    show();
})();
