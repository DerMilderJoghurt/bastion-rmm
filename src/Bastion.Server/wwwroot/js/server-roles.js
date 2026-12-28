// Reiter „Serverrollen“ und seine Kacheln auf der Übersicht. Links ein Menü, am Rechner auf Symbole einklappbar, am Handy eine Auswahl über dem Inhalt.
// Rechtsklick auf einen Eintrag oder eine Kachel: öffnen, in neuem Tab öffnen, live abfragen.
(() => {
    'use strict';
    const Live = '#live', { item } = window.bastionMenu, online = document.currentScript.dataset.online === '1', off = 'Dafür muss das Gerät online sein';
    // Jede Teilansicht hat dafür denselben Knopf wie die übrigen Reiter.
    const live = () => document.querySelector('.role-main [data-live-refresh]:not([disabled])')?.click();
    document.addEventListener('contextmenu', e => {
        const a = e.target.closest('a[data-role]');
        if (!a || e.shiftKey) return;
        e.preventDefault();
        window.bastionMenu(e.clientX, e.clientY, (a.querySelector('strong') ?? a.querySelector('span')).textContent, [
            item('open', 'M5 12h14M13 6l6 6-6 6', 'Öffnen') + item('tab', 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', 'In neuem Tab öffnen'),
            item('live', 'M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5', 'Live abfragen', online ? '' : `disabled title="${off}"`),
        ], act => {
            if (act === 'tab') window.open(a.href, '_blank', 'noopener');
            else if (act === 'live' && a.classList.contains('active')) live();
            else location.href = a.href + (act === 'live' ? Live : '');
        });
    });
    if (location.hash === Live) {
        history.replaceState(history.state, '', location.pathname + location.search);
        addEventListener('load', live);
    }

    const grid = document.querySelector('[data-roles]');
    if (!grid) return;
    const slim = grid.querySelector('[data-roles-slim]'), pick = grid.querySelector('[data-roles-pick]');
    // Seiten mit eigenem Baum merken sich das getrennt: Dort ist das Menü ab Werk eingeklappt, sonst offen.
    const tree = grid.dataset.roles === 'tree', key = tree ? 'bastion.roles.tree' : 'bastion.roles';
    let saved = null;
    try { saved = localStorage.getItem(key); } catch { }
    function show(on) {
        grid.classList.toggle('slim', on);
        // Eingeklappt ist nur das Symbol zu sehen, also steht der Name im Hinweis.
        for (const a of grid.querySelectorAll('[data-role]')) {
            const name = a.querySelector('span').textContent, dot = a.querySelector('.tab-dot');
            if (on) a.dataset.tip = dot?.dataset.tip ? `${name}: ${dot.dataset.tip}` : name; else delete a.dataset.tip;
        }
        const label = on ? 'Menü ausklappen' : 'Menü einklappen';
        slim.setAttribute('aria-label', label); slim.setAttribute('aria-expanded', String(!on));
        if (on) slim.dataset.tip = label; else delete slim.dataset.tip;
    }
    show(saved ? saved === 'slim' : tree);
    slim.addEventListener('click', () => {
        const on = !grid.classList.contains('slim');
        try { localStorage.setItem(key, on ? 'slim' : 'open'); } catch { }
        show(on);
    });
    document.addEventListener('bastion:fresh', () => show(grid.classList.contains('slim')));

    const open = on => { grid.classList.toggle('picking', on); pick.setAttribute('aria-expanded', String(on)); if (on) grid.querySelector('.role-nav').scrollIntoView({ block: 'nearest', behavior: 'smooth' }); };
    pick.addEventListener('click', () => open(!grid.classList.contains('picking')));
    document.addEventListener('click', e => { if (!e.target.closest('[data-roles-pick], .role-nav')) open(false); });
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && grid.classList.contains('picking')) { open(false); pick.focus(); } });
})();
