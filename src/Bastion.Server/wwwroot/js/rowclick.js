// Klick auf eine freie Stelle einer Tabellenzeile öffnet den Eintrag (ab 0.28.0), überall in der Oberfläche.
// Ziel: tr[data-href] oder der Hauptlink der Zeile (td.host a bzw. a[data-row-link]).
// Hat die Zeile keinen Eintrag, aber einen Knopf mit data-row-toggle, klappt der Klick sie auf oder zu (ab 0.70.1).
// Zeigt die Zeile selbst ein Fenster mit Einzelheiten (data-row-details, ab 0.71.0), führt nur noch der Name zum Eintrag.
// Links, Knöpfe, Eingabefelder und Schalter behalten ihre eigene Funktion; Strg/Cmd- oder Mittelklick öffnet einen neuen Tab.
// Öffnet die Zeile ein Fenster, nennt data-new-tab die Adresse dafür (ab 0.92.0).
// Die mittlere Maustaste tut überall dasselbe wie Strg und Linksklick (ab 0.92.0): Bei Links macht das der Browser, bei Zeilen steht es hier, und alles andere,
// was auf Strg achtet, bekommt data-ctrl-click. Dort kommt der Mittelklick als Klick mit gedrückter Strg-Taste an.
(() => {
    const Interactive = 'a, button, input, select, textarea, label, summary, details, [contenteditable], [data-no-rowclick], [role="button"], [role="switch"]';
    function target(tr) {
        if (!tr || tr.closest('thead, tfoot, [data-no-rowclick]') || 'rowDetails' in tr.dataset) return null;
        if (tr.dataset.href) return tr.dataset.href;
        const a = tr.querySelector('a[data-row-link], td.host a[href]');
        return a ? a.getAttribute('href') : null;
    }
    const toggle = tr => !tr || tr.closest('thead, tfoot, [data-no-rowclick]') ? null : tr.querySelector('button[data-row-toggle]');
    const tab = url => window.open(url, '_blank', 'noopener');
    /** Adresse für einen neuen Tab: freie Stelle der Zeile oder ein Knopf, der dasselbe öffnet wie sie. */
    function away(e) {
        const tr = e.target.closest?.('tbody tr');
        if (!tr || tr.closest('[data-no-rowclick]')) return null;
        const own = e.target.closest(Interactive), url = tr.dataset.newTab ?? target(tr);
        return url && !e.target.closest('td.sel') && (!own || tr.dataset.newTab && own.matches('button[data-row-toggle]')) ? url : null;
    }
    function handle(e) {
        const tr = e.target.closest?.('tbody tr');
        const url = target(tr), fold = url ? null : toggle(tr);
        if (!url && !fold) return;
        if (e.target.closest(Interactive)) return;
        // Freie Stelle in der Auswahlspalte: Kästchen umschalten statt öffnen.
        const sel = e.target.closest('td.sel');
        if (sel) { const cb = sel.querySelector('input[type="checkbox"]'); if (cb && !cb.disabled) cb.click(); return; }
        if (String(window.getSelection?.() || '').length > 0) return;
        if (fold) fold.click(); else location.href = url;
    }
    const held = e => e.ctrlKey || e.metaKey || e.shiftKey;
    // Vor den Klicks der Zeile selbst, sonst ginge zusätzlich ihr Fenster auf.
    document.addEventListener('click', e => {
        if (e.button !== 0 || !held(e) || e.target.closest?.('[data-ctrl-click]')) return;
        const url = away(e);
        if (url) { e.preventDefault(); e.stopImmediatePropagation(); tab(url); }
    }, true);
    document.addEventListener('click', e => { if (e.button === 0 && !e.defaultPrevented && !held(e)) handle(e); });

    const special = e => { const at = e.target.closest?.('[data-ctrl-click]'); return at && !e.target.closest('button, input, select, textarea, a[href]') ? at : null; };
    // Sonst fängt der Browser an zu rollen, statt den Klick zu melden.
    document.addEventListener('mousedown', e => { if (e.button === 1 && !e.target.closest?.('a[href]') && (special(e) || away(e))) e.preventDefault(); });
    document.addEventListener('auxclick', e => {
        if (e.button !== 1 || e.defaultPrevented || e.target.closest?.('a[href]')) return;
        if (special(e)) { e.preventDefault(); e.target.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, view: window, ctrlKey: true, shiftKey: e.shiftKey, clientX: e.clientX, clientY: e.clientY })); return; }
        const url = away(e);
        if (url) { e.preventDefault(); tab(url); }
    });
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
