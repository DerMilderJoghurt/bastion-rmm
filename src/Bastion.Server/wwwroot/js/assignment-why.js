// „Warum greift das?“ (ab 0.70.2): Erklärung einer Zuweisung im Editor und die Reiter „Zuweisungen“ am Gerät, beim Kunden und am Standort.
(() => {
    'use strict';
    const { get, esc, ico, count, exempt, include, devices } = window.bastionAssignments;
    const Icons = { yes: 'M5 12l5 5L20 7', no: 'M6 6l12 12M18 6L6 18', open: 'M12 7v5l3 2M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z', caret: 'M9 6l6 6-6 6' };
    const sign = ok => `<span class="why-sign ${ok === true ? 'yes' : ok === false ? 'no' : 'open'}">${ico(ok === true ? Icons.yes : ok === false ? Icons.no : Icons.open)}</span>`;

    function steps(list) {
        return `<ul class="why-steps">${list.map(s => `<li>${list.length > 1 ? `<span class="why-join">${s.join ? s.join === 'or' ? 'oder' : 'und' : ''}</span>` : ''}${sign(s.ok)}<div>${s.items ? `<span class="muted">Gruppe</span>${steps(s.items)}`
            : `<span>${esc(s.text)}</span>${s.open ? '<span class="muted fine">noch keine Daten vom Gerät</span>' : s.actual && s.ok !== true ? `<span class="muted fine">am Gerät: ${esc(s.actual)}</span>` : ''}`}</div></li>`).join('')}</ul>`;
    }
    /** plain = ohne Namen der Zuweisung, für „Gerät prüfen“. */
    window.bastionWhy = why => {
        const several = why.rules.length > 1;
        const rules = why.rules.map(r => `<details class="why-rule ${r.applies ? 'on' : ''}" ${r.applies || !several ? 'open' : ''}><summary>${ico(Icons.caret)}${sign(r.applies)}<a href="${esc(why.href)}#regel-${esc(r.id)}" data-tip="Regel öffnen">${esc(r.label)}</a> <span class="muted">${esc(r.note)}</span></summary>${r.steps.length ? steps(r.steps) : ''}</details>`).join('');
        const actions = why.actions.map(a => `<li class="${a.wins ? '' : 'lost'}">${sign(a.wins)}<div><strong>${esc(a.kind)}</strong> <span>${esc(a.summary)}</span>
            <span class="muted fine">${[several && a.rule ? esc(a.rule) : '', a.note ? (a.href ? `<a href="${esc(a.href)}">${esc(a.note)}</a>` : esc(a.note)) : ''].filter(Boolean).join(' · ')}</span></div></li>`).join('');
        return `<div class="why"><p class="why-verdict ${why.applies ? 'yes' : ''}">${sign(why.applies)}<strong>${esc(why.verdict)}</strong></p><div class="why-rules">${rules}</div>
            ${actions ? `<h4>Das gilt dadurch</h4><ul class="why-actions">${actions}</ul>` : ''}</div>`;
    };

    const badge = t => `<span class="badge asg-type-${esc(t.type)}">${esc(t.typeLabel)}</span>`;
    const failed = '<p class="muted asg-none">Die Zuweisungen ließen sich nicht laden. Lade die Seite neu.</p>';

    // ---------------- Gerät ----------------
    const device = document.querySelector('[data-asg-device]:not([data-asg-device=""])');
    async function drawDevice() {
        const r = await get('/assignments?handler=Device&id=' + device.dataset.asgDevice);
        if (!r) { device.innerHTML = failed; return; }
        const open = new Set([...device.querySelectorAll('details.why-item[open]')].map(d => d.dataset.id));
        const on = r.list.filter(w => w.applies && w.active), off = r.list.filter(w => !on.includes(w));
        const row = w => `<details class="card why-item ${on.includes(w) ? '' : 'dim'}" data-id="${esc(w.id)}" ${open.has(w.id) ? 'open' : ''}><summary>${ico(Icons.caret)}
            <span class="why-title"><a href="${esc(w.href)}"><strong>${esc(w.name)}</strong></a> ${badge(w)}${w.active ? '' : ' <span class="badge">Inaktiv</span>'}
            <span class="muted">${on.includes(w) ? w.rules.filter(x => x.applies).map(x => `<a href="${esc(w.href)}#regel-${esc(x.id)}" data-tip="Direkt zu dieser Regel">${esc(x.label)}</a>`).join(', ') + (w.actions.some(a => a.wins) ? ': ' + w.actions.filter(a => a.wins).map(a => `${esc(a.kind)} (${esc(a.summary)})`).join(', ') : '') : esc(w.verdict)}</span></span>
            ${!r.canEdit ? '' : w.exempt ? w.exempt.global ? '<a class="button small ghost" data-need="assignments.edit.exceptions" href="/assignments/exceptions">Globale Ausnahmen</a>' : '<button type="button" class="button small ghost" data-in>Wieder aufnehmen</button>' : w.applies ? '<button type="button" class="button small ghost" data-out>Ausnehmen …</button>' : ''}
            </summary>${window.bastionWhy(w)}</details>`;
        device.innerHTML = `<h2 class="why-head">Gilt hier <span class="count-badge">${on.length}</span></h2>${on.map(row).join('') || '<p class="muted asg-none">Keine aktive Zuweisung betrifft dieses Gerät.</p>'}
            ${off.length ? `<h2 class="why-head">Gilt hier nicht <span class="count-badge">${off.length}</span></h2>${off.map(row).join('')}` : ''}`;
        device.onclick = async e => {
            const b = e.target.closest('[data-out], [data-in]');
            if (!b) return;
            e.preventDefault();
            const w = r.list.find(x => x.id === b.closest('[data-id]').dataset.id), d = r.device;
            const done = b.matches('[data-in]') ? await include(w.id, w.name, w.exempt) : await exempt(w.id, w.name, [{ kind: 'device', id: d.id, label: d.name },
                ...(d.siteId ? [{ kind: 'site', id: d.siteId, label: d.site, count: w.siteCount }] : []), ...(d.customerId ? [{ kind: 'customer', id: d.customerId, label: d.customer, count: w.customerCount }] : [])]);
            if (done) drawDevice();
        };
    }
    if (device) drawDevice();

    // ---------------- Kunde und Standort ----------------
    const place = document.querySelector('[data-asg-customer]:not([data-asg-customer=""])');
    async function drawPlace() {
        const site = place.dataset.site || null, r = await get(`/assignments?handler=Customer&id=${place.dataset.asgCustomer}${site ? '&site=' + site : ''}`);
        if (!r) { place.innerHTML = failed; return; }
        const total = document.querySelector('[data-asg-place-count]');
        if (total) total.textContent = r.list.length;
        const names = new Map(r.sites.map(s => [s.id, s.name]));
        const state = p => p.exempt.map(e => `<span class="badge warn asg-out" ${e.note ? `data-tip="${esc(e.note)}"` : ''}>${e.kind === 'customer' ? 'Kunde ausgenommen' : `${esc(names.get(e.id) || e.name)} ausgenommen`}${e.global ? ' (global)' : r.canEdit ? `<button type="button" data-in="${esc(e.kind)}:${esc(e.id)}" aria-label="Wieder aufnehmen" data-tip="Wieder aufnehmen">×</button>` : ''}</span>`).join(' ');
        place.innerHTML = r.list.length ? `<div class="table-scroll"><table class="devices" data-cols="customer-assignments"><thead><tr><th>Zuweisung</th><th>Typ</th><th class="num">Geräte</th><th>Aktiv</th><th>Ausnahmen</th>${r.canEdit ? '<th data-filter="off" class="live-actions"></th>' : ''}</tr></thead><tbody>${r.list.map(p => `<tr data-id="${esc(p.id)}" data-href="/assignments/${esc(p.id)}">
            <td class="host"><a href="/assignments/${esc(p.id)}">${esc(p.name)}</a></td><td>${badge(p)}</td><td class="num">${p.count ? `<button type="button" class="link-button" data-devices>${p.count}</button>` : '0'}</td>
            <td>${p.active ? '<span class="badge ok">Aktiv</span>' : '<span class="badge">Inaktiv</span>'}</td><td>${state(p) || '<span class="muted">–</span>'}</td>
            ${r.canEdit ? `<td class="live-actions">${p.count ? '<button type="button" class="button small ghost" data-out>Ausnehmen …</button>' : ''}</td>` : ''}</tr>`).join('')}</tbody></table></div>`
            : `<p class="muted asg-none">Keine Zuweisung betrifft Geräte ${site ? 'dieses Standorts' : 'dieses Kunden'}.</p>`;
        place.onclick = async e => {
            const p = r.list.find(x => x.id === e.target.closest('tr')?.dataset.id), back = e.target.closest('[data-in]');
            if (!p) return;
            if (e.target.closest('[data-devices]')) devices(p.id, p.name, r.canEdit, drawPlace);
            else if (back) { if (await include(p.id, p.name, p.exempt.find(x => `${x.kind}:${x.id}` === back.dataset.in))) drawPlace(); }
            else if (e.target.closest('[data-out]')) {
                const whole = { kind: 'customer', id: r.id, label: r.name, count: p.count }, parts = r.sites.filter(s => p.sites[s.id]).map(s => ({ kind: 'site', id: s.id, label: s.name, count: p.sites[s.id] }));
                if (await exempt(p.id, p.name, site ? parts.filter(s => s.id === site) : [whole, ...parts])) drawPlace();
            }
        };
    }
    if (place) drawPlace();
})();
