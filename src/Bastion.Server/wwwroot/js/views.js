// Menü „Vorlagen“ (seit 0.46.0 gemeinsam genutzt, seit 0.75.0 überall derselbe Baustein): benannte Filter im Benutzerprofil anlegen, auswählen,
// mit dem jetzigen Filter überschreiben, umbenennen, einfärben und löschen. Der Knopf zeigt die gewählte Vorlage und ob der Filter davon abweicht.
//   menu     <details>, im Knopf ein [data-views-name]
//   listEl   Platz für die Liste
//   list     Vorlagen vom Server [{ name, state, scope, color, default }]
//   url      Endpunkt für save, edit und delete
//   token    Anti-Forgery-Token
//   state()  aktueller Filter, apply(state, scope) stellt ihn wieder her
//   full(s)  füllt einen gespeicherten Filter mit den Vorgaben auf, full() ist der leere
//   scope()  Bereich, zu dem der Filter gehört, etwa ein Kunde
//   read(v)  bringt eine Vorlage aus einer älteren Version auf den heutigen Stand
//   kept     Der Filter bleibt über einen Seitenwechsel hinweg stehen, die Auswahl der Vorlage dann auch
// Mit dem Stern ist eine Vorlage der Standard der Liste (ab 0.111.0). Sie gilt bei jedem Öffnen, außer die Adresse bringt selbst einen Filter mit.
// Ergebnis: sync() nach jeder Änderung am Filter aufrufen, api(body) für eigene Aufträge.
window.bastionViews = ({ menu, listEl, list, url, token, state, apply, full = s => s ?? {}, scope = () => '', read = v => v, kept = false }) => {
    list = list.map(read);
    const Icons = {
        save: 'M5 4h11l3 3v13H5zM8 4v5h7V4M8 20v-6h8v6', edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', drop: 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13', plus: 'M12 5v14M5 12h14', x: 'M6 6l12 12M18 6L6 18',
        star: 'M12 3l2.6 5.6 6.1.7-4.5 4.2 1.2 6L12 16.6 6.6 19.5l1.2-6-4.5-4.2 6.1-.7z',
    };
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const icon = d => { const t = el('template'); t.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`; return t.content.firstChild; };
    const button = (d, tip, label, cls, click) => { const b = el('button', 'icon-button small ' + cls); b.type = 'button'; b.dataset.tip = tip; b.setAttribute('aria-label', label); b.append(icon(d)); b.addEventListener('click', e => { e.stopPropagation(); click(); }); return b; };
    const palette = [...JSON.parse(document.querySelector('[data-tag-colors]')?.dataset.palette || '[]'), { color: '#94a3b8', label: bastionSay('Grau') }];
    const title = menu.querySelector('[data-views-name]'), knob = menu.querySelector('summary'), Key = `bastion-view:${document.body.dataset.user || ''}:${url}`;

    /** Vergleichbare Form: feste Reihenfolge, ohne Leeres und ohne die Seitenzahl. */
    const plain = v => Array.isArray(v) ? v.map(plain) : v && typeof v === 'object' ? Object.fromEntries(Object.keys(v).sort().filter(k => k !== 'page').map(k => [k, plain(v[k])]).filter(([, x]) => !(x == null || x === '' || x === false || typeof x === 'object' && !Object.keys(x).length))) : v;
    const form = s => JSON.stringify(plain(full(s)));
    const same = (a, b) => a.localeCompare(b, undefined, { sensitivity: 'accent' }) === 0;
    const find = name => name == null ? undefined : list.find(v => same(v.name, name));
    const matches = v => form(v.state) === form(state()) && (v.scope || '') === scope();

    let chosen = null, changed = false;
    try { chosen = find(localStorage.getItem(Key))?.name ?? null; } catch { }
    if (chosen && !kept && !matches(find(chosen))) chosen = null;
    function choose(name) { chosen = name; try { if (name == null) localStorage.removeItem(Key); else localStorage.setItem(Key, name); } catch { } sync(); render(); }

    function sync() {
        let v = find(chosen);
        changed = !!v && !matches(v);
        // Zurückgesetzt: Dann ist auch keine Vorlage mehr gewählt.
        if (changed && form(state()) === form() && form(v.state) !== form()) { v = undefined; chosen = null; changed = false; try { localStorage.removeItem(Key); } catch { } render(); }
        title.replaceChildren();
        if (v) {
            if (v.color) title.append(dot(v.color));
            title.append(el('span', 'views-label', v.name));
            if (changed) title.append(el('small', 'views-changed', 'geändert'));
        } else title.textContent = 'Vorlagen';
        title.classList.toggle('views-name', !!v);
        if (changed) knob.dataset.tip = 'Der Filter weicht von der Vorlage ab. Im Menü kannst du sie damit überschreiben.'; else delete knob.dataset.tip;
        listEl.querySelector('.view-line.on .view-save')?.classList.toggle('wanted', changed);
    }
    const dot = color => { const d = el('i', 'dc-dot'); d.style.setProperty('--kc', color); return d; };

    async function api(body) {
        const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify(body) });
        if (!r.ok) throw new Error(String(r.status));
        const answer = await r.json();
        // In der Demo kommt statt der Liste ein Hinweis.
        if (!Array.isArray(answer)) throw new Error(answer.message || '');
        list = answer.map(read);
        if (chosen && !find(chosen)) chosen = null;
        render(); sync();
    }
    const failed = text => window.bastionToast(text, 'error');
    const saved = () => { const s = { ...state() }; if ('page' in s) s.page = 1; return s; };

    async function overwrite(v) {
        const before = { op: 'save', name: v.name, state: v.state, scope: v.scope || '' };
        menu.open = false;
        try { await api({ op: 'save', name: v.name, state: saved(), scope: scope() }); } catch { failed('Vorlage konnte nicht gespeichert werden.'); return; }
        choose(v.name);
        window.bastionToast(`Vorlage „${v.name}“ überschrieben.`, 'ok', 10000, {
            action: { text: 'Rückgängig', run: async () => { try { await api(before); window.bastionToast(`Vorlage „${v.name}“ ist wieder wie vorher.`, 'ok'); } catch { failed('Vorlage konnte nicht gespeichert werden.'); } } },
        });
    }
    async function remove(v) {
        if (!await window.bastionConfirm(`Vorlage „${v.name}“ löschen?`)) return;
        try { await api({ op: 'delete', name: v.name }); } catch { failed('Vorlage konnte nicht gelöscht werden.'); }
    }

    async function standard(v) {
        const on = !v.default;
        try { await api({ op: 'default', name: v.name, on }); } catch { failed('Vorlage konnte nicht gespeichert werden.'); return; }
        window.bastionToast(on ? `Die Liste öffnet sich ab jetzt mit der Vorlage „${v.name}“.` : 'Die Liste öffnet sich wieder ohne Vorlage.', 'ok');
    }

    /** Name und Farbe, für eine neue Vorlage und zum Bearbeiten. */
    function dialog(v) {
        menu.open = false;
        const d = el('dialog', 'modal'), f = el('form', 'modal-body'), head = el('div', 'modal-head'), label = el('label', 'field', 'Name'), input = el('input'), error = el('p', 'error'), dots = el('div', 'dc-colors views-colors'), actions = el('div', 'modal-actions');
        const cancel = el('button', 'button secondary', 'Abbrechen'), ok = el('button', 'button', 'Speichern');
        let color = v?.color || '';
        d.dataset.noDirty = ''; f.dataset.noDraft = '';
        head.append(el('h2', '', v ? 'Vorlage bearbeiten' : 'In neuer Vorlage speichern'), button(Icons.x, 'Schließen', 'Schließen', '', () => d.close()));
        input.maxLength = 80; input.required = true; input.value = v?.name || ''; input.autocomplete = 'off'; label.append(input);
        dots.setAttribute('role', 'radiogroup'); dots.setAttribute('aria-label', 'Farbe');
        for (const p of [{ color: '', label: bastionSay('Ohne Farbe') }, ...palette]) {
            const b = el('button', 'dc-dot' + (p.color ? '' : ' none'));
            b.type = 'button'; b.title = p.label; b.setAttribute('role', 'radio'); b.setAttribute('aria-label', p.label); b.setAttribute('aria-checked', String(p.color === color));
            if (p.color) b.style.setProperty('--kc', p.color);
            b.addEventListener('click', () => { color = p.color; dots.querySelectorAll('.dc-dot').forEach(o => o.setAttribute('aria-checked', String(o === b))); });
            dots.append(b);
        }
        const paint = el('div', 'field'); paint.append('Farbe', dots);
        error.hidden = true; error.setAttribute('role', 'alert');
        cancel.type = 'button'; cancel.addEventListener('click', () => d.close()); actions.append(cancel, ok);
        f.append(head, label, paint, error, actions); d.append(f);
        input.addEventListener('input', () => { error.hidden = true; });
        f.addEventListener('submit', async e => {
            e.preventDefault();
            const name = input.value.trim(), other = find(name);
            if (!name) return;
            if (other && other !== v) { error.textContent = `Die Vorlage „${other.name}“ gibt es schon. Zum Überschreiben nimm im Menü das Diskettensymbol daneben.`; error.hidden = false; return; }
            ok.disabled = true;
            const mine = v && chosen === v.name;
            try { await api(v ? { op: 'edit', name: v.name, newName: name, color } : { op: 'save', name, state: saved(), scope: scope(), color }); }
            catch { ok.disabled = false; error.textContent = 'Vorlage konnte nicht gespeichert werden.'; error.hidden = false; return; }
            d.close();
            if (!v || mine) choose(find(name)?.name ?? null);
            window.bastionToast(`Vorlage „${name}“ gespeichert.`, 'ok');
        });
        d.addEventListener('close', () => { d.remove(); knob.focus(); });
        document.body.append(d); d.showModal(); input.select();
    }

    function render() {
        listEl.replaceChildren();
        for (const v of list) {
            const on = chosen != null && same(v.name, chosen), line = el('div', 'view-line' + (on ? ' on' : '')), b = el('button', 'menu-item');
            b.type = 'button'; b.append(v.color ? dot(v.color) : el('i', 'dc-dot blank'), el('span', '', v.name));
            if (on) b.setAttribute('aria-current', 'true');
            // Erst der Filter, dann die Auswahl: Sonst gälte die Vorlage ohne gesetzten Filter gleich wieder als zurückgesetzt.
            b.addEventListener('click', () => { menu.open = false; apply(v.state, v.scope || ''); choose(v.name); });
            const star = button(Icons.star, v.default ? 'Standard: Mit dieser Vorlage öffnet sich die Liste' : 'Als Standard: Die Liste öffnet sich immer damit', `Vorlage ${v.name} als Standard`, 'view-star', () => standard(v));
            star.setAttribute('aria-pressed', String(!!v.default));
            line.append(b, star, button(Icons.save, 'Filter mit aktuell gesetztem überschreiben', `Vorlage ${v.name} überschreiben`, 'view-save', () => overwrite(v)),
                button(Icons.edit, 'Name und Farbe', `Vorlage ${v.name} bearbeiten`, '', () => dialog(v)), button(Icons.drop, 'Löschen', `Vorlage ${v.name} löschen`, 'danger', () => remove(v)));
            listEl.append(line);
        }
        listEl.append(list.length ? el('div', 'menu-sep') : el('div', 'menu-note muted', 'Noch keine Vorlagen. Sie werden in deinem Profil gespeichert.'));
        const add = el('button', 'menu-item'); add.type = 'button'; add.append(icon(Icons.plus), ' ', 'In neuer Vorlage speichern'); add.addEventListener('click', () => dialog());
        listEl.append(add);
    }
    /** Zurück und Neuladen lassen den Filter, wie er war. */
    const fresh = !/^(reload|back_forward)$/.test(performance.getEntriesByType('navigation')[0]?.type) && ![...new URLSearchParams(location.search).keys()].some(k => k !== 'view' && k !== 'tab');
    const first = fresh && list.find(v => v.default && (v.scope || '') === scope());
    // Erst wenn die Seite fertig aufgebaut ist.
    if (first) queueMicrotask(() => { apply(first.state, first.scope || ''); choose(first.name); });
    render(); sync();
    return { sync, api, get list() { return list; } };
};
