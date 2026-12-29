// Favoriten (ab 0.76.1): Stern bei Kunden, Geräten, Zuweisungen, Check-Paketen und Jobs. Die Seiten bringen den Knopf fertig mit (FavoriteStars.ButtonAsync),
// Listen, die ihre Zeilen selbst bauen, holen ihn mit bastionFavorite.button(art, id). bastionFavorite.item(art, id) ist der Eintrag für Rechtsklickmenüs.
(() => {
    'use strict';
    // Steht genauso in FavoriteStars.Icon.
    const Icon = 'M12 3l2.6 5.6 6.1.7-4.5 4.2 1.2 6L12 16.6 6.6 19.5l1.2-6-4.5-4.2 6.1-.7z', Add = 'Zu Favoriten hinzufügen', Remove = 'Aus Favoriten entfernen';
    const all = new Set((document.currentScript.dataset.favorites || '').split(' ').filter(Boolean));
    const paint = b => {
        const on = all.has(b.dataset.fav), text = on ? Remove : Add;
        b.setAttribute('aria-pressed', String(on));
        b.setAttribute('aria-label', text);
        b.dataset.tip = text;
    };
    function button(kind, id) {
        const b = window.bastionDom.iconButton(Icon, '', () => { });
        b.className = 'fav-star';
        b.dataset.fav = `${kind}:${id}`;
        paint(b);
        return b;
    }
    const item = (kind, id) => { const on = all.has(`${kind}:${id}`); return window.bastionMenu.item('favorite', Icon, on ? Remove : Add, '', on ? 'fav-on' : ''); };
    const set = (key, on) => {
        if (on) all.add(key); else all.delete(key);
        document.querySelectorAll('[data-fav]').forEach(b => { if (b.dataset.fav === key) paint(b); });
    };
    async function toggle(kind, id) {
        const key = `${kind}:${id}`, on = !all.has(key);
        // Gleich zeigen, bei einem Fehler zurück.
        set(key, on);
        let r;
        try {
            const res = await fetch('/api/me/favorites', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: window.bastionDom.token() }, body: JSON.stringify({ kind, id, on }) });
            r = res.ok ? await res.json() : { ok: false, message: 'Der Favorit ließ sich nicht speichern.' };
        } catch { r = { ok: false, message: 'Bastion ist gerade nicht erreichbar.' }; }
        if (r.ok) return;
        set(key, !on);
        window.bastionToast(r.message, 'error');
    }
    window.bastionFavorite = { button, item, toggle };
    document.addEventListener('click', e => {
        const b = e.target.closest?.('[data-fav]');
        if (!b) return;
        e.preventDefault(); e.stopPropagation();
        toggle(...b.dataset.fav.split(':'));
    }, true);
})();
// Rechtsklick auf der Seite „Favoriten“. Geräte haben ihr eigenes Menü (device-menu.js).
document.addEventListener('contextmenu', e => {
    const tr = e.target.closest?.('tr[data-fav-row]');
    if (!tr || e.shiftKey) return;
    e.preventDefault();
    const [kind, id] = tr.dataset.favRow.split(':'), { item } = window.bastionMenu;
    window.bastionMenu(e.clientX, e.clientY, tr.dataset.name, [
        item('open', 'M5 12h14M13 6l6 6-6 6', 'Öffnen') + item('tab', 'M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5', 'In neuem Tab öffnen') + window.bastionFavorite.item(kind, id),
    ], act => { if (act === 'favorite') window.bastionFavorite.toggle(kind, id); else if (act === 'tab') window.open(tr.dataset.href, '_blank'); else location.href = tr.dataset.href; });
});
