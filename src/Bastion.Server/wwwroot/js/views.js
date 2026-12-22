// Menü „Vorlagen“ (ab 0.46.0 gemeinsam genutzt): benannte Filter im Benutzerprofil speichern, anwenden, löschen.
//   menu   <details> mit einem Element [data-…-list]
//   list   Vorlagen vom Server [{ name, state, scope }]
//   url    Endpunkt für save und delete
//   token  Anti-Forgery-Token
//   state() aktueller Filterzustand, apply(state) stellt ihn wieder her
window.bastionViews = ({ menu, listEl, list, url, token, state, apply }) => {
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    async function api(body) {
        const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify(body) });
        if (!r.ok) throw new Error(String(r.status));
        list = await r.json();
        render();
    }
    function render() {
        listEl.textContent = '';
        const add = el('button', 'menu-item', '+ Aktuelle Filter speichern …'); add.type = 'button';
        add.addEventListener('click', async () => {
            menu.open = false;
            const name = await window.bastionPrompt('Name der Vorlage', '', { ok: 'Speichern' });
            if (!name) return;
            try { await api({ op: 'save', name, state: state(), scope: '' }); window.bastionToast(`Vorlage „${name}“ gespeichert.`, 'ok'); }
            catch { window.bastionToast('Vorlage konnte nicht gespeichert werden.', 'error'); }
        });
        listEl.append(add);
        if (list.length) listEl.append(el('div', 'menu-sep'));
        for (const v of list) {
            const line = el('div', 'view-line');
            const b = el('button', 'menu-item', v.name); b.type = 'button';
            b.addEventListener('click', () => { menu.open = false; apply(v.state); });
            const del = el('button', 'icon-button small'); del.type = 'button'; del.setAttribute('aria-label', `Vorlage ${v.name} löschen`); del.dataset.tip = 'Löschen';
            del.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18" /></svg>';
            del.addEventListener('click', async e => {
                e.stopPropagation();
                if (!await window.bastionConfirm(`Vorlage „${v.name}“ löschen?`)) return;
                try { await api({ op: 'delete', name: v.name }); }
                catch { window.bastionToast('Vorlage konnte nicht gelöscht werden.', 'error'); }
            });
            line.append(b, del); listEl.append(line);
        }
        if (!list.length) listEl.append(el('div', 'menu-note muted', 'Noch keine Vorlagen. Sie werden in deinem Profil gespeichert.'));
    }
    render();
};
