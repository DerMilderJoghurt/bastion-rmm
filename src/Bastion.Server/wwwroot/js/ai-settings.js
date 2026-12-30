// Einstellungen, KI-Chat (ab 0.113.0)
(() => {
    'use strict';
    const dialog = document.querySelector('[data-ai-dialog]');
    document.querySelector('[data-ai-new]')?.addEventListener('click', () => dialog.showModal());
    dialog?.querySelector('[data-close]').addEventListener('click', () => dialog.close());

    // „Änderungen ohne Rückfrage“ gilt sofort. Beim Einschalten fragt Bastion nach.
    const direct = document.querySelector('[data-ai-direct]'), on = direct?.elements.on;
    on?.addEventListener('change', async () => {
        if (on.checked && !await window.bastionConfirm('Die KI führt dann sofort aus, was jemand von ihr verlangt, auch Löschen, Skripte und Eingriffe auf Geräten. Das gilt für alle Benutzer mit KI-Chat, jeweils mit ihren eigenen Rechten.', { title: 'Änderungen ohne Rückfrage erlauben?', ok: 'Erlauben', danger: true })) { on.checked = false; return; }
        direct.submit();
    });

    // Modelle vom Anbieter holen
    const form = document.querySelector('[data-ai-provider]'), pick = document.querySelector('[data-ai-models]');
    if (!form) return;
    const list = pick.querySelector('[data-list]'), search = pick.querySelector('input[type=search]'), field = form.elements.models;
    const lines = () => field.value.split('\n').map(l => l.trim()).filter(Boolean);
    for (const b of pick.querySelectorAll('[data-close]')) b.addEventListener('click', () => pick.close());
    search.addEventListener('input', () => {
        const words = search.value.toLowerCase().split(' ').filter(Boolean);
        for (const row of list.children) row.hidden = !words.every(w => row.textContent.toLowerCase().includes(w));
    });
    // Preise: eine Zeile je Modell. Gespeichert wird, was Eingabe und Ausgabe hat.
    const prices = document.querySelector('[data-ai-prices]'), told = form.elements.prices;
    if (prices) {
        const { el } = window.bastionDom, known = JSON.parse(told.value || '{}');
        const store = () => { told.value = JSON.stringify(Object.fromEntries(Object.entries(known).filter(([, p]) => p.in != null && p.out != null))); };
        const cell = (model, key, label) => {
            const i = el('input'); i.type = 'number'; i.min = 0; i.max = 100000; i.step = 'any'; i.value = known[model]?.[key] ?? ''; i.setAttribute('aria-label', `${model}: ${bastionSay(label)}`);
            i.addEventListener('input', () => { (known[model] ??= {})[key] = i.value === '' ? null : Number(i.value); store(); });
            return el('label', '', el('span', 'muted fine', label), i);
        };
        const show = () => prices.replaceChildren(...lines().map(m => { const name = el('strong', '', m); name.translate = false; return el('div', 'ai-price', name, cell(m, 'in', 'Hinein, €'), cell(m, 'out', 'Heraus, €'), cell(m, 'cached', 'Zwischenspeicher, €')); }));
        field.addEventListener('change', show);
        show();
    }
    document.querySelector('[data-ai-load]').addEventListener('click', async e => {
        const button = e.currentTarget;
        button.disabled = true;
        try {
            const r = await fetch(location.pathname + '?handler=Models', { method: 'POST', body: new FormData(form) });
            const answer = r.ok ? await r.json() : { error: `Fehler ${r.status}` };
            if (answer.error) { window.bastionToast(answer.error, 'error'); return; }
            const now = lines();
            list.replaceChildren(...answer.models.map(m => {
                const row = document.createElement('label'), box = document.createElement('input');
                box.type = 'checkbox'; box.value = m; box.checked = now.includes(m);
                row.append(box, m);
                return row;
            }));
            search.value = '';
            pick.showModal();
        } catch { window.bastionToast('Bastion ist nicht erreichbar.', 'error'); }
        finally { button.disabled = false; }
    });
    pick.querySelector('[data-take]').addEventListener('click', () => {
        const boxes = [...list.querySelectorAll('input')], offered = new Set(boxes.map(b => b.value));
        const on = new Set(boxes.filter(b => b.checked).map(b => b.value));
        // Die Reihenfolge bleibt, und was der Anbieter nicht nennt, auch.
        const kept = lines().filter(m => !offered.has(m) || on.has(m));
        field.value = [...kept, ...[...on].filter(m => !kept.includes(m))].join('\n');
        field.dispatchEvent(new Event('input', { bubbles: true }));
        field.dispatchEvent(new Event('change', { bubbles: true }));
        pick.close();
    });
})();
