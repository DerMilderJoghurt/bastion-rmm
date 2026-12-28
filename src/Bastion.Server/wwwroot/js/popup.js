// Eigene Fenster, Tabs und Overlays für Fernwartung, Dateien, Shell, Konsole und Viewer (ab 0.45.1 an einer Stelle).
// Vor dem Öffnen wird kurz gefragt, ob das Gerät noch online ist: Die Seite kann älter sein als der letzte Statuswechsel.
(() => {
    'use strict';
    /** size „max“ füllt den Bildschirm, auf dem die Seite gerade ist. */
    function features(size) {
        if (size === 'max') return `popup=yes,width=${screen.availWidth},height=${screen.availHeight},left=${screen.availLeft ?? 0},top=${screen.availTop ?? 0}`;
        const [pw, ph] = (size || '1440x900').split('x').map(Number);
        const w = Math.min(screen.availWidth, pw || 1440), h = Math.min(screen.availHeight, ph || 900);
        return `popup=yes,width=${w},height=${h},left=${Math.max(0, (screen.availWidth - w) / 2)},top=${Math.max(0, (screen.availHeight - h) / 2)}`;
    }
    /** Diese Werkzeuge gehen dort auf, wo es im Profil steht (ab 0.67.0). Alles andere bekommt ein Fenster. */
    const Tools = { shell: 'shell', tunnel: 'tunnel', events: 'events', registry: 'registry', autostart: 'autostart', tasks: 'tasks', network: 'scan', background: 'remote' }, Handlers = { Remote: 'remote', Files: 'files' };
    function kindOf(url) {
        const u = new URL(url, location.href);
        return Handlers[u.searchParams.get('handler')] ?? Tools[u.pathname.split('/').pop()] ?? null;
    }
    /** Fenster, Tab oder Overlay mit dem Namen target bereitstellen. Danach lässt sich ein Formular dorthin schicken. */
    function prepare(url, target, size, title, address = '') {
        const kind = kindOf(url), place = kind && document.body.dataset['open' + kind[0].toUpperCase() + kind.slice(1)];
        // Ein Overlay liegt sonst hinter dem offenen Fenster und lässt sich nicht bedienen (data-yields, ab 0.108.0).
        if (place === 'overlay') document.querySelectorAll('dialog[data-yields]').forEach(d => d.close());
        if (place === 'overlay') return window.bastionOverlay.open({ kind, target, title, size, address });
        const win = place === 'tab' ? window.open(address, target) : window.open(address, target, features(size));
        win?.focus();
        return win;
    }
    function showOffline(id, name, state) {
        window.bastionToast?.('Das Gerät ist offline.', 'error', 8000, name ? { title: name } : {});
        const set = s => { if (s) { s.className = 'status ' + (state?.key ?? 'offline'); s.textContent = state?.label ?? 'Offline'; } };
        document.querySelectorAll(`tr[data-device="${CSS.escape(id)}"]`).forEach(tr => { tr.dataset.deviceOnline = '0'; set(tr.querySelector('.status.online')); });
        setHead(document.querySelector(`[data-popup-device="${CSS.escape(id)}"]`), false, state);
    }
    // Kopf der Geräteseite: Status und Knöpfe für den Fernzugriff an- oder abschalten.
    const OffText = 'Gerät ist offline – Fernzugriff nicht möglich';
    function setHead(head, online, state) {
        if (!head) return;
        const badge = head.querySelector('[data-state]');
        if (badge && state) {
            badge.className = 'status ' + state.key; badge.textContent = state.label;
            if (!online && state.hint) badge.dataset.tip = state.hint; else delete badge.dataset.tip;
            const level = head.querySelector('[data-state-level]');
            if (level) { level.hidden = !state.levelLabel; level.textContent = state.levelLabel ?? ''; level.className = 'status ' + (state.warning ? 'warning' : 'fault'); }
        }
        head.querySelector('.device-icon')?.classList.replace(online ? 'off' : 'on', online ? 'on' : 'off');
        head.querySelectorAll('[data-needs-online]').forEach(n => {
            n.classList.toggle('off-wrap', !online);
            if (online) delete n.dataset.tip; else { n.dataset.tip = OffText; n.removeAttribute('open'); }
            n.querySelectorAll('button').forEach(b => { b.disabled = !online; });
            n.querySelectorAll('a.menu-item').forEach(a => a.classList.toggle('disabled', !online));
            const s = n.querySelector('summary'); if (s) s.tabIndex = online ? 0 : -1;
        });
        head.querySelectorAll('[data-online-items] .menu-item:not([data-offline-ok])').forEach(i => { if (i.matches('button')) i.disabled = !online; else i.classList.toggle('disabled', !online); });
        locks(head);
    }
    /** Durch eine Regel für die Fernwartung gesperrt: ausgegraut mit Grund, egal ob das Gerät online ist. Entschieden wird am Server. */
    function locks(head) {
        if (!head?.dataset.locks) return;
        const why = JSON.parse(head.dataset.locks);
        head.querySelectorAll('[data-fn]').forEach(n => {
            const text = why[n.dataset.fn];
            if (!text) return;
            const items = n.matches('.menu-item') ? [n] : [...n.querySelectorAll('.menu-item')];
            for (const i of items) { if (i.matches('button')) i.disabled = true; else { i.classList.add('disabled', 'locked'); i.removeAttribute('href'); } i.dataset.tip = text; i.removeAttribute('title'); }
            if (items.length) return;
            n.classList.add('off-wrap'); n.dataset.tip = text;
            n.querySelectorAll('button').forEach(b => { b.disabled = true; });
        });
    }
    // Das Skript steht im Kopf der Seite, die Knöpfe kommen erst danach.
    document.addEventListener('DOMContentLoaded', () => document.querySelectorAll('[data-locks]').forEach(h => locks(h)));
    /** true = Fenster darf aufgehen. Antwortet der Server nicht rasch, entscheidet er beim Öffnen selbst. */
    async function ready(id, name) {
        let online = true, state = null;
        try {
            // Kurz halten: Browser erlauben ein neues Fenster nur unmittelbar nach dem Klick.
            const r = await fetch(`/api/devices/${id}/online`, { cache: 'no-store', signal: AbortSignal.timeout(800) });
            if (r.ok) { const j = await r.json(); online = j.online !== false; state = j.state; }
        } catch { /* keine Antwort: trotzdem öffnen */ }
        if (!online) showOffline(id, name, state);
        return online;
    }
    /** Fenster öffnen und, falls angegeben, ein Formular hineinschicken. */
    function openForm(form, submitter, size, title) {
        prepare(form.action, form.target, size, title);
        // form.submit() lässt den Wert des gedrückten Knopfs weg, daher als Feld mitgeben.
        let extra = null;
        if (submitter?.name) { extra = document.createElement('input'); extra.type = 'hidden'; extra.name = submitter.name; extra.value = submitter.value; form.append(extra); }
        form.submit();
        extra?.remove();
    }
    window.bastionPopup = {
        prepare, ready,
        async post(id, name, url, target, size, fields = {}) {
            if (!await ready(id, name)) return;
            const f = document.createElement('form');
            f.method = 'post'; f.action = url; f.target = target; f.hidden = true;
            const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
            for (const [k, v] of Object.entries({ __RequestVerificationToken: token, ...fields })) {
                const i = document.createElement('input'); i.type = 'hidden'; i.name = k; i.value = v; f.append(i);
            }
            document.body.append(f); openForm(f, null, size, name); f.remove();
        },
        /** offline = das Fenster zeigt auch ohne Verbindung etwas, nämlich den letzten Stand. */
        async open(id, name, url, target, size, offline = false) {
            if (offline || await ready(id, name)) prepare(url, target, size, name, url);
        },
        /** Steht diese Seite in einem eigenen Fenster oder Overlay, also nicht in einem Tab? */
        floating: () => !!window.bastionOverlay.self || !!window.opener && !window.toolbar.visible,
        /** Fenster, Tab oder Overlay schließen. otherwise läuft, wenn der Benutzer die Seite selbst aufgerufen hat. */
        leave(otherwise) {
            if (window.bastionOverlay.self) window.bastionOverlay.self.remove();
            else if (window.opener) window.close();
            else otherwise();
        },
        /** Knopf „In eigenem Tab öffnen“: address() liefert die Adresse für den Tab, before() darf mit false abbrechen. */
        tabButton(button, address, before) {
            button.hidden = !this.floating();
            button.addEventListener('click', async () => {
                if (before && !await before()) return;
                if (window.open(address(), '_blank')) this.leave(() => { });
                else window.bastionToast?.('Der Browser hat den neuen Tab blockiert', 'error');
            });
        },
    };
    // Geräteseite: alle 30 Sekunden nachsehen, ob das Gerät inzwischen on- oder offline ist.
    setInterval(async () => {
        const head = document.querySelector('section[data-popup-device]');
        if (!head || document.hidden) return;
        try {
            const r = await fetch(`/api/devices/${head.dataset.popupDevice}/online`, { cache: 'no-store' });
            if (r.ok && !r.redirected) { const j = await r.json(); setHead(head, j.online !== false, j.state); }
        } catch { /* nächster Versuch in 30 Sekunden */ }
    }, 30000);
    // Knöpfe und Menüeinträge auf der Geräteseite.
    const deviceOf = n => n.closest('[data-popup-device]')?.dataset;
    document.addEventListener('submit', async e => {
        const f = e.target;
        if (!(f instanceof HTMLFormElement) || !f.matches('form[data-popup]')) return;
        const d = deviceOf(f);
        if (!d) return;
        e.preventDefault();
        f.closest('details.menu')?.removeAttribute('open');
        const submitter = e.submitter;
        if (await ready(d.popupDevice, d.popupName)) openForm(f, submitter, f.dataset.popup, d.popupName);
    });
    document.addEventListener('click', e => {
        const a = e.target.closest?.('a[data-popup]');
        if (!a) return;
        e.preventDefault();
        if (a.classList.contains('disabled')) return;
        a.closest('details.menu')?.removeAttribute('open');
        const d = deviceOf(a);
        if (d) window.bastionPopup.open(d.popupDevice, d.popupName, a.href, a.target, a.dataset.popup, 'offlineOk' in a.dataset);
    });
})();
