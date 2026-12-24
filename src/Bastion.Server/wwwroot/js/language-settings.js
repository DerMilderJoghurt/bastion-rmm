// Sprache und Schreibweise des Datums, in den Einstellungen und unter „Mein Konto“ (ab 0.73.0).
(() => {
    'use strict';
    for (const select of document.querySelectorAll('[data-date-style]')) {
        const preview = select.form.querySelector('[data-date-preview]');
        const show = () => { preview.textContent = new Date().toLocaleString(select.selectedOptions[0]?.dataset.locale || bastionLang.dates, { dateStyle: 'short', timeStyle: 'short' }); };
        select.addEventListener('change', show);
        show();
        setInterval(show, 10000);
    }
    const form = document.querySelector('[data-language-upload]');
    if (form) {
        const input = form.querySelector('input[type="file"]');
        form.querySelector('button').addEventListener('click', () => input.click());
        input.addEventListener('change', () => { if (input.files.length) form.requestSubmit(); });
    }
    document.querySelectorAll('[data-language-missing]').forEach(b => b.addEventListener('click', () => document.querySelector(`[data-language-list="${b.dataset.languageMissing}"]`).showModal()));
})();
