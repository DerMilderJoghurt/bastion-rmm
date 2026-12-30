// Einstellungen, Single Sign-on (ab 0.113.0)
(() => {
    'use strict';
    const dialog = document.querySelector('[data-sso-dialog]');
    document.querySelector('[data-sso-new]')?.addEventListener('click', () => dialog.showModal());
    dialog?.querySelector('[data-close]').addEventListener('click', () => dialog.close());
    // Zeilen „Gruppe → Rolle“
    const rows = document.querySelector('[data-sso-roles]');
    if (!rows) return;
    const blank = rows.querySelector('template');
    document.querySelector('[data-sso-add]').addEventListener('click', () => {
        rows.append(blank.content.cloneNode(true));
        rows.lastElementChild.querySelector('input').focus();
        rows.dispatchEvent(new Event('change', { bubbles: true }));
    });
    rows.addEventListener('click', e => {
        if (!e.target.closest('[data-sso-drop]')) return;
        e.target.closest('.sso-role').remove();
        rows.dispatchEvent(new Event('change', { bubbles: true }));
    });
})();
