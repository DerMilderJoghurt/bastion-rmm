// Ausfallbericht eines Standorts (ab 0.83.0).
(() => {
    'use strict';
    document.querySelector('[data-out-print]').addEventListener('click', () => print());
    document.querySelector('[data-out-copy]').addEventListener('click', () => window.bastionDom.copy(document.querySelector('[data-out-text]').value.trim(), 'Bericht kopiert.'));
})();
