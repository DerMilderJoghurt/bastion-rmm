// Tags eines Kunden oder Standorts mit dem Schalter „Vererben“ je Tag (ab 0.70.2).
(() => {
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    document.querySelectorAll('[data-tag-box]').forEach(box => {
        const rows = box.querySelector('[data-tag-rows]'), input = box.querySelector('[data-tag-input]'), pass = box.querySelector('[data-tag-pass]');
        const token = box.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '', canEdit = box.dataset.edit === '1';
        const same = (a, b) => a.toLowerCase() === b.toLowerCase();
        let data = JSON.parse(box.querySelector('[data-tag-data]').textContent), queue = Promise.resolve();

        function render() {
            rows.replaceChildren(...data.tags.map(t => {
                const li = el('li'), on = data.inherited.some(x => same(x, t));
                li.append(el('span', 'tag', t));
                if (!canEdit) { if (on) li.append(el('small', 'muted', 'Wird vererbt')); return li; }
                const label = el('label', 'asg-switch'), check = el('input');
                label.dataset.tip = `Vererben ${box.dataset.below}`;
                check.type = 'checkbox'; check.setAttribute('role', 'switch'); check.checked = on;
                check.addEventListener('change', () => save(d => ({ tags: d.tags, inherited: check.checked ? [...d.inherited, t] : d.inherited.filter(x => !same(x, t)) }), check.checked ? `„${t}“ wird vererbt.` : `„${t}“ wird nicht mehr vererbt.`));
                label.append(check, el('span', 'asg-switch-track'), 'Vererben');
                const x = el('button', 'tag-x', '×');
                x.type = 'button'; x.setAttribute('aria-label', `${t} entfernen`); x.dataset.tip = 'Entfernen';
                x.addEventListener('click', async () => await window.bastionConfirm(`Tag „${t}“ entfernen?${on ? ' Er wird dann auch nicht mehr vererbt.' : ''}`) && save(d => ({ tags: d.tags.filter(y => !same(y, t)), inherited: d.inherited.filter(y => !same(y, t)) }), `„${t}“ entfernt.`));
                li.append(label, x);
                return li;
            }));
        }
        // Nacheinander, sonst überholt eine Änderung die andere.
        const save = (change, done) => queue = queue.then(async () => {
            const next = change(data);
            try {
                const r = await fetch(box.dataset.url, {
                    method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded', RequestVerificationToken: token },
                    body: new URLSearchParams({ tags: next.tags.join(','), inherited: next.inherited.join(','), __RequestVerificationToken: token }),
                });
                if (!r.ok) throw new Error(String(r.status));
                data = await r.json();
                window.bastionToast?.(done, 'ok');
            } catch { window.bastionToast?.('Die Tags konnten nicht gespeichert werden.', 'error'); }
            render();
        });
        input?.addEventListener('keydown', e => {
            if (e.key !== 'Enter' && e.key !== ',') return;
            e.preventDefault();
            const added = input.value.split(/[,;]/).map(t => t.trim()).filter(Boolean), on = pass.checked;
            if (!added.length) return;
            input.value = '';
            save(d => {
                const fresh = added.filter(t => !d.tags.some(x => same(x, t)));
                return { tags: [...d.tags, ...fresh], inherited: on ? [...d.inherited, ...added] : d.inherited };
            }, `„${added.join('“, „')}“ ${on ? 'hinzugefügt und vererbt' : 'hinzugefügt'}.`);
        });
        render();
    });
})();
