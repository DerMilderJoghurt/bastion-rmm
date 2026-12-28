// „Schwachstellen anzeigen“ am Kunden und Standort (ab 0.80.0): Die Änderung gilt sofort.
bastionFresh.each('[data-place-show]', form => form.addEventListener('change', () => form.requestSubmit()));
