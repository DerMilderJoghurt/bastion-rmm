// Benachrichtigungen oben rechts (ab 0.21.0): fliegen von rechts herein und verschwinden nach 5 Sekunden.
(() => {
    let stack = null;
    const ensure = () => {
        if (!stack) {
            stack = document.createElement('div');
            stack.className = 'toast-stack';
            stack.setAttribute('aria-live', 'polite');
            document.body.append(stack);
        }
        return stack;
    };
    function close(t) {
        if (t.dataset.closing) return;
        t.dataset.closing = '1';
        t.classList.add('out');
        setTimeout(() => t.remove(), 250);
    }
    /** kind: ok | error | info | warn; opts: { title, link: { href, text }, action: { text, run } } */
    window.bastionToast = (text, kind = 'info', ms = 5000, opts = {}) => {
        const t = document.createElement('div');
        t.className = 'toast ' + kind;
        t.setAttribute('role', kind === 'error' ? 'alert' : 'status');
        const bar = document.createElement('span');
        bar.className = 'toast-bar';
        const msg = document.createElement('div');
        msg.className = 'toast-body';
        // Auf der Geräteseite steht der Gerätename als Titel.
        const title = opts.title ?? document.querySelector('[data-recent-device]')?.dataset.name;
        if (title) { const h = document.createElement('strong'); h.className = 'toast-title'; h.textContent = title; msg.append(h); }
        const p = document.createElement('span'); p.className = 'toast-text'; p.textContent = bastionSay(text); msg.append(p);
        if (opts.link?.href) {
            const a = document.createElement('a'); a.className = 'toast-link'; a.href = opts.link.href; a.textContent = opts.link.text || 'Öffnen';
            msg.append(a);
        }
        if (opts.action) {
            const b = document.createElement('button'); b.type = 'button'; b.className = 'toast-link toast-action'; b.textContent = opts.action.text;
            b.addEventListener('click', () => { close(t); opts.action.run(); });
            msg.append(b);
        }
        const x = document.createElement('button');
        x.type = 'button'; x.className = 'toast-close'; x.setAttribute('aria-label', 'Schließen');
        x.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg>';
        x.addEventListener('click', () => close(t));
        t.append(bar, msg, x);
        ensure().append(t);
        let timer = setTimeout(() => close(t), ms);
        // Beim Drüberfahren stehen lassen.
        t.addEventListener('mouseenter', () => clearTimeout(timer));
        t.addEventListener('mouseleave', () => { timer = setTimeout(() => close(t), 2000); });
        return t;
    };
    // Meldungen vom Server (nach Formular-Aktionen) ebenfalls als Toast.
    document.querySelectorAll('[data-toast]').forEach(n => {
        const link = n.dataset.toastHref ? { href: n.dataset.toastHref, text: n.dataset.toastLink } : null;
        window.bastionToast(n.textContent.trim(), n.dataset.toast || 'info', n.dataset.toast === 'error' ? 8000 : 5000, { title: n.dataset.toastTitle, link });
        n.remove();
    });
})();
