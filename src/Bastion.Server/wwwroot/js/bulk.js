// Mehrere Einträge auf einmal löschen (ab 0.70.4): Kästchen vor jeder Zeile, eine Leiste mit der Anzahl und eine einzige Rückfrage mit allen Namen.
//
// Seiten mit Formularen: data-bulk="Eintrag|Einträge" an der table oder Liste, je Zeile ein leeres .sel und am Löschformular data-bulk-name="Name".
//   data-bulk-verb="entfernen"   statt „löschen“
//   data-bulk-text="…"           was beim Löschen passiert, steht in der Rückfrage
//   data-bulk-ask="places"       Kunden und Standorte fragen selbst nach, siehe place-delete.js
// Listen aus JavaScript: th.sel steht im Kopf der Seite, dann
//   const bulk = bastionBulk(table, { one, many, take, text(items), remove: async item => ({ ok, message }), done, need: 'Recht zum Löschen' })
//   final: false                 lässt den Satz weg, dass es kein Zurück gibt
//   actions: [{ label, run(items), need: 'Recht' }]  weitere Knöpfe für die markierten Zeilen (ab 0.71.0). Ohne remove fehlt der Knopf zum Löschen
//            when(items) blendet den Knopf aus, wenn er zu den markierten Zeilen nicht passt
//   bulk.cell(key, name, item)   ergibt die Zelle für den Zeilenanfang, bulk.cell() eine leere
(() => {
    'use strict';
    const Queued = 'vorgemerkt';
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const Trash = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3" /></svg> ';
    const Later = 'bastion.bulk.done', upper = t => t[0].toUpperCase() + t.slice(1);

    function create(root, o) {
        const table = root.matches('table'), verb = o.take ? 'entfernen' : 'löschen';
        const head = table ? root.tHead.querySelector('th.sel') : null, all = check('Alle markieren'), chosen = new Map();
        const bar = el('div', 'bulk-bar'), inner = el('div', 'bulk-inner'), count = el('span', 'fine'), drop = el('button', 'button secondary small danger-text'), none = el('button', 'link-button', 'Auswahl aufheben');
        let busy = false, planned = false;

        function check(label) { const c = el('input'); c.type = 'checkbox'; c.setAttribute('aria-label', label); return c; }
        const boxes = () => [...root.querySelectorAll('input[data-bulk-pick]')];
        /** Was der Filter oder eine zugeklappte Gruppe ausblendet, zählt nicht mit. */
        const shown = b => !b.disabled && !b.closest('.cf-out, .mib-closed, [hidden]');

        drop.type = none.type = 'button';
        drop.innerHTML = Trash + upper(verb);
        const more = (o.actions || []).filter(a => !a.need || window.bastionMay(a.need)).map(a => { const b = el('button', 'button secondary small', a.label); b.type = 'button'; b.fits = a.when; b.addEventListener('click', () => a.run([...chosen.values()].map(p => p.item))); return b; });
        inner.append(count, ...more, ...(o.remove && (!o.need || window.bastionMay(o.need)) ? [drop] : []), none);
        bar.append(inner);
        if (table) {
            head.append(all);
            const wrap = root.parentElement;
            if (wrap.matches('.table-scroll')) wrap.prepend(bar); else root.before(bar);
        } else {
            const label = el('label', 'bulk-all'); label.append(all, 'Alle');
            inner.prepend(label);
            bar.classList.add('open');
            root.before(bar);
        }

        function sync() {
            planned = false;
            const list = boxes(), usable = list.filter(shown), there = new Set(usable.map(b => b.dataset.bulkPick));
            for (const key of [...chosen.keys()]) if (!there.has(key)) chosen.delete(key);
            for (const b of list) { b.checked = chosen.has(b.dataset.bulkPick); b.closest('tr')?.classList.toggle('bulk-on', b.checked); }
            // Lässt sich gerade nichts löschen, stört eine leere Spalte nur.
            root.classList.toggle('bulk-none', !list.length);
            all.disabled = !usable.length || busy;
            all.checked = usable.length > 0 && chosen.size === usable.length;
            all.indeterminate = chosen.size > 0 && !all.checked;
            count.textContent = busy ? 'Wird erledigt …' : `${chosen.size} ausgewählt`;
            for (const b of [drop, none, ...more]) b.disabled = busy;
            for (const b of [count, drop, none, ...more]) b.hidden = !chosen.size || !!b.fits && !b.fits([...chosen.values()].map(p => p.item));
            if (table) { bar.classList.toggle('open', chosen.size > 0); inner.style.left = `${head.offsetWidth || 34}px`; inner.style.height = `${root.tHead.offsetHeight}px`; inner.style.width = `${Math.max(200, (bar.parentElement.clientWidth || root.offsetWidth) - (head.offsetWidth || 34))}px`; }
            else bar.hidden = !usable.length;
        }
        const plan = () => { if (!planned) { planned = true; queueMicrotask(sync); } };

        const items = new Map();
        root.addEventListener('change', e => {
            const b = e.target;
            if (!b.matches?.('input[data-bulk-pick]')) return;
            if (b.checked) chosen.set(b.dataset.bulkPick, items.get(b.dataset.bulkPick)); else chosen.delete(b.dataset.bulkPick);
            sync();
        });
        all.addEventListener('change', () => {
            const on = all.checked;
            chosen.clear();
            if (on) for (const b of boxes().filter(shown)) chosen.set(b.dataset.bulkPick, items.get(b.dataset.bulkPick));
            sync();
        });
        none.addEventListener('click', () => { chosen.clear(); sync(); });
        drop.addEventListener('click', async () => {
            const picked = [...chosen.values()], n = picked.length, what = `${n} ${n === 1 ? o.one : o.many}`;
            const text = [typeof o.text === 'function' ? o.text(picked.map(p => p.item)) : o.text, o.final === false ? '' : 'Das lässt sich nicht rückgängig machen.'].filter(Boolean).join('\n\n');
            // Steckt in den Einträgen noch etwas, fragt die Seite selbst und ergibt die Angaben für remove.
            const extra = o.confirm ? await o.confirm(picked.map(p => p.item)) : null;
            if (o.confirm ? !extra : !await window.bastionConfirm(text, { title: o.take ? `${what} entfernen?` : `${what} löschen?`, ok: upper(verb), danger: true, items: picked.map(p => p.name) })) return;
            busy = true; sync();
            const failed = [];
            let good = 0, queued = 0, last = '';
            for (const p of picked) {
                let r;
                try { r = await o.remove(p.item, p, extra); } catch { r = { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
                if (r?.ok) { good++; last = r.message || ''; if (last.toLowerCase().includes(Queued)) queued++; } else failed.push(`${p.name}: ${r?.message || 'Das hat nicht geklappt.'}`);
            }
            busy = false; chosen.clear();
            const done = o.take ? 'entfernt' : 'gelöscht';
            // Hat das Gerät den Auftrag nur vorgemerkt, sagt das die Antwort des Servers.
            const toasts = [];
            if (good === 1) toasts.push([last || `1 ${o.one} ${done}.`, 'ok']);
            else {
                if (good > queued) toasts.push([good - queued === 1 ? `1 ${o.one} ${done}.` : `${good - queued} ${o.many} ${done}.`, 'ok']);
                if (queued) toasts.push([queued === 1 ? `1 ${o.one} vorgemerkt.` : `${queued} ${o.many} vorgemerkt.`, 'ok']);
            }
            if (failed.length) toasts.push([failed.slice(0, 5).join('\n') + (failed.length > 5 ? `\nund ${failed.length - 5} weitere` : ''), 'error']);
            if (o.reload) { try { sessionStorage.setItem(Later, JSON.stringify(toasts)); } catch { } location.reload(); return; }
            for (const [t, kind] of toasts) window.bastionToast(t, kind, kind === 'error' ? 12000 : 5000);
            sync();
            await o.done?.();
        });
        new MutationObserver(plan).observe(root, { childList: true, subtree: true, attributes: true, attributeFilter: ['class', 'hidden'] });
        if (table) new ResizeObserver(plan).observe(bar.parentElement);

        plan();
        return {
            /** Zelle für den Zeilenanfang. Ohne Schlüssel leer, etwa wenn sich der Eintrag nicht löschen lässt. */
            cell(key, name, item, tag = 'td') {
                const td = el(tag, 'sel');
                if (key == null) return td;
                const b = check(`${name} markieren`);
                b.dataset.bulkPick = key = String(key);
                const entry = { key, name, item };
                items.set(key, entry);
                if (chosen.has(key)) { chosen.set(key, entry); b.checked = true; }
                // Ein Klick aufs Kästchen soll die Zeile nicht öffnen.
                td.addEventListener('click', e => e.stopPropagation());
                td.append(b);
                plan();
                return td;
            },
            sync: plan,
            /** Was gerade markiert ist, etwa für das Rechtsklickmenü. */
            picked: () => [...chosen.values()].map(p => p.item),
            clear() { chosen.clear(); sync(); },
        };
    }
    window.bastionBulk = (root, options) => root.tHead && !root.tHead.querySelector('th.sel') ? { cell: () => '', sync() { }, picked: () => [], clear() { }, off: true } : create(root, options);

    // ---- Seiten mit Löschformularen ----
    async function submit(form, _, extra) {
        const body = new URLSearchParams(new FormData(form));
        for (const [name, value] of Object.entries(extra || {})) body.set(name, value);
        const r = await fetch(form.action, { method: 'POST', body, headers: { Accept: 'text/html' } });
        if (r.status === 403 || /\/forbidden/i.test(r.url)) return { ok: false, message: window.bastionDenied() };
        if (!r.ok) return { ok: false, message: `Fehler ${r.status}` };
        const note = new DOMParser().parseFromString(await r.text(), 'text/html').querySelector('[data-toast]');
        return { ok: note?.dataset.toast !== 'error', message: note?.textContent.trim() };
    }
    function scan() {
        for (const root of document.querySelectorAll('[data-bulk]')) {
            const [one, many] = root.dataset.bulk.split('|'), forms = [...root.querySelectorAll('form[data-bulk-name]')].filter(f => !f.bulk && !f.dataset.locked && !f.querySelector('button[type="submit"]:disabled'));
            // Ohne Löschrecht oder ohne löschbaren Eintrag stören leere Kästchen nur.
            if (!forms.length) { if (!root.bulk) root.classList.add('bulk-none'); continue; }
            root.bulk ??= create(root, { one, many: many || one, take: root.dataset.bulkVerb === 'entfernen', text: root.dataset.bulkText, confirm: root.dataset.bulkAsk === 'places' ? forms => window.bastionPlaceDelete(forms) : null, remove: submit, reload: true });
            for (const f of forms) {
                const slot = f.closest('tr, li, [data-bulk-item]')?.querySelector('.sel');
                f.bulk = true;
                // Kommt derselbe Eintrag beim Aktualisieren neu herein, bleibt er markiert.
                const key = [f.getAttribute('action'), ...[...new FormData(f)].filter(([name]) => !name.startsWith('__')).flat()].join('\n');
                slot?.replaceChildren(...root.bulk.cell(key, f.dataset.bulkName, f).childNodes);
            }
        }
    }
    window.bastionBulk.scan = scan;
    document.addEventListener('bastion:fresh', scan);
    addEventListener('DOMContentLoaded', () => {
        scan();
        try {
            const toasts = JSON.parse(sessionStorage.getItem(Later) || '[]');
            sessionStorage.removeItem(Later);
            for (const [t, kind] of toasts) window.bastionToast(t, kind, kind === 'error' ? 12000 : 5000);
        } catch { }
    });
})();
