// Cockpit (ab 0.27.0): Heartbeat-Verlauf, Sparkline, Status-Ring, ein-/ausblendbare Kacheln.
(() => {
    const NS = 'http://www.w3.org/2000/svg';
    const svgEl = (tag, attrs) => { const e = document.createElementNS(NS, tag); for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v); return e; };
    const hourText = t => new Date(t).toLocaleTimeString('de-DE', { hour: '2-digit', minute: '2-digit' });

    // ---------- Heartbeats: Flächendiagramm mit Fadenkreuz ----------
    const wrap = document.querySelector('[data-heartbeats]');
    const points = wrap ? JSON.parse(wrap.dataset.points || '[]') : [];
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
        document.querySelector('[data-avg]').textContent = `Durchschnitt: ${avg.toLocaleString('de-DE', { maximumFractionDigits: 1 })}`;
    }
    // Sparkline in der Kachel „Online-Geräte“.
    const spark = document.querySelector('[data-spark]');
    if (spark && points.length > 1) {
        const max = Math.max(1, ...points.map(p => p.v));
        const d = points.map((p, i) => `${i ? 'L' : 'M'}${(i / (points.length - 1) * 120).toFixed(1)},${(34 - p.v / max * 30).toFixed(1)}`).join('');
        spark.append(svgEl('path', { d: d + 'L120,36L0,36Z', class: 'spark-area' }), svgEl('path', { d, class: 'spark-line' }));
    }

    // ---------- Status-Ring ----------
    const donut = document.querySelector('[data-donut]');
    if (donut) {
        const parts = JSON.parse(donut.dataset.parts || '[]').filter(p => p.value > 0 || (p.key !== 'never' && p.key !== 'down'));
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
        donut.append(svg, legend);
    }

    // ---------- Anpassen: Kacheln ein- und ausblenden ----------
    const dialog = document.getElementById('cockpit-customize');
    const saved = JSON.parse(dialog.dataset.hidden || 'null');
    const hidden = new Set(saved || []);
    const apply = () => document.querySelectorAll('[data-tile]').forEach(t => t.hidden = hidden.has(t.dataset.tile));
    let saving = Promise.resolve();
    // Nacheinander speichern, damit bei schnellen Klicks der letzte Stand gewinnt.
    const save = () => saving = saving.then(async () => {
        try {
            const r = await fetch('/api/me/cockpit-tiles', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: document.querySelector('input[name="__RequestVerificationToken"]')?.value || '' }, body: JSON.stringify({ hidden: [...hidden] }) });
            if (!r.ok) throw new Error();
            return true;
        } catch { window.bastionToast('Auswahl konnte nicht gespeichert werden.', 'error'); return false; }
    });
    // Bis 0.53 lag die Auswahl nur im Browser: einmal ins Profil übernehmen.
    const OldKey = 'bastion.cockpit.hidden';
    try {
        const old = JSON.parse(localStorage.getItem(OldKey) || '[]');
        if (saved) localStorage.removeItem(OldKey);
        else if (old.length) { old.forEach(k => hidden.add(k)); save().then(ok => ok && localStorage.removeItem(OldKey)); }
    } catch { }
    document.querySelector('[data-cockpit-customize]').addEventListener('click', () => {
        const list = dialog.querySelector('[data-customize-list]'); list.textContent = '';
        document.querySelectorAll('[data-tile]').forEach(t => {
            const name = t.querySelector('.ctile-head, h2, strong')?.textContent.trim().replace(/^\d+ /, '') || t.dataset.tile;
            const l = document.createElement('label'); l.className = 'check';
            const cb = document.createElement('input'); cb.type = 'checkbox'; cb.checked = !hidden.has(t.dataset.tile);
            cb.addEventListener('change', () => {
                if (cb.checked) hidden.delete(t.dataset.tile); else hidden.add(t.dataset.tile);
                save(); apply(); if (t.dataset.tile === 'heartbeats') drawArea();
            });
            l.append(cb, ' ', name); list.append(l);
        });
        dialog.showModal();
    });
    dialog.querySelectorAll('[data-close-dialog]').forEach(b => b.addEventListener('click', () => dialog.close()));
    dialog.querySelector('[data-customize-reset]').addEventListener('click', () => { hidden.clear(); save(); apply(); dialog.close(); drawArea(); });
    apply();
    drawArea();
    let rt = 0; addEventListener('resize', () => { clearTimeout(rt); rt = setTimeout(drawArea, 120); });
    // Kennzahlen jede Minute frisch laden, solange nichts offen ist.
    setInterval(() => { if (!document.hidden && !document.querySelector('dialog[open], details[open]')) location.reload(); }, 60000);
})();
