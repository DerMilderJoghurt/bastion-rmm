// Spaltenbreiten zum Ziehen (ab 0.70.1). Ab Werk richten sich die Breiten nach dem Inhalt. Zieht man an der Trennlinie im Spaltenkopf,
// gelten feste Breiten: Zu langer Text endet mit „…“ und steht ganz im Hinweis, und passt nicht alles hinein, scrollt nur die Tabelle.
//   const widths = bastionWidths({ table, label, layout, change });
//   layout = { widths: { schlüssel: Pixel }, auto } aus dem Profil, change(layout) speichert.
// Der Kopf trägt th[data-col]. Nach jedem Neubau des Kopfes widths.head(), nach dem Zeichnen der Zeilen widths.apply() aufrufen.
(() => {
    'use strict';
    const Min = 60, Max = 2000, FitMax = 900, Step = 10;

    window.bastionWidths = ({ table, label, layout, change }) => {
        let widths = { ...layout?.widths }, auto = layout?.auto !== false || !Object.keys(widths).length;
        const natural = new Map(); // gemessene Breiten der Spalten, die noch niemand gezogen hat
        const heads = () => [...table.tHead.rows[0].cells].filter(th => !th.hidden && !th.classList.contains('col-off'));
        const clamp = n => Math.round(Math.min(Max, Math.max(Min, n)));
        let group = null;

        /** Breite nach Inhalt, gemessen an den Zeilen, die gerade da sind. */
        function measure(ths, full) {
            group?.remove(); group = null;
            table.classList.remove('cw-fixed'); table.classList.toggle('cw-measure', full);
            table.style.width = full ? 'max-content' : ''; table.style.minWidth = '';
            const out = ths.map(th => Math.ceil(th.getBoundingClientRect().width));
            table.classList.remove('cw-measure'); table.style.width = '';
            return out;
        }
        function apply() {
            if (!table.tHead || !table.offsetParent) return;
            const ths = heads();
            if (auto) {
                if (group || table.classList.contains('cw-fixed')) measure([], false);
            } else {
                if (ths.some(th => !widths[th.dataset.col] && !natural.has(th.dataset.col ?? th))) {
                    const box = table.closest('.table-scroll'), at = box?.scrollLeft;
                    const now = measure(ths, false);
                    ths.forEach((th, i) => { const k = th.dataset.col ?? th; if (!natural.has(k)) natural.set(k, now[i]); });
                    if (box) requestAnimationFrame(() => { box.scrollLeft = at; });
                }
                const list = ths.map(th => widths[th.dataset.col] ?? natural.get(th.dataset.col ?? th));
                if (!group?.isConnected || group.children.length !== list.length) {
                    group?.remove();
                    group = document.createElement('colgroup');
                    group.append(...list.map(() => document.createElement('col')));
                    table.prepend(group);
                }
                // Bleibt Platz, bekommt ihn die letzte Spalte.
                list.forEach((w, i) => { group.children[i].style.width = i === list.length - 1 ? '' : w + 'px'; });
                table.style.minWidth = list.reduce((a, b) => a + b, 0) + 'px';
                table.classList.add('cw-fixed');
            }
            for (const th of ths) th.querySelector(':scope > .cw-grip')?.setAttribute('aria-valuenow', Math.round(th.getBoundingClientRect().width));
        }
        /** Ab jetzt feste Breiten: Was zu sehen ist, bleibt stehen, nur die gezogene Spalte ändert sich. */
        function freeze() {
            if (!auto) return;
            for (const th of heads()) {
                const w = Math.round(th.getBoundingClientRect().width);
                if (th.dataset.col) widths[th.dataset.col] = Math.max(Min, w); else natural.set(th, w);
            }
            auto = false;
        }
        const state = () => ({ widths: { ...widths }, auto });
        let later = 0;
        const save = (wait = 0) => { clearTimeout(later); later = setTimeout(() => change(state()), wait); };
        const set = (k, w) => { freeze(); widths[k] = clamp(w); apply(); };
        const current = th => Math.round(th.getBoundingClientRect().width);

        function fit(th) {
            freeze();
            const box = table.closest('.table-scroll'), at = box?.scrollLeft;
            const [w] = measure([th], true);
            set(th.dataset.col, Math.min(FitMax, w + 2));
            if (box) box.scrollLeft = at;
            save();
        }
        function grip(th) {
            const g = document.createElement('span'), k = th.dataset.col;
            g.className = 'cw-grip'; g.tabIndex = 0; g.setAttribute('role', 'separator'); g.setAttribute('aria-orientation', 'vertical');
            g.setAttribute('aria-label', `Breite von ${label(k)}, mit den Pfeiltasten ändern`); g.setAttribute('aria-valuemin', Min); g.setAttribute('aria-valuemax', Max);
            g.dataset.tip = 'Ziehen ändert die Breite\nDoppelklick passt sie dem Inhalt an';
            for (const kind of ['click', 'mousedown']) g.addEventListener(kind, e => e.stopPropagation());
            g.addEventListener('dblclick', e => { e.preventDefault(); e.stopPropagation(); fit(th); });
            g.addEventListener('pointerdown', e => {
                if (e.button) return;
                e.preventDefault(); e.stopPropagation();
                g.focus({ preventScroll: true });
                const from = e.clientX, start = current(th);
                let moved = false;
                try { g.setPointerCapture(e.pointerId); } catch { }
                document.documentElement.classList.add('cw-drag'); g.classList.add('on');
                const move = m => {
                    // Ein Klick mit leicht zitternder Hand ist noch kein Ziehen.
                    if (!moved && Math.abs(m.clientX - from) < 3) return;
                    moved = true; set(k, start + m.clientX - from);
                };
                const end = () => {
                    g.removeEventListener('pointermove', move);
                    for (const kind of ['pointerup', 'pointercancel', 'lostpointercapture']) g.removeEventListener(kind, end);
                    document.documentElement.classList.remove('cw-drag'); g.classList.remove('on');
                    if (moved) save();
                };
                g.addEventListener('pointermove', move);
                for (const kind of ['pointerup', 'pointercancel', 'lostpointercapture']) g.addEventListener(kind, end);
            });
            g.addEventListener('keydown', e => {
                const by = { ArrowLeft: -1, ArrowRight: 1 }[e.key];
                if (by) { e.preventDefault(); e.stopPropagation(); set(k, current(th) + by * (e.shiftKey ? 5 : 1) * Step); save(600); }
                else if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); e.stopPropagation(); fit(th); }
            });
            return g;
        }

        // Abgeschnittener Text steht ganz im Hinweis, sofern die Zelle keinen eigenen hat.
        table.addEventListener('pointerover', e => {
            const td = e.target.closest('td');
            if (!td || (td.dataset.tip && !td.cwTip)) return;
            const cut = [td, ...td.querySelectorAll('.cut, a, .inf-below')].some(x => x.scrollWidth > x.clientWidth + 1 && getComputedStyle(x).overflowX !== 'visible');
            if (cut) { td.dataset.tip = td.dataset.full || td.innerText.replace(/\s*\n\s*/g, '\n').trim(); td.cwTip = true; }
            else if (td.cwTip) { delete td.dataset.tip; td.cwTip = false; }
        }, true);
        // Der Kopf ist beim Laden manchmal noch nicht zu sehen.
        new ResizeObserver(() => { if (!auto && !group) apply(); }).observe(table);

        return {
            head() { for (const th of heads()) if (th.dataset.col && !th.querySelector(':scope > .cw-grip')) th.append(grip(th)); apply(); },
            apply,
            get state() { return state(); },
            get auto() { return auto; },
            restore(old) { widths = { ...old.widths }; auto = old.auto; apply(); },
            /** Aus dem Dialog „Spalten anpassen“: { auto } schaltet um, { reset: true } vergisst alle Breiten. Gespeichert wird dort. */
            use({ auto: on, reset }) {
                if (reset) { widths = {}; natural.clear(); auto = true; }
                else if (on && !auto) auto = true;
                else if (!on && auto) { if (Object.keys(widths).length) auto = false; else freeze(); }
                apply();
            },
        };
    };

    /** Zeile „Breite automatisch“ für den Dialog. draft = { auto, reset }. */
    window.bastionWidths.options = (host, draft) => {
        const row = document.createElement('div'), l = document.createElement('label'), cb = document.createElement('input'), t = document.createElement('span'), b = document.createElement('button');
        row.className = 'cw-options'; l.className = 'check'; cb.type = 'checkbox'; cb.checked = draft.auto; t.textContent = 'Breite automatisch';
        b.type = 'button'; b.className = 'button ghost small'; b.textContent = 'Breiten zurücksetzen'; b.disabled = !!draft.reset || !draft.any;
        cb.addEventListener('change', () => { draft.auto = cb.checked; });
        b.addEventListener('click', () => { draft.reset = true; draft.auto = cb.checked = true; b.disabled = true; });
        const note = document.createElement('span'); note.className = 'muted fine'; note.textContent = 'Eigene Breiten ziehst du an der Trennlinie im Spaltenkopf.';
        l.append(cb, t); row.append(l, note, b); host.replaceChildren(row);
    };
})();
