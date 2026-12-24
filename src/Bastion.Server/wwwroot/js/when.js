// Uhrzeit für Wiederkehrendes (ab 0.70.4): jederzeit, Zeitfenster oder feste Uhrzeit mit „Nachholen“. Markup: _When.cshtml, in Fenstern bastionWhen.build().
(() => {
    'use strict';
    if (window.bastionWhen) return;
    const known = new WeakSet();
    /** Zeigt nur, was zur Auswahl und zum Abstand passt. every liefert den Abstand in Stunden, null = erbt. */
    function wire(root, every) {
        if (known.has(root)) return;
        known.add(root);
        const $ = s => root.querySelector(s), when = $('select[name="when"]'), fixed = when.querySelector('option[value="fixed"]'), at = $('input[name="at"]');
        const sync = () => {
            const hours = every();
            root.hidden = !hours;
            fixed.disabled = hours < 24;
            fixed.textContent = hours < 24 ? 'Feste Uhrzeit (ab täglich)' : 'Feste Uhrzeit';
            if (hours && hours < 24 && when.value === 'fixed') when.value = 'any';
            const box = $('[data-when-window]');
            if (box) box.hidden = when.value !== 'window';
            $('[data-when-fixed]').hidden = when.value !== 'fixed'; $('[data-when-catch]').hidden = when.value !== 'fixed';
            at.required = !root.hidden && when.value === 'fixed';
        };
        when.addEventListener('change', () => {
            const from = $('select[name="from"]'), to = $('select[name="to"]');
            if (when.value === 'window' && from.value === to.value) { from.value = 22; to.value = 6; }
            if (when.value === 'fixed' && !at.value) at.value = '12:00';
            sync();
        });
        root.whenSync = sync;
        sync();
    }
    function build({ from = 0, to = 0, at = '', catchUp = true } = {}, every) {
        const mode = at ? 'fixed' : from !== to ? 'window' : 'any', hours = n => Array.from({ length: 24 }, (_, h) => `<option value="${h}"${h === n ? ' selected' : ''}>${h} Uhr</option>`).join('');
        const root = document.createElement('div');
        root.className = 'when-box'; root.dataset.when = '';
        root.innerHTML = `<div class="when-pick"><select class="select" name="when" aria-label="Uhrzeit"><option value="any">Jederzeit</option><option value="window">Zeitfenster</option><option value="fixed">Feste Uhrzeit</option></select>
            <span class="scan-window" data-when-window><select class="select" name="from" aria-label="Von">${hours(from)}</select> bis <select class="select" name="to" aria-label="Bis">${hours(to)}</select></span>
            <span class="scan-window" data-when-fixed><input type="time" name="at" aria-label="Uhrzeit" /> Uhr</span></div>
            <label class="ui-switch" data-when-catch><span>Nachholen, sobald das Gerät online ist</span><span class="asg-switch"><input type="checkbox" role="switch" name="catchUp" /><span class="asg-switch-track"></span></span></label>`;
        root.querySelector('[name="when"]').value = mode; root.querySelector('[name="at"]').value = at; root.querySelector('[name="catchUp"]').checked = catchUp;
        wire(root, every);
        root.whenValue = () => { const v = n => root.querySelector(`[name="${n}"]`); return { when: v('when').value, from: v('from').value, to: v('to').value, at: v('at').value, catchUp: v('catchUp').checked }; };
        return root;
    }
    document.querySelectorAll('[data-when]').forEach(root => {
        const every = root.closest('form').querySelector(`select[name="${root.dataset.every}"]`);
        wire(root, () => Number(every.value) || 0);
        every.addEventListener('change', root.whenSync);
    });
    window.bastionWhen = { build };
})();
