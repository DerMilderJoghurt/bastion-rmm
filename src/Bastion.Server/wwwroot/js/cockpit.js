// Cockpit (ab 0.27.0): Heartbeat-Verlauf, Sparkline, Status-Ring. Ab 0.55.0 mit Bearbeitungsmodus.
(() => {
    const NS = 'http://www.w3.org/2000/svg';
    const svgEl = (tag, attrs) => { const e = document.createElementNS(NS, tag); for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v); return e; };
    const hourText = t => new Date(t).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' });

    // ---------- Heartbeats: Flächendiagramm mit Fadenkreuz ----------
    const wrap = document.querySelector('[data-heartbeats]');
    let points = wrap ? JSON.parse(wrap.dataset.points || '[]') : [];
    function drawArea() {
        if (!wrap?.clientWidth || !points.length) return; // ausgeblendet
        const svg = wrap.querySelector('svg'), tip = wrap.querySelector('.chart-tip');
        const W = wrap.clientWidth, H = 240, L = 36, R = 12, T = 12, B = 26;
        svg.setAttribute('viewBox', `0 0 ${W} ${H}`); svg.setAttribute('width', W); svg.setAttribute('height', H);
        svg.textContent = '';
        const max = Math.max(1, ...points.map(p => p.v));
        const nice = max <= 4 ? max : Math.ceil(max / 4) * 4;
        const x = i => L + (W - L - R) * (points.length === 1 ? 0.5 : i / (points.length - 1));
        const y = v => T + (H - T - B) * (1 - v / nice);
        // Raster und Achsen zurückhaltend.
        for (const v of [...new Set([0, 1, 2, 3, 4].map(k => Math.round(nice * k / 4)))]) {
            const yy = y(v);
            svg.append(svgEl('line', { x1: L, x2: W - R, y1: yy, y2: yy, class: 'grid' }));
            const t = svgEl('text', { x: L - 8, y: yy + 4, class: 'axis', 'text-anchor': 'end' }); t.textContent = v; svg.append(t);
        }
        points.forEach((p, i) => {
            if (i % 6 !== 0 && i !== points.length - 1) return;
            const t = svgEl('text', { x: x(i), y: H - 6, class: 'axis', 'text-anchor': i === 0 ? 'start' : i === points.length - 1 ? 'end' : 'middle' });
            t.textContent = hourText(p.t); svg.append(t);
        });
        const line = points.map((p, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(p.v).toFixed(1)}`).join('');
        const defs = svgEl('defs', {}); const g = svgEl('linearGradient', { id: 'hb-fill', x1: 0, y1: 0, x2: 0, y2: 1 });
        g.append(svgEl('stop', { offset: '0%', class: 'fill-top' }), svgEl('stop', { offset: '100%', class: 'fill-bottom' })); defs.append(g); svg.append(defs);
        svg.append(svgEl('path', { d: `${line}L${x(points.length - 1)},${y(0)}L${x(0)},${y(0)}Z`, class: 'area', fill: 'url(#hb-fill)' }));
        svg.append(svgEl('path', { d: line, class: 'line' }));
        const cross = svgEl('line', { y1: T, y2: H - B, class: 'cross', visibility: 'hidden' });
        const dot = svgEl('circle', { r: 5, class: 'dot', visibility: 'hidden' });
        svg.append(cross, dot);
        const hit = svgEl('rect', { x: L, y: 0, width: W - L - R, height: H, fill: 'transparent' }); svg.append(hit);
        const show = clientX => {
            const r = svg.getBoundingClientRect();
            const i = Math.max(0, Math.min(points.length - 1, Math.round((clientX - r.left - L) / (W - L - R) * (points.length - 1))));
            const p = points[i], xx = x(i), yy = y(p.v);
            cross.setAttribute('x1', xx); cross.setAttribute('x2', xx); cross.setAttribute('visibility', 'visible');
            dot.setAttribute('cx', xx); dot.setAttribute('cy', yy); dot.setAttribute('visibility', 'visible');
            const end = new Date(p.t + 3600000);
            tip.innerHTML = '';
            const head = document.createElement('div'); head.className = 'chart-tip-head'; head.textContent = `${hourText(p.t)}–${hourText(end)} Uhr`;
            const val = document.createElement('div'); val.innerHTML = '<span class="legend-dot series"></span> '; val.append(`${p.v} online`);
            tip.append(head, val); tip.hidden = false;
            tip.style.left = Math.min(xx + 12, W - tip.offsetWidth - 4) + 'px'; tip.style.top = Math.max(0, yy - 50) + 'px';
        };
        hit.addEventListener('mousemove', e => show(e.clientX));
        hit.addEventListener('mouseleave', () => { tip.hidden = true; cross.setAttribute('visibility', 'hidden'); dot.setAttribute('visibility', 'hidden'); });
        const avg = points.reduce((s, p) => s + p.v, 0) / points.length;
        document.querySelector('[data-avg]').textContent = `Durchschnitt: ${avg.toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })}`;
    }
    // Sparkline in der Kachel „Online-Geräte“.
    function drawSpark() {
        const spark = document.querySelector('[data-spark]');
        if (!spark || points.length < 2) return;
        const max = Math.max(1, ...points.map(p => p.v));
        const d = points.map((p, i) => `${i ? 'L' : 'M'}${(i / (points.length - 1) * 120).toFixed(1)},${(34 - p.v / max * 30).toFixed(1)}`).join('');
        spark.replaceChildren(svgEl('path', { d: d + 'L120,36L0,36Z', class: 'spark-area' }), svgEl('path', { d, class: 'spark-line' }));
    }

    // ---------- Status-Ring ----------
    function drawDonut(donut) {
        const parts = JSON.parse(donut.dataset.parts || '[]').filter(p => p.value > 0 || !['never', 'down', 'removed'].includes(p.key));
        const total = +donut.dataset.total || 0;
        const svg = svgEl('svg', { viewBox: '0 0 120 120', class: 'donut', role: 'img', 'aria-label': 'Status-Verteilung' });
        const R = 48, C = 2 * Math.PI * R;
        svg.append(svgEl('circle', { cx: 60, cy: 60, r: R, class: 'donut-track' }));
        let offset = 0;
        const gap = parts.filter(p => p.value > 0).length > 1 ? 2 : 0;
        for (const p of parts) {
            if (!p.value || !total) continue;
            const len = C * p.value / total;
            const seg = svgEl('circle', { cx: 60, cy: 60, r: R, class: 'donut-seg ' + p.key, 'stroke-dasharray': `${Math.max(0, len - gap)} ${C}`, 'stroke-dashoffset': -offset, transform: 'rotate(-90 60 60)' });
            const title = svgEl('title', {}); title.textContent = `${p.label}: ${p.value}`; seg.append(title);
            svg.append(seg); offset += len;
        }
        const num = svgEl('text', { x: 60, y: 60, class: 'donut-num', 'text-anchor': 'middle' }); num.textContent = total;
        const sub = svgEl('text', { x: 60, y: 76, class: 'donut-sub', 'text-anchor': 'middle' }); sub.textContent = 'Geräte';
        svg.append(num, sub);
        const legend = document.createElement('div'); legend.className = 'donut-legend';
        for (const p of parts) {
            const row = document.createElement('div'); row.className = 'donut-row';
            row.innerHTML = `<span class="legend-dot ${p.key}"></span><span></span><strong></strong>`;
            row.children[1].textContent = p.label; row.children[2].textContent = p.value; legend.append(row);
        }
        const sum = document.createElement('div'); sum.className = 'donut-row total'; sum.innerHTML = '<span></span><span>Gesamt</span><strong></strong>'; sum.children[2].textContent = total; legend.append(sum);
        donut.replaceChildren(svg, legend);
    }
    bastionFresh.each('[data-donut]', drawDonut);
    bastionFresh.on('[data-donut]', drawDonut);
    bastionFresh.on('[data-heartbeats]', () => { points = JSON.parse(wrap.dataset.points || '[]'); drawSpark(); drawArea(); });
    bastionFresh.on('[data-spark]', drawSpark);

    // ---------- Anpassen: Kacheln sortieren, entfernen und hinzufügen ----------
    let data = JSON.parse(document.getElementById('cockpit-data').textContent);
    const $ = q => document.querySelector(q);
    const grid = $('[data-tiles]'), addCard = $('[data-tile-add]'), dialog = $('#cockpit-add');
    let catalog = new Map(data.catalog.map(t => [t.key, t])), areas = new Map(data.areas.map(a => [a.key, a]));
    const I = { grip: 'M9 6h.01M15 6h.01M9 12h.01M15 12h.01M9 18h.01M15 18h.01', close: 'M6 6l12 12M18 6L6 18', add: 'M12 5v14M5 12h14', check: 'M5 12.5l4.5 4.5L19 7.5', area: 'M4 5h16v6H4zM4 15h7v4H4zM15 15h5v4h-5z' };
    const ico = d => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}" /></svg>`;
    const cards = () => [...grid.querySelectorAll('[data-tile]')];
    const card = key => grid.querySelector(`[data-tile="${key}"]`);
    let editing = false, sections = new Set(data.sections), snapshot = null;

    async function save(tiles, list) {
        const r = await fetch('/api/me/cockpit', {
            method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: $('input[name="__RequestVerificationToken"]')?.value || '' },
            body: JSON.stringify({ tiles, sections: list }),
        });
        if (!r.ok) throw new Error(String(r.status));
    }
    // Bis 0.53 lag die Auswahl nur im Browser: einmal ins Profil übernehmen.
    const OldKey = 'bastion.cockpit.hidden';
    try {
        const old = JSON.parse(localStorage.getItem(OldKey) || '[]');
        if (!data.neverSaved || !old.length) localStorage.removeItem(OldKey);
        else save(data.tiles.filter(k => !old.includes(k)), data.sections.filter(k => !old.includes(k))).then(() => { localStorage.removeItem(OldKey); location.reload(); }, () => { });
    } catch { }

    function button(cls, icon, label) {
        const b = document.createElement('button'); b.type = 'button'; b.className = cls; b.innerHTML = ico(icon); b.setAttribute('aria-label', label); b.title = label;
        return b;
    }
    /** Griff und X an eine Kachel oder einen Bereich hängen. */
    function arm(node) {
        if (node.querySelector(':scope > .tile-tools')) return;
        const key = node.dataset.tile, name = (key ? catalog.get(key) : areas.get(node.dataset.section))?.title || '';
        const tools = document.createElement('div'); tools.className = 'tile-tools';
        if (key) {
            const grip = button('tile-grip', I.grip, `${name} verschieben (Pfeiltasten oder ziehen)`);
            grip.addEventListener('pointerdown', e => drag(e, node, grip));
            grip.addEventListener('keydown', e => {
                const step = { ArrowLeft: -1, ArrowUp: -1, ArrowRight: 1, ArrowDown: 1 }[e.key];
                if (!step) return;
                e.preventDefault();
                const list = cards(), i = list.indexOf(node), other = list[i + step];
                if (!other) return;
                step < 0 ? other.before(node) : other.after(node);
                grip.focus();
            });
            tools.append(grip);
        }
        const x = button('tile-remove', I.close, `${name} entfernen`);
        x.addEventListener('click', async () => {
            if (!await window.bastionConfirm('Du kannst sie jederzeit wieder hinzufügen.', { title: `„${name}“ entfernen?`, ok: 'Entfernen', danger: true })) return;
            if (key) { const next = node.nextElementSibling; node.remove(); (next?.querySelector('.tile-remove') || addCard).focus(); }
            else { sections.delete(node.dataset.section); node.hidden = true; addCard.focus(); }
        });
        tools.append(x); node.append(tools);
    }
    function drag(e, node, grip) {
        if (e.button) return;
        e.preventDefault();
        grip.focus();
        grip.setPointerCapture(e.pointerId);
        node.classList.add('dragging');
        const move = ev => {
            const over = document.elementsFromPoint(ev.clientX, ev.clientY).map(x => x.closest('[data-tiles] > [data-tile]')).find(x => x && x !== node);
            if (over) {
                const r = over.getBoundingClientRect(), list = cards(), forward = list.indexOf(over) > list.indexOf(node);
                // Erst tauschen, wenn der Zeiger über die Mitte ist, sonst springen Kacheln hin und her.
                const oneColumn = r.width > grid.clientWidth * .7;
                const past = oneColumn ? (forward ? ev.clientY > r.top + r.height / 2 : ev.clientY < r.top + r.height / 2) : (forward ? ev.clientX > r.left + r.width / 3 : ev.clientX < r.right - r.width / 3);
                if (past) { forward ? over.after(node) : over.before(node); if (!grip.hasPointerCapture(ev.pointerId)) grip.setPointerCapture(ev.pointerId); }
            }
            if (ev.clientY < 60) scrollBy(0, -14); else if (ev.clientY > innerHeight - 60) scrollBy(0, 14);
        };
        const end = () => {
            node.classList.remove('dragging');
            document.removeEventListener('pointermove', move); document.removeEventListener('pointerup', end); document.removeEventListener('pointercancel', end);
        };
        document.addEventListener('pointermove', move); document.addEventListener('pointerup', end); document.addEventListener('pointercancel', end);
    }
    const loaded = new Map();
    async function load(key) {
        if (!loaded.has(key)) {
            const r = await fetch(`/cockpit?handler=Tile&key=${encodeURIComponent(key)}`);
            if (!r.ok || r.redirected) throw new Error(String(r.status));
            loaded.set(key, await r.text());
        }
        const t = document.createElement('template'); t.innerHTML = loaded.get(key).trim();
        return t.content.querySelector('[data-tile]');
    }
    async function addTile(key) {
        const node = await load(key);
        if (!editing || card(key)) return;
        addCard.before(node); arm(node); drawSpark();
    }
    function showSections() {
        document.querySelectorAll('[data-section]').forEach(n => { n.hidden = !sections.has(n.dataset.section); if (editing) arm(n); });
        drawArea();
    }
    function mode(on) {
        editing = on;
        document.body.classList.toggle('cockpit-editing', on);
        $('[data-cockpit-customize]').hidden = on;
        for (const q of ['[data-cockpit-actions]', '[data-cockpit-hint]', '[data-tile-add]']) $(q).hidden = !on;
        if (on) cards().forEach(arm); else document.querySelectorAll('.tile-tools').forEach(t => t.remove());
        showSections();
    }
    $('[data-cockpit-customize]').addEventListener('click', () => {
        snapshot = { nodes: cards(), sections: [...sections] };
        mode(true);
    });
    function cancel() {
        cards().forEach(n => n.remove());
        snapshot.nodes.forEach(n => addCard.before(n));
        sections = new Set(snapshot.sections);
        mode(false);
        $('[data-cockpit-customize]').focus();
    }
    $('[data-cockpit-cancel]').addEventListener('click', cancel);
    $('[data-cockpit-reset]').addEventListener('click', async e => {
        const b = e.currentTarget; b.disabled = true;
        try {
            const keys = data.defaults.tiles.filter(k => catalog.has(k)), have = new Map([...snapshot.nodes, ...cards()].map(n => [n.dataset.tile, n]));
            const nodes = await Promise.all(keys.map(k => have.get(k) || load(k)));
            if (!editing) return;
            cards().forEach(n => n.remove());
            nodes.forEach(n => { addCard.before(n); arm(n); });
            sections = new Set(data.defaults.sections);
            showSections(); drawSpark();
            window.bastionCockpitAlarms?.load();
        } catch { window.bastionToast('Der Standard konnte nicht geladen werden.', 'error'); }
        finally { b.disabled = false; }
    });
    $('[data-cockpit-save]').addEventListener('click', async e => {
        const b = e.currentTarget; b.disabled = true;
        // Kacheln, für die gerade ein Recht fehlt, bleiben gespeichert.
        const missing = data.tiles.filter(k => !catalog.has(k));
        try {
            await save([...cards().map(n => n.dataset.tile), ...missing], [...sections]);
            data.tiles = [...cards().map(n => n.dataset.tile), ...missing];
            mode(false);
            window.bastionToast('Cockpit gespeichert.', 'ok');
        } catch { window.bastionToast('Das Cockpit konnte nicht gespeichert werden.', 'error'); }
        finally { b.disabled = false; }
    });
    // Im Bearbeitungsmodus führt eine Kachel nirgendwohin.
    document.addEventListener('click', e => {
        if (editing && e.target.closest('[data-tile], [data-section]') && !e.target.closest('details')) e.preventDefault();
    }, true);
    document.addEventListener('dragstart', e => { if (editing && e.target.closest?.('[data-tile], [data-section]')) e.preventDefault(); });

    // Dialog „Kachel hinzufügen“
    const list = dialog.querySelector('[data-add-list]'), search = dialog.querySelector('[data-add-search]');
    function entry(item, icon, present, add) {
        const b = document.createElement('button'); b.type = 'button'; b.className = 'tile-option';
        b.innerHTML = `<span class="ctile-icon">${ico(icon)}</span><span class="tile-option-text"><strong></strong><span></span></span><span class="tile-option-state"></span>`;
        b.querySelector('strong').textContent = item.title; b.querySelector('.tile-option-text > span').textContent = item.text;
        b.dataset.search = `${item.title} ${item.text}`.toLowerCase();
        const state = is => { b.disabled = is; b.lastChild.innerHTML = is ? `<span class="badge">Bereits vorhanden</span>` : ico(I.add); };
        state(present);
        b.addEventListener('click', async () => {
            b.disabled = true;
            try { await add(); state(true); } catch { b.disabled = false; window.bastionToast('Die Kachel konnte nicht geladen werden.', 'error'); }
        });
        return b;
    }
    function filter() {
        const words = search.value.trim().toLowerCase().split(/\s+/);
        let any = false;
        list.querySelectorAll('section').forEach(g => {
            const name = g.querySelector('h3').textContent.toLowerCase();
            let shown = 0;
            g.querySelectorAll('.tile-option').forEach(b => { b.hidden = !words.every(w => (name + ' ' + b.dataset.search).includes(w)); if (!b.hidden) shown++; });
            g.hidden = !shown; any ||= shown > 0;
        });
        list.querySelector('.empty').hidden = any;
    }
    addCard.addEventListener('click', () => {
        list.textContent = '';
        const groups = new Map();
        const into = (title, node) => {
            if (!groups.has(title)) {
                const s = document.createElement('section'), h = document.createElement('h3'), d = document.createElement('div');
                h.textContent = title; d.className = 'tile-options'; s.append(h, d); list.append(s); groups.set(title, d);
            }
            groups.get(title).append(node);
        };
        for (const t of data.catalog) into(t.group, entry(t, t.icon, !!card(t.key), () => addTile(t.key)));
        for (const a of data.areas) if ($(`[data-section="${a.key}"]`)) into('Leisten & Diagramme', entry(a, I.area, sections.has(a.key), async () => { sections.add(a.key); showSections(); if (a.key === 'current-alarms') await window.bastionCockpitAlarms?.load(); }));
        const none = document.createElement('p'); none.className = 'empty muted'; none.textContent = 'Keine Kachel gefunden.'; list.append(none);
        search.value = ''; filter();
        dialog.showModal(); search.focus();
    });
    search.addEventListener('input', filter);
    dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));

    drawSpark();
    drawArea();
    let rt = 0; addEventListener('resize', () => { clearTimeout(rt); rt = setTimeout(drawArea, 120); });
    // Die Kennzahlen holt fresh.js, solange niemand umbaut. Hier geht es um die Auswahl, falls sie sich woanders geändert hat.
    bastionFresh.data('#cockpit-data', d => {
        data = d; sections = new Set(d.sections);
        catalog = new Map(d.catalog.map(t => [t.key, t])); areas = new Map(d.areas.map(a => [a.key, a]));
        drawArea();
    });
    document.addEventListener('bastion:fresh', () => loaded.clear());
})();
