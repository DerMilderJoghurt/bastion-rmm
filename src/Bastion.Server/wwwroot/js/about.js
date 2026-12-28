// „Über …“ (ab 0.98.0): Einzelheiten zu einem Fehler und die Auswahl über den Komponenten.
(() => {
    'use strict';
    const { el, button, iconButton, call, copy } = window.bastionDom;
    const Close = 'M6 6l12 12M18 6L6 18';

    // ---- Fehler-Protokoll ----
    /** Text für eine Meldung an die Entwickler. Wer betroffen war, steht nicht dabei, das geht dort niemanden etwas an. */
    const report = e => [e.title, `Status: ${e.label}`, `Adresse: ${e.way} ${e.place}`, `Anzahl: ${e.count}`, `Zuletzt: ${e.lastAt}`, `Version: ${e.version}`, e.reason && `Grund: ${e.reason}`, e.detail && `\n${e.detail}`].filter(Boolean).join('\n');
    const person = p => { if (!p.href) return p.label; const a = el('a', null, p.label); a.href = p.href; return el('span', null, a, p.agentVersion && `, Agent ${p.agentVersion}`); };
    let open = false;

    async function show(row) {
        if (open) return;
        open = true;
        let e;
        try { e = await call(`/about?handler=Error&id=${encodeURIComponent(row.dataset.error)}`); }
        catch (ex) { open = false; window.bastionToast(ex.message === 'Fehler 404' ? 'Diesen Eintrag gibt es nicht mehr.' : ex.message, 'error'); return; }
        const d = el('dialog', 'modal wide ab-dialog'), facts = [];
        const fact = (name, value) => facts.push(el('dt', null, name), el('dd', null, value));
        fact('Status', el('span', 'badge ' + e.badge, e.label));
        fact('Adresse', el('span', null, el('span', 'mono', e.place), el('span', 'muted', ` · ${e.way}`)));
        if (e.who.length) fact('Von', el('span', 'ab-who', ...e.who.map(p => el('span', null, person(p)))));
        fact('Anzahl', e.count.toLocaleString(bastionLang.numbers));
        fact('Zum ersten Mal', e.firstAt);
        fact('Zuletzt', e.lastAt);
        fact('Version', e.version);
        if (e.reason) fact('Grund', e.reason);
        const more = e.detail && el('details', null, el('summary', null, 'Technische Angaben'), el('pre', 'ab-pre', e.detail));
        if (more) more.open = true;
        const drop = window.bastionNeed('errors.view.delete', button('Löschen', 'secondary danger-text', () => { d.close(); row.querySelector('form[data-bulk-name] button')?.click(); }));
        const title = el('h2', null, e.title), body = el('div', 'modal-body', el('div', 'modal-head', title, iconButton(Close, 'Schließen', () => d.close())), el('p', null, e.text),
            el('div', 'notice info', el('strong', null, 'Was du tun kannst:'), ` ${e.advice}`), el('dl', 'ab-kv', ...facts), more,
            el('div', 'modal-actions', drop, button('Angaben kopieren', 'secondary', () => copy(report(e))), button('Schließen', '', () => d.close())));
        title.id = 'ab-error-title'; d.setAttribute('aria-labelledby', title.id);
        d.dataset.noDraft = '';
        d.append(body);
        d.addEventListener('close', () => { open = false; d.remove(); });
        document.body.append(d); d.showModal(); document.activeElement?.blur();
    }
    document.querySelector('[data-about-errors]')?.addEventListener('click', e => { const knob = e.target.closest('[data-error-open]'); if (knob) show(knob.closest('tr')); });

    // ---- Komponenten ----
    document.addEventListener('DOMContentLoaded', () => {
        const root = document.querySelector('[data-about-parts]'), table = root.querySelector('table'), chips = [...root.querySelectorAll('[data-group]')];
        let group = '';
        const rows = () => [...table.tBodies[0].rows], wanted = () => rows().filter(r => !group || r.dataset.part === group);
        const filter = window.bastionFilter.attach(table, { items: wanted, change: () => { foot.reset(); render(); } });
        const render = () => { const part = new Set(foot.slice(filter.apply(wanted()))); rows().forEach(r => { r.hidden = !part.has(r); }); };
        const foot = window.bastionPaging.footerAfter(table.closest('.table-scroll'), 'about-parts', render);
        for (const c of chips) c.addEventListener('click', () => {
            group = c.dataset.group;
            for (const x of chips) { x.classList.toggle('on', x === c); x.setAttribute('aria-pressed', x === c); }
            foot.reset(); filter.refresh(); render();
        });
        render();
        window.bastionFresh?.on('[data-about-parts] table', () => { filter.refresh(); render(); });
    });
})();
