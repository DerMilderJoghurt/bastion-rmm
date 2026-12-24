// Klick auf eine freie Stelle einer Tabellenzeile öffnet den Eintrag (ab 0.28.0), überall in der Oberfläche.
// Ziel: tr[data-href] oder der Hauptlink der Zeile (td.host a bzw. a[data-row-link]).
// Hat die Zeile keinen Eintrag, aber einen Knopf mit data-row-toggle, klappt der Klick sie auf oder zu (ab 0.70.1).
// Zeigt die Zeile selbst ein Fenster mit Einzelheiten (data-row-details, ab 0.71.0), führt nur noch der Name zum Eintrag.
// Links, Knöpfe, Eingabefelder und Schalter behalten ihre eigene Funktion; Strg/Cmd- oder Mittelklick öffnet einen neuen Tab.
(() => {
    const Interactive = 'a, button, input, select, textarea, label, summary, details, [contenteditable], [data-no-rowclick], [role="button"], [role="switch"]';
    function target(tr) {
        if (!tr || tr.closest('thead, tfoot, [data-no-rowclick]') || 'rowDetails' in tr.dataset) return null;
        if (tr.dataset.href) return tr.dataset.href;
        const a = tr.querySelector('a[data-row-link], td.host a[href]');
        return a ? a.getAttribute('href') : null;
    }
    const toggle = tr => !tr || tr.closest('thead, tfoot, [data-no-rowclick]') ? null : tr.querySelector('button[data-row-toggle]');
    function handle(e, newTab) {
        if (e.defaultPrevented) return;
        const tr = e.target.closest?.('tbody tr');
        const url = target(tr), fold = url ? null : toggle(tr);
        if (!url && !fold) return;
        if (e.target.closest(Interactive)) return;
        // Freie Stelle in der Auswahlspalte: Kästchen umschalten statt öffnen.
        const sel = e.target.closest('td.sel');
        if (sel) { const cb = sel.querySelector('input[type="checkbox"]'); if (cb && !cb.disabled && !newTab) cb.click(); return; }
        if (String(window.getSelection?.() || '').length > 0) return;
        if (fold) { if (!newTab) fold.click(); }
        else if (newTab) window.open(url, '_blank', 'noopener');
        else location.href = url;
    }
    document.addEventListener('click', e => { if (e.button === 0) handle(e, e.ctrlKey || e.metaKey || e.shiftKey); });
    document.addEventListener('auxclick', e => { if (e.button === 1) handle(e, true); });
    document.addEventListener('mouseover', e => {
        const tr = e.target.closest?.('tbody tr');
        if (tr && !tr.classList.contains('row-link') && (target(tr) || toggle(tr) || 'rowDetails' in tr.dataset)) tr.classList.add('row-link');
    });
})();

// Aufklappmenüs (<details class="menu">, z. B. „Vorlagen“, „Ausführen“, „…“) schließen bei Klick daneben und mit Esc (ab 0.33.0).
(() => {
    const menus = 'details.menu[open], details.remote-menu[open], details[data-dev-views][open], details[data-bulk-run][open]';
    document.addEventListener('click', e => {
        document.querySelectorAll(menus).forEach(d => { if (!d.contains(e.target)) d.removeAttribute('open'); });
    });
    document.addEventListener('keydown', e => {
        if (e.key !== 'Escape') return;
        document.querySelectorAll(menus).forEach(d => { d.removeAttribute('open'); d.querySelector('summary')?.focus(); });
    });
})();
