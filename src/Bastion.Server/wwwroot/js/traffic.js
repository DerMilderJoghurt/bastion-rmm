// Netzwerkverkehr einer Schnittstelle: zwei Linien auf einer Achse. Bis 0.82 Teil von network-page.js, seit 0.83.0 auch auf der Seite von Netzwerkgeräten mit Agent.
(() => {
    'use strict';
    const page = document.querySelector('[data-net-traffic]');
    if (!page) return;
    const $ = s => page.querySelector(s), base = page.dataset.netTraffic || `${location.pathname}?handler=Traffic`;
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
    const chart = $('[data-net-chart]');
    const NS = 'http://www.w3.org/2000/svg';
    const svgEl = (tag, attrs) => { const e = document.createElementNS(NS, tag); for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v); return e; };
    const Units = [[1e9, 'Gbit/s'], [1e6, 'Mbit/s'], [1e3, 'kbit/s'], [1, 'bit/s']];
    const unitOf = max => Units.find(([size]) => max >= size) ?? Units[3];
    const rate = bits => { const [size, unit] = unitOf(bits); return `${(bits / size).toLocaleString(bastionLang.numbers, { maximumFractionDigits: size >= 1e6 ? 1 : 0 })} ${unit}`; };
    let data = null, asked = 0;
    async function traffic(quiet) {
        if (!chart || page.hidden) return;
        const mine = ++asked;
        try {
            const r = await fetch(`${base}&index=${$('[data-net-interface]').value}&hours=${$('[data-net-hours]').value}`, { cache: 'no-store' });
            if (!r.ok || r.redirected || mine !== asked) return;
            data = await r.json();
        } catch { return quiet === true ? false : undefined; }
        if (mine === asked && !(bastionFresh.same(chart, data.points) && quiet === true)) draw();
    }
    function draw() {
        const svg = chart.querySelector('svg'), tip = chart.querySelector('.chart-tip'), empty = $('[data-net-empty]'), points = data.points, long = data.to - data.from > 36 * 3600000;
        const time = t => new Date(t).toLocaleString(bastionLang.dates, long ? { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' } : { hour: '2-digit', minute: '2-digit' });
        const few = !points.length;
        chart.hidden = few; empty.hidden = !few;
        empty.textContent = 'Noch kein Verlauf. Er entsteht aus zwei aufeinanderfolgenden Abfragen.';
        $('[data-net-rows]').replaceChildren(...[...points].reverse().map(([t, i, o]) => { const tr = el('tr'); tr.append(el('td', 'nowrap', time(t)), el('td', null, rate(i)), el('td', null, rate(o))); return tr; }));
        $('[data-net-peak]').textContent = few ? '' : `Höchstwert: ↓ ${rate(Math.max(...points.map(p => p[1])))} · ↑ ${rate(Math.max(...points.map(p => p[2])))}`;
        if (few) return;
        const max = Math.max(1000, ...points.map(p => Math.max(p[1], p[2]))), [size, unit] = unitOf(max);
        const W = chart.clientWidth - 24, H = 220, L = 74, R = 12, T = 12, B = 26;
        // Runde Skala: 1, 2 oder 5 mal Zehnerpotenz, höchstens fünf Linien.
        const raw = max / size / 4, pow = 10 ** Math.floor(Math.log10(raw)), step = [1, 2, 5, 10].map(f => f * pow).find(s => s >= raw), top = Math.ceil(max / size / step) * step * size;
        const x = t => L + (W - L - R) * (t - data.from) / (data.to - data.from), y = v => T + (H - T - B) * (1 - v / top);
        svg.setAttribute('viewBox', `0 0 ${W} ${H}`); svg.style.height = H + 'px';
        svg.textContent = '';
        for (let v = 0; v <= top * 1.001; v += step * size) {
            svg.append(svgEl('line', { x1: L, x2: W - R, y1: y(v), y2: y(v), class: 'grid' }));
            const t = svgEl('text', { x: L - 8, y: y(v) + 4, class: 'axis', 'text-anchor': 'end' });
            t.textContent = `${(v / size).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 2 })} ${unit}`; svg.append(t);
        }
        const marks = W < 560 ? 3 : 6;
        for (let k = 0; k <= marks; k++) {
            const at = data.from + (data.to - data.from) * k / marks, t = svgEl('text', { x: x(at), y: H - 6, class: 'axis', 'text-anchor': k === 0 ? 'start' : k === marks ? 'end' : 'middle' });
            t.textContent = long ? new Date(at).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit' }) : time(at); svg.append(t);
        }
        // Fehlt eine Abfrage, bricht die Linie ab, statt eine Lücke zu überbrücken.
        const Series = [[1, 'net-in', 'Eingehend'], [2, 'net-out', 'Ausgehend']];
        const starts = points.map((p, i) => !i || p[0] - points[i - 1][0] > data.every * 2.5);
        for (const [n, cls] of Series) {
            svg.append(svgEl('path', { d: points.map((p, i) => `${starts[i] ? 'M' : 'L'}${x(p[0]).toFixed(1)},${y(p[n]).toFixed(1)}`).join(''), class: 'line ' + cls }));
            points.forEach((p, i) => { if (starts[i] && (i === points.length - 1 || starts[i + 1])) svg.append(svgEl('circle', { cx: x(p[0]), cy: y(p[n]), r: 4, class: 'dot ' + cls })); });
        }
        const cross = svgEl('line', { y1: T, y2: H - B, class: 'cross', visibility: 'hidden' }), dots = Series.map(([, cls]) => svgEl('circle', { r: 5, class: 'dot ' + cls, visibility: 'hidden' }));
        const hit = svgEl('rect', { x: L, y: 0, width: Math.max(1, W - L - R), height: H, fill: 'transparent' });
        svg.append(cross, ...dots, hit);
        hit.addEventListener('mousemove', e => {
            const r = svg.getBoundingClientRect(), at = data.from + ((e.clientX - r.left) - L) / (W - L - R) * (data.to - data.from);
            const p = points.reduce((a, b) => Math.abs(b[0] - at) < Math.abs(a[0] - at) ? b : a), xx = x(p[0]);
            for (const [k, v] of [['x1', xx], ['x2', xx], ['visibility', 'visible']]) cross.setAttribute(k, v);
            dots.forEach((dot, i) => { for (const [k, v] of [['cx', xx], ['cy', y(p[i + 1])], ['visibility', 'visible']]) dot.setAttribute(k, v); });
            tip.replaceChildren(el('div', 'chart-tip-head', `${time(p[0])} Uhr`), ...Series.map(([n, cls, label]) => { const row = el('div'); row.append(el('span', 'legend-dot ' + cls), ` ${label}: ${rate(p[n])}`); return row; }));
            tip.hidden = false;
            tip.style.left = (xx + 24 + tip.offsetWidth > W ? xx - tip.offsetWidth : xx + 24) + 'px'; tip.style.top = '16px';
        });
        hit.addEventListener('mouseleave', () => { tip.hidden = true; [cross, ...dots].forEach(s => s.setAttribute('visibility', 'hidden')); });
    }
    if (chart) {
        for (const s of ['[data-net-interface]', '[data-net-hours]']) $(s).addEventListener('change', traffic);
        let resize = 0;
        addEventListener('resize', () => { clearTimeout(resize); resize = setTimeout(() => { if (data) draw(); }, 150); });
        traffic();
        window.bastionTraffic = traffic;
        // Wer gerade einen Wert abliest, behält ihn vor Augen.
        bastionFresh.every(() => traffic(true), { seconds: 30, busy: () => chart.matches(':hover') });
    }
})();
