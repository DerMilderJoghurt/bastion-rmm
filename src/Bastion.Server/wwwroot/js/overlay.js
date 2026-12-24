// Overlay: Fernwartung, Shell, Dateien und andere Werkzeuge schweben als Fenster auf der Seite (ab 0.67.0).
// Diese Datei läuft an drei Stellen:
//  1. auf der Seite selbst: legt die Overlays an und hält sie beim Weiterklicken am Leben,
//  2. im Overlay: bastionOverlay.self ist das eigene Overlay,
//  3. in der Seite unter den Overlays (Rahmen „bastion-page“, siehe unten): reicht alles an die oberste Seite weiter.
(() => {
    'use strict';
    const PageName = 'bastion-page', StoreKey = 'bastion-overlay-', MinWidth = 420, MinHeight = 240, Head = 40;
    const el = (tag, cls) => { const e = document.createElement(tag); if (cls) e.className = cls; return e; };
    const internal = url => { const u = new URL(url, location.href); return u.origin === location.origin ? u : null; };
    /** Verlässt diese Navigation die Seite, und zwar innerhalb von Bastion? */
    const leaves = e => e.cancelable && !e.destination.sameDocument && !e.hashChange && e.downloadRequest == null && e.navigationType !== 'traverse' && !!internal(e.destination.url);
    const isLogout = form => internal(form.action)?.pathname === '/logout';

    // ---- 2. Im Overlay ----
    const self = window.frameElement?.bastionOverlay;
    if (self) {
        // Was von hier aus aufgeht, zum Beispiel eine Weboberfläche aus dem Netzwerkscan, schwebt daneben und nicht darin.
        window.bastionOverlay = { self, open: what => window.parent.bastionOverlay.open(what) };
        document.documentElement.classList.add('in-overlay');
        document.addEventListener('pointerdown', () => self.front(), true);
        document.addEventListener('DOMContentLoaded', () => self.attach(document.querySelector('.remote-bar')));
        window.addEventListener('pagehide', () => self.detach());
        return;
    }

    // ---- 3. Seite unter den Overlays ----
    const host = window.frameElement?.bastionHost;
    if (host) {
        window.bastionOverlay = host;
        // Ist kein Overlay mehr offen, geht es ohne Rahmen weiter.
        window.navigation?.addEventListener('navigate', e => {
            if (host.count() || e.formData || e.navigationType === 'reload' || !leaves(e)) return;
            e.preventDefault();
            window.top.location.href = e.destination.url;
        });
        document.addEventListener('submit', e => { if (isLogout(e.target)) { host.closeAll(); e.target.target = '_top'; } }, true);
        return;
    }

    // ---- 1. Auf der Seite ----
    const items = new Map();
    let level = 900;
    const Icons = {
        max: 'M5 5h14v14H5z', restore: 'M8 8V4h12v12h-4M4 8h12v12H4z', close: 'M6 6l12 12M18 6L6 18',
    };
    const Labels = { remote: 'Fernwartung', shell: 'Shell', files: 'Dateien', events: 'Ereignisanzeige', registry: 'Registrierungs-Editor', autostart: 'Autostart', tasks: 'Geplante Aufgaben', scan: 'Netzwerkscan', tunnel: 'URL im Agentennetz' };
    const setIcon = (b, icon, tip) => { b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${Icons[icon]}" /></svg>`; b.dataset.tip = tip; b.setAttribute('aria-label', tip); };

    /** Größe und Platz je Art merkt sich der Browser. */
    function startBox(kind, size) {
        let saved = null;
        try { saved = JSON.parse(localStorage.getItem(StoreKey + kind)); } catch { }
        const [w, h] = size === 'max' ? [innerWidth * .8, innerHeight * .85] : (size || '1100x700').split('x').map(Number);
        const box = saved && [saved.x, saved.y, saved.w, saved.h].every(Number.isFinite) ? saved
            : { w: Math.min(w, innerWidth * .86), h: Math.min(h, innerHeight * .86), max: false };
        box.x ??= (innerWidth - box.w) / 2;
        box.y ??= (innerHeight - box.h) / 2;
        // Nicht genau auf ein anderes legen.
        while ([...items.values()].some(o => Math.abs(o.box.x - box.x) < 16 && Math.abs(o.box.y - box.y) < 16)) { box.x += 32; box.y += 32; }
        return box;
    }

    function create(kind, target, size) {
        const root = el('section', 'overlay'), head = el('div', 'overlay-head'), title = el('strong'), badge = el('span', 'badge'), buttons = el('div', 'overlay-buttons');
        const max = el('button', 'icon-button'), close = el('button', 'icon-button');
        max.type = close.type = 'button';
        setIcon(close, 'close', 'Schließen');
        buttons.append(max, close);
        head.append(title, badge);
        root.append(head, buttons);
        const box = startBox(kind, size);
        let frame = null, closer = null;

        function place() {
            box.w = Math.max(MinWidth, Math.min(box.w, innerWidth));
            box.h = Math.max(MinHeight, Math.min(box.h, innerHeight));
            // Die Leiste bleibt immer erreichbar, samt den Knöpfen rechts.
            box.x = Math.max(0, Math.min(box.x, innerWidth - box.w));
            box.y = Math.max(0, Math.min(box.y, innerHeight - Head));
            Object.assign(root.style, { left: box.x + 'px', top: box.y + 'px', width: box.w + 'px', height: box.h + 'px' });
            root.classList.toggle('max', !!box.max);
            setIcon(max, box.max ? 'restore' : 'max', box.max ? 'Verkleinern' : 'Maximieren');
        }
        const save = () => { try { localStorage.setItem(StoreKey + kind, JSON.stringify(box)); } catch { } };
        const toggleMax = () => { box.max = !box.max; place(); save(); };

        /** Ziehen mit gedrückter Maus. Bildschirmkoordinaten, weil sich der Rahmen unter dem Zeiger mitbewegt. */
        function dragging(handle, start, move) {
            handle.addEventListener('pointerdown', e => {
                if (e.button || box.max || !start(e)) return;
                e.preventDefault();
                handle.setPointerCapture(e.pointerId);
                const from = { ...box }, x = e.screenX, y = e.screenY;
                document.body.classList.add('overlay-drag');
                const onMove = m => { move(from, m.screenX - x, m.screenY - y); place(); };
                const done = () => {
                    handle.removeEventListener('pointermove', onMove);
                    handle.removeEventListener('lostpointercapture', done);
                    document.body.classList.remove('overlay-drag');
                    save();
                };
                handle.addEventListener('pointermove', onMove);
                handle.addEventListener('lostpointercapture', done);
            });
        }
        const isFree = e => !e.target.closest('a, button, input, select, label, summary, .remote-popover');
        function movable(bar) {
            dragging(bar, isFree, (from, dx, dy) => { box.x = from.x + dx; box.y = from.y + dy; });
            bar.addEventListener('dblclick', e => { if (isFree(e)) toggleMax(); });
        }
        movable(head);
        for (const side of ['n', 'e', 's', 'w', 'ne', 'se', 'sw', 'nw']) {
            const grip = el('div', 'overlay-grip ' + side);
            dragging(grip, () => true, (from, dx, dy) => {
                if (side.includes('e')) box.w = Math.max(MinWidth, from.w + dx);
                if (side.includes('s')) box.h = Math.max(MinHeight, from.h + dy);
                if (side.includes('w')) { box.w = Math.max(MinWidth, from.w - dx); box.x = from.x + from.w - box.w; }
                if (side.includes('n')) { box.h = Math.max(MinHeight, from.h - dy); box.y = from.y + from.h - box.h; }
            });
            root.append(grip);
        }

        const item = {
            box, place,
            front() { if (Number(root.style.zIndex) !== level) root.style.zIndex = ++level; },
            /** Die Seite im Overlay hat eine eigene Leiste: Sie dient als Titelleiste, die Knöpfe liegen rechts darauf. */
            attach(bar) {
                if (!bar) return;
                closer = bar.querySelector('[data-overlay-close]');
                movable(bar);
                root.classList.add('merged');
            },
            detach() { closer = null; root.classList.remove('merged'); },
            /** Über den Knopf der Seite schließen, damit sie Verbindung oder Tunnel sauber beendet. */
            close() {
                if (closer) closer.click();
                item.remove();
            },
            remove() {
                if (items.get(target) !== item) return;
                items.delete(target);
                root.remove();
            },
            /** Neuer Rahmen für jeden Aufruf: So endet, was vorher lief, und im Verlauf bleibt nichts zurück. */
            load(name, address) {
                item.detach();
                frame?.remove();
                title.textContent = name || Labels[kind];
                badge.textContent = Labels[kind];
                badge.hidden = !name;
                root.setAttribute('aria-label', name ? `${Labels[kind]} · ${name}` : Labels[kind]);
                frame = el('iframe', 'overlay-frame');
                frame.name = target;
                frame.title = Labels[kind];
                frame.allow = 'fullscreen; clipboard-read; clipboard-write; window-management';
                frame.bastionOverlay = item;
                if (address) frame.src = address;
                root.append(frame);
                item.front();
                frame.focus();
            },
        };
        max.addEventListener('click', toggleMax);
        close.addEventListener('click', () => item.close());
        root.addEventListener('pointerdown', () => item.front(), true);
        place();
        document.body.append(root);
        items.set(target, item);
        return item;
    }
    window.addEventListener('resize', () => items.forEach(i => i.place()));

    // ---- Weiterklicken bei offenen Overlays ----
    // Ein Seitenwechsel würde die Overlays mit der Seite beenden. Darum lädt die nächste Seite in einem Rahmen, der das
    // ganze Fenster füllt, und die Overlays bleiben darüber stehen. Adresse und Titel ziehen mit.
    let page = null, foreign = false;
    function pageFrame() {
        if (page) return page;
        page = el('iframe', 'page-frame');
        page.name = PageName;
        page.title = document.querySelector('meta[name=application-name]')?.content || 'Bastion RMM';
        page.allow = 'fullscreen; clipboard-read; clipboard-write; window-management';
        page.bastionHost = api;
        page.addEventListener('load', shown);
        document.body.append(page);
        return page;
    }
    function shown() {
        const at = page.contentWindow.location;
        if (at.href === 'about:blank') return;   // auch bei einem Download bleibt der Rahmen leer
        if (at.pathname === '/login') { api.closeAll(); location.href = at.href; return; }
        if (!document.body.classList.contains('paged')) {
            document.body.classList.add('paged');
            history.pushState(null, '', at.href);
            // Die Seite darunter ist nicht mehr zu sehen: Entwürfe sichern und das Nachladen anhalten.
            Object.defineProperty(document, 'hidden', { get: () => true });
            document.dispatchEvent(new Event('visibilitychange'));
            page.focus();
        } else history.replaceState(null, '', at.href);
        // Das Kennzeichen für Bastion Connect am Ende des Titels behalten, siehe remote-keys.js.
        document.title = page.contentDocument.title + (document.title.match(/[\u200b\u200c]+$/)?.[0] ?? '');
    }
    window.addEventListener('popstate', () => { if (page && document.body.classList.contains('paged')) page.contentWindow.location.replace(location.href); });
    window.navigation?.addEventListener('navigate', e => {
        if (!items.size) return;
        // Links wie bastion-connect:// öffnen ein Programm und verlassen die Seite nicht.
        if (!/^https?:/.test(e.destination.url)) { foreign = true; setTimeout(() => { foreign = false; }, 1000); return; }
        if (!leaves(e)) return;
        e.preventDefault();
        const to = pageFrame();
        if (!e.formData) { to.contentWindow.location.replace(e.destination.url); return; }
        const form = el('form');
        Object.assign(form, { method: 'post', action: e.destination.url, target: PageName, hidden: true });
        for (const [name, value] of e.formData) {
            const input = el('input');
            input.name = name;
            if (value instanceof File) {
                form.enctype = 'multipart/form-data';
                input.type = 'file';
                if (value.name) { const files = new DataTransfer(); files.items.add(value); input.files = files.files; }
            } else { input.type = 'hidden'; input.value = value; }
            form.append(input);
        }
        document.body.append(form);
        HTMLFormElement.prototype.submit.call(form);
        form.remove();
    });
    document.addEventListener('submit', e => { if (isLogout(e.target)) api.closeAll(); }, true);
    // Tab schließen, neu laden oder ein Browser ohne Navigation API: vorher fragen.
    window.addEventListener('beforeunload', e => { if (items.size && !foreign) e.preventDefault(); });

    const api = window.bastionOverlay = {
        self: null,
        count: () => items.size,
        closeAll: () => [...items.values()].forEach(i => i.close()),
        open({ kind, target, title, size, address }) {
            const item = items.get(target) ?? create(kind, target, size);
            item.load(title, address);
            return item;
        },
    };
})();
