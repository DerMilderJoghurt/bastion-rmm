// Zeigt im Kopf eines Geräts, zu welchem Konto in Microsoft 365 es gehört (ab 0.116.0). Ein Klick öffnet das Konto, bei mehreren kommt erst ein Menü.
(() => {
    'use strict';
    const chip = document.querySelector('[data-m365-device]');
    if (!chip) return;
    const { call } = window.bastionDom, { raw } = window.bastionScripts ?? {}, text = chip.querySelector('[data-m365-text]');
    const say = a => a.now ? 'Gerade angemeldet' : a.owner ? 'Besitzer' : 'Zuletzt angemeldet', href = a => `/m365/${a.tenant}?tab=users&item=${a.id}`;
    let all = [];
    async function load() {
        let r; try { r = await call(`/devices/${chip.dataset.m365Device}?handler=M365`); } catch { return; }
        if (!r.ok || window.bastionFresh.same('m365device', r)) return;
        all = r.accounts; chip.hidden = !all.length; if (!all.length) return;
        const name = document.createElement('span'); name.dataset.noTranslate = ''; name.translate = false; name.textContent = all[0].name + (all.length > 1 ? ` +${all.length - 1}` : '');
        text.replaceChildren('Microsoft 365', ': ', raw ? raw('span', null, name.textContent) : name);
        chip.href = href(all[0]); chip.dataset.tip = all.length > 1 ? 'Konten in Microsoft 365' : say(all[0]);
    }
    chip.addEventListener('click', e => {
        if (all.length < 2 || e.ctrlKey || e.metaKey || e.shiftKey) return;
        e.preventDefault(); const at = chip.getBoundingClientRect(), { item } = window.bastionMenu;
        window.bastionMenu(at.left, at.bottom + 4, 'Konten in Microsoft 365', [all.slice(0, 20).map((a, i) => item('u' + i, 'M12 4a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM4 20c.8-4 4-6 8-6s7.2 2 8 6', a.name)).join('')], what => { location.href = href(all[+what.slice(1)]); });
    });
    load(); window.bastionFresh.every(load, { seconds: () => 60 });
})();
