// Auswahl mit „Benutzerdefiniert“ (ab 0.70.1): <select data-duration="hours" data-min="1" data-max="8760">.
// Das Feld schickt weiter eine einfache Zahl in der Grundeinheit, Zahl und Einheit daneben gehören nur zur Anzeige.
(() => {
    'use strict';
    const Units = {
        seconds: [[1, 'Sekunden', 'Sekunde'], [60, 'Minuten', 'Minute'], [3600, 'Stunden', 'Stunde'], [86400, 'Tage', 'Tag']],
        minutes: [[1, 'Minuten', 'Minute'], [60, 'Stunden', 'Stunde'], [1440, 'Tage', 'Tag']],
        hours: [[1, 'Stunden', 'Stunde'], [24, 'Tage', 'Tag']],
        days: [[1, 'Tage', 'Tag'], [7, 'Wochen', 'Woche'], [365, 'Jahre', 'Jahr']],
        chars: [[1, 'Zeichen', 'Zeichen']],
        values: [[1, 'Werte', 'Wert']],
        attempts: [[1, 'Fehlversuche', 'Fehlversuch']],
        megabytes: [[1, 'MB', 'MB']],
        gigabytes: [[1, 'GB', 'GB']],
        devices: [[1, 'Geräte', 'Gerät']],
        versions: [[1, 'Versionen', 'Version']],
        backups: [[1, 'Sicherungen', 'Sicherung']],
    };
    const known = new WeakSet();

    function enhance(select) {
        if (known.has(select)) return;
        known.add(select);
        const units = Units[select.dataset.duration], min = Number(select.dataset.min), max = Number(select.dataset.max);
        if (!units) return;
        /** Größte Einheit, in der die Zahl glatt aufgeht. */
        const split = n => { const u = [...units].reverse().find(u => n >= u[0] && n % u[0] === 0) || units[0]; return [n / u[0], u]; };
        const text = n => { const [count, u] = split(n); return `${count.toLocaleString(bastionLang.numbers)} ${count === 1 ? u[2] : u[1]}`; };
        const custom = new Option('Benutzerdefiniert …', 'custom'), box = document.createElement('span'), number = document.createElement('input'), unit = document.createElement('select');
        const usable = units.filter(u => u[0] <= max);
        custom.dataset.custom = '1';
        box.className = 'duration-custom'; box.hidden = true;
        number.type = 'number'; number.min = 1; number.step = 1; number.inputMode = 'numeric'; number.setAttribute('aria-label', 'Benutzerdefinierter Wert');
        unit.setAttribute('aria-label', 'Einheit'); unit.append(...usable.map(u => new Option(u[1], u[0]))); unit.hidden = usable.length < 2;
        box.append(number, unit);
        // Diese beiden Felder sind nur Eingabehilfe. Entwürfe und Suche kennen nur die Auswahl selbst.
        number.dataset.noDraft = unit.dataset.noDraft = '1';
        (select.querySelector('optgroup') || select).append(custom); (select.closest('.asg-combo') || select).after(box);
        let last = select.value;
        const fill = n => { const [count, u] = split(n); number.value = count; unit.value = u[0]; };
        const check = () => {
            const n = Number(number.value) * Number(unit.value || usable[0][0]), ok = Number.isInteger(n) && n >= min && n <= max;
            number.setCustomValidity(box.hidden || ok ? '' : `Möglich sind ${text(min)} bis ${text(max)}.`);
            if (ok) { custom.value = n; custom.textContent = `Benutzerdefiniert: ${text(n)}`; }
            return ok;
        };
        const show = () => { box.hidden = !custom.selected; number.required = !box.hidden; if (box.hidden) { number.setCustomValidity(''); custom.value = 'custom'; custom.textContent = 'Benutzerdefiniert …'; } };
        select.addEventListener('change', () => {
            show();
            if (custom.selected && custom.value === 'custom') { const from = Number(last); fill(from >= min && from <= max ? from : min); check(); number.focus(); number.select(); }
            else if (custom.selected) { fill(Number(custom.value)); check(); }
            last = select.value;
        });
        number.addEventListener('input', check);
        for (const c of [number, unit]) c.addEventListener('change', e => { e.stopPropagation(); if (check()) { last = select.value; select.dispatchEvent(new Event('change', { bubbles: true })); } else number.reportValidity(); });
        /** Wert von außen setzen, auch einen, den es in der Liste nicht gibt. */
        select.bastionSet = value => {
            const n = String(value ?? '');
            const own = [...select.options].find(o => o !== custom && o.value === n);
            if (own) own.selected = true; else if (n !== '') { custom.value = n; custom.selected = true; fill(Number(n)); }
            show(); if (custom.selected) check();
            if (select.dataset.combo) window.bastionCombo(select).sync();
            last = select.value;
        };
        /** So heißt ein Wert, auch einer, den die Liste nicht hat. */
        select.bastionText = n => [...select.options].find(o => o !== custom && o.value === String(n))?.text ?? text(Number(n));
        if (select.dataset.value) select.bastionSet(select.dataset.value);
        select.closest('form')?.addEventListener('reset', () => setTimeout(show));
    }
    window.bastionDuration = { enhance };
    const scan = root => { if (root.matches?.('select[data-duration]')) enhance(root); root.querySelectorAll?.('select[data-duration]').forEach(enhance); };
    scan(document);
    new MutationObserver(list => { for (const m of list) for (const n of m.addedNodes) if (n.nodeType === 1) scan(n); }).observe(document.body, { childList: true, subtree: true });
})();
