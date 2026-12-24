// Bastion RMM – das Auge für versteckte Dateien und Ordner (ab 0.71.0). Gehört in jeden Dateibrowser und jede Ordnerauswahl:
// versteckt sind auch geschützte Systemdateien und unter Linux und am Mac Namen mit Punkt am Anfang. Vorgabe ist ausgeblendet,
// die Wahl gilt für den Benutzer überall. Eigenes HTML braucht nur <button data-hidden-eye>, sonst bastionHidden.button().
(() => {
    'use strict';
    const Off = '<path d="M3 3l18 18M10.6 10.6a2 2 0 0 0 2.8 2.8M9.9 5.2A9.8 9.8 0 0 1 12 5c5 0 9 4.5 10 7a13 13 0 0 1-3 4.2M6.6 6.6C4.4 8 2.8 10.2 2 12c1 2.5 5 7 10 7a9.6 9.6 0 0 0 4.4-1.1"/>';
    const On = '<path d="M2 12c1-2.5 5-7 10-7s9 4.5 10 7c-1 2.5-5 7-10 7S3 14.5 2 12z"/><circle cx="12" cy="12" r="3"/>';
    const shown = () => document.body?.dataset.hiddenFiles === '1';
    const token = () => document.getElementById('table-layouts')?.dataset.token ?? document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';

    function paint(b) {
        const on = shown(), tip = on ? 'Versteckte Dateien und Ordner ausblenden' : 'Versteckte Dateien und Ordner einblenden';
        b.type = 'button';
        b.classList.add('icon-button', 'hidden-eye');
        b.classList.toggle('active', on);
        b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true">${on ? On : Off}</svg>`;
        b.setAttribute('aria-pressed', String(on));
        b.dataset.tip = tip; b.setAttribute('aria-label', tip);
        if (b.dataset.hiddenEye !== 'on') { b.dataset.hiddenEye = 'on'; b.addEventListener('click', () => set(!shown())); }
    }
    const paintAll = () => document.querySelectorAll('[data-hidden-eye]').forEach(paint);
    async function set(on) {
        if (on === shown()) return;
        document.body.dataset.hiddenFiles = on ? '1' : '0';
        paintAll();
        document.dispatchEvent(new CustomEvent('bastion:hidden-files', { detail: on }));
        const r = await fetch('/api/me/hidden-files', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token() }, body: JSON.stringify({ show: on }) }).catch(() => null);
        if (!r?.ok) window.bastionToast?.('Die Auswahl gilt nur für diese Seite, sie ließ sich nicht speichern.', 'warn');
    }
    window.bastionHidden = {
        shown, set,
        /** Der Knopf mit dem Auge. */
        button() { const b = document.createElement('button'); paint(b); return b; },
        /** Was gerade zu sehen sein soll. */
        filter: list => shown() ? list : list.filter(e => !e.hidden),
        /** Bei jedem Umschalten; owner gehört zu einem Fenster, das wieder verschwindet. */
        changed(run, owner) {
            const on = () => { if (owner && !owner.isConnected) document.removeEventListener('bastion:hidden-files', on); else run(shown()); };
            document.addEventListener('bastion:hidden-files', on);
        },
        /** Klickbarer Hinweis, dass etwas ausgeblendet ist, oder null. */
        note(count, one, many) {
            if (!count || shown()) return null;
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'files-hidden-note';
            b.textContent = `${count.toLocaleString(bastionLang.numbers)} ${count === 1 ? one : many} ausgeblendet – anzeigen`;
            b.addEventListener('click', e => { e.stopPropagation(); set(true); });
            return b;
        },
    };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', paintAll); else paintAll();
})();
