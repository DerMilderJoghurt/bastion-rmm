// Bastion RMM – Einstellungen „Paketquellen“ (ab 0.68.6): Dialoge und Test über ein Gerät.
(() => {
    'use strict';
    const dialog = document.querySelector('[data-pkg-test-dialog]'), form = dialog.querySelector('form'), result = dialog.querySelector('[data-pkg-result]');
    const token = document.querySelector('input[name="__RequestVerificationToken"]').value;
    let source = '', turn = 0;
    document.addEventListener('click', e => {
        const open = e.target.closest('[data-pkg-open]'), test = e.target.closest('[data-pkg-test]');
        if (open) document.getElementById(open.dataset.pkgOpen).showModal();
        if (test) {
            source = test.dataset.pkgTest; turn++;
            dialog.querySelector('h2').textContent = `„${test.dataset.name}“ testen`;
            if (result) result.hidden = true;
            const run = form.querySelector('[type="submit"]'); if (run) run.disabled = false;
            dialog.showModal();
        }
        if (e.target.closest('[data-close]')) e.target.closest('dialog')?.close();
    });
    // Wer eine Zuweisung anhakt, meint „nur diese“.
    document.addEventListener('change', e => { if (e.target.name === 'rules' && e.target.checked) e.target.form.querySelector('[name="scope"][value="rules"]').checked = true; });
    form.addEventListener('submit', async e => {
        e.preventDefault();
        if (!result) return;
        const run = form.querySelector('[type="submit"]'), mine = ++turn;
        const show = (text, style) => { if (mine !== turn) return; result.className = `notice ${style}`; result.textContent = text; result.hidden = false; };
        run.disabled = true; show('Das Gerät fragt die Paketquelle ab …', 'info');
        try {
            const r = await fetch('?handler=Test', { method: 'POST', headers: { RequestVerificationToken: token }, body: new URLSearchParams({ source, device: form.elements.device.value }) });
            if (!r.ok || r.redirected) show(r.redirected ? 'Bitte neu anmelden.' : `Fehler ${r.status}`, 'error-box');
            else { const answer = await r.json(); show(answer.message, answer.ok ? 'ok-box' : 'error-box'); }
        } catch { show('Der Server ist gerade nicht erreichbar.', 'error-box'); }
        if (mine === turn) run.disabled = false;
    });
})();
