// Bastion RMM – Einstellungen „Branding“ (ab 0.70.3): Vorschau beim Tippen, Bilder wählen und Zurücksetzen. Gespeichert wird erst mit „Speichern“.
(() => {
    'use strict';
    const form = document.querySelector('[data-brand-form]');
    if (!form) return;
    const Reset = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 4v6h6M4.5 10a8 8 0 1 1-.5 4" /></svg>';
    const changed = input => { input.dispatchEvent(new Event('input', { bubbles: true })); input.dispatchEvent(new Event('change', { bubbles: true })); };

    // ---- Texte ----
    form.querySelectorAll('.brand-input input:not([type="color"])').forEach(input => {
        const reset = document.createElement('button');
        reset.type = 'button'; reset.className = 'icon-button'; reset.innerHTML = Reset;
        reset.setAttribute('aria-label', 'Auf Standard zurücksetzen'); reset.dataset.tip = 'Auf Standard zurücksetzen';
        input.after(reset);
        const show = () => {
            reset.hidden = !input.value;
            if (input.dataset.brandText) form.querySelectorAll(`[data-brand-echo="${input.dataset.brandText}"]`).forEach(e => { e.textContent = input.value.trim() || e.dataset.empty; });
        };
        reset.addEventListener('click', e => { e.preventDefault(); input.value = ''; changed(input); input.focus(); });
        input.addEventListener('input', show);
        show();
    });

    // ---- Farbe ----
    const color = form.querySelector('[data-brand-color]'), dot = form.querySelector('[data-brand-dot]');
    if (color) {
        let turn = 0;
        const paint = async () => {
            const value = color.value.trim(), mine = ++turn;
            if (value && !/^#[0-9a-f]{6}$/i.test(value)) return;
            dot.value = (value || color.placeholder).toLowerCase();
            try {
                const answer = await fetch(`/settings/branding?handler=Colors&color=${encodeURIComponent(value)}`, { headers: { Accept: 'application/json' } });
                if (!answer.ok) return;
                const css = await answer.json();
                if (mine === turn) form.querySelectorAll('[data-brand-sample]').forEach(e => { e.style.cssText = css[e.dataset.theme]; });
            } catch { /* Ohne Verbindung bleibt die alte Vorschau. */ }
        };
        color.addEventListener('input', paint);
        dot.addEventListener('input', () => { color.value = dot.value.toUpperCase(); changed(color); });
    }

    // ---- Bilder ----
    const kinds = {};
    // Gibt es nur eins von beiden, gilt es für beide Hintergründe.
    const other = kind => kind.endsWith('-dark') ? kind.replace('-dark', '-light') : kind.replace('-light', '-dark');
    const refresh = () => {
        form.querySelectorAll('[data-brand-show]').forEach(img => {
            const kind = kinds[img.dataset.brandShow];
            if (kind) img.src = kind.url || kinds[other(img.dataset.brandShow)]?.url || kind.fallback;
        });
        const login = form.querySelector('[data-brand-login]');
        if (login) login.style.backgroundImage = kinds.login.url ? `url("${kinds.login.url}")` : '';
    };
    form.querySelectorAll('[data-brand-image]').forEach(box => {
        const find = name => box.querySelector(`[data-brand-${name}]`);
        const [file, drop, clear, thumb] = ['file', 'drop', 'clear', 'thumb'].map(find);
        const login = box.dataset.brandImage === 'login', limit = login ? 5 : 2;
        const saved = clear.hidden ? '' : thumb?.src || getComputedStyle(form.querySelector('[data-brand-login]')).backgroundImage.slice(5, -2);
        const kind = kinds[box.dataset.brandImage] = { url: saved, fallback: box.dataset.fallback };
        const show = () => { clear.hidden = !kind.url; if (thumb) thumb.src = kind.url || kind.fallback; refresh(); };
        find('choose').addEventListener('click', () => file.click());
        file.addEventListener('change', () => {
            const chosen = file.files[0];
            if (!chosen) return;
            if (chosen.size > limit * 1024 * 1024) { file.value = ''; window.bastionToast(`Das Bild ist zu groß (höchstens ${limit} MB).`, 'error'); return; }
            if (kind.url.startsWith('blob:')) URL.revokeObjectURL(kind.url);
            kind.url = URL.createObjectURL(chosen);
            drop.disabled = true;
            show();
        });
        clear.addEventListener('click', () => { file.value = ''; kind.url = ''; drop.disabled = !saved; show(); });
    });

    // ---- Deckkraft ----
    const range = form.querySelector('[name="opacity"]');
    range?.addEventListener('input', () => {
        form.querySelector('[data-brand-opacity]').textContent = `${range.value} %`;
        form.querySelector('[data-brand-login]').style.setProperty('--login-solid', `${range.value}%`);
    });
})();
