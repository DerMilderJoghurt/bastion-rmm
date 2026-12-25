// „Schwachstellen anzeigen“ am Kunden und Standort (ab 0.80.0): Die Änderung gilt sofort.
document.querySelectorAll('[data-place-show]').forEach(form => form.addEventListener('change', () => form.requestSubmit()));
