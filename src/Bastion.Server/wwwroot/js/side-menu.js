// Untermenüs links (Inventar, Einstellungen, „System“ am Gerät und weitere) reichen bis zum unteren Bildschirmrand und scrollen für sich (ab 0.106.0).
// Vorher waren manche länger als der Bildschirm: Das Mausrad bewegte dort die Liste rechts, das Menü kam erst an deren Ende mit.
(() => {
    'use strict';
    // So viel Rand hat der Inhalt unten. Weniger, und die Seite würde beim Scrollen immer länger.
    const Gap = 24, Least = 200;
    const find = () => [...document.querySelectorAll('.admin-nav')].find(n => n.offsetParent);
    const root = document.documentElement;
    let asked = 0;
    const fit = () => {
        asked = 0;
        const nav = find();
        if (!nav || getComputedStyle(nav).position !== 'sticky') return;
        root.style.setProperty('--menu-room', `${Math.max(Least, Math.floor(innerHeight - nav.getBoundingClientRect().top - Gap))}px`);
        // Passt alles hinein, scrollt das Rad darüber wie gewohnt die Seite.
        root.style.setProperty('--menu-hold', nav.scrollHeight > nav.clientHeight + 1 ? 'contain' : 'auto');
    };
    const ask = () => { asked ||= requestAnimationFrame(fit); };
    // Der offene Eintrag soll zu sehen sein, auch wenn er weit unten steht.
    const reveal = () => {
        const nav = find(), on = nav?.querySelector('.active, [aria-current="true"], [aria-current="page"]');
        if (!on || nav.scrollHeight <= nav.clientHeight) return;
        const [n, a] = [nav.getBoundingClientRect(), on.getBoundingClientRect()];
        if (a.top < n.top || a.bottom > n.bottom) nav.scrollTop += a.top - n.top - (n.height - a.height) / 2;
    };
    fit();
    reveal();
    addEventListener('scroll', ask, { passive: true });
    addEventListener('resize', ask);
    addEventListener('load', () => { fit(); reveal(); });
    document.addEventListener('toggle', ask, true);
    document.addEventListener('bastion:fresh', ask);
    // Hinweise und Karten darüber verschieben das Menü, auch ohne dass jemand scrollt.
    const main = document.querySelector('main.content');
    if (main) new ResizeObserver(ask).observe(main);
})();
