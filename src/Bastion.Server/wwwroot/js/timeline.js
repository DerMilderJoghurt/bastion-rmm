// Zoom für die Zeitleisten der Verfügbarkeit (ab 0.70.1): Mausrad zoomt an der Mausposition, Ziehen verschiebt, dazu Knöpfe und Tasten.
//   const line = bastionTimeline(host, { zone, change });  line.show({ from, to, segments })  line.focus(from, to)
// host enthält .timeline, .avail-axis und [data-tl-tools]. Zeiten in Millisekunden, segments = [{ from, to, cls, tip }].
(() => {
    'use strict';
    const Minute = 60000, Day = 1440 * Minute, MinSpan = 10 * Minute, Steps = [1, 2, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440, 2880, 7200];
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

    window.bastionTimeline = (host, { zone, whole }) => {
        const bar = host.querySelector('.timeline'), axis = host.querySelector('.avail-axis'), tools = host.querySelector('[data-tl-tools]');
        const track = el('div', 'tl-track'), mark = el('div', 'tl-mark'), range = el('span', 'tl-range');
        const format = options => { try { return new Intl.DateTimeFormat(bastionLang.dates, { ...options, timeZone: zone }); } catch { return new Intl.DateTimeFormat(bastionLang.dates, options); } };
        const clock = format({ hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }), date = format({ day: '2-digit', month: '2-digit' });
        const time = t => clock.format(t);
        /** Reicht die Leiste über mehr als einen Tag, gehört das Datum dazu. */
        const long = () => to - from > Day + 2 * 60 * Minute, moment = t => long() ? `${date.format(t)} ${time(t)}` : time(t);
        let from = 0, to = 1, a = 0, b = 1;
        const plain = [...axis.children];
        const zoomed = () => b - a < to - from - 1;

        const button = (text, label, click) => { const x = el('button', 'button ghost small tl-button', text); x.type = 'button'; x.setAttribute('aria-label', label); x.addEventListener('click', click); return x; };
        const out = button('−', 'Verkleinern', () => zoom(2)), into = button('+', 'Vergrößern', () => zoom(.5)), all = button(whole, whole + ' zeigen', () => view(from, to));
        tools.replaceChildren(range, out, into, all);
        bar.replaceChildren(track); mark.hidden = true;
        host.classList.add('tl');
        bar.tabIndex = 0; bar.setAttribute('role', 'group');
        bar.setAttribute('aria-label', 'Zeitleiste, mit Plus und Minus zoomen, mit den Pfeiltasten verschieben');

        /** Zeigt den Ausschnitt x bis y, nie mehr als das Ganze und nie weniger als MinSpan. false = nichts geändert. */
        function view(x, y) {
            const full = to - from, span = Math.min(full, Math.max(Math.min(MinSpan, full), y - x));
            x = Math.min(to - span, Math.max(from, (x + y - span) / 2));
            const same = Math.abs(x - a) < 1 && Math.abs(x + span - b) < 1;
            a = x; b = x + span;
            draw();
            return !same;
        }
        /** factor < 1 vergrößert. at = Zeitpunkt, der an seiner Stelle bleibt. */
        function zoom(factor, at = (a + b) / 2) {
            const span = Math.min(to - from, Math.max(MinSpan, (b - a) * factor)), part = (at - a) / (b - a);
            let x = at - part * span;
            x = Math.min(to - span, Math.max(from, x));
            return view(x, x + span);
        }
        function draw() {
            const span = b - a, on = zoomed();
            track.style.width = `${(to - from) / span * 100}%`;
            track.style.left = `${-(a - from) / span * 100}%`;
            host.classList.toggle('zoomed', on);
            out.disabled = all.disabled = !on; into.disabled = span <= MinSpan + 1;
            range.textContent = on ? `${moment(a)} bis ${moment(b)}` : '';
            if (!on) { axis.replaceChildren(...plain); return; }
            const step = Steps.find(s => span / Minute / s <= 7) || 7200, every = Math.min(step, 15) * Minute, ticks = [];
            for (let t = Math.ceil(a / every) * every, days = 0; t <= b; t += every) {
                const [h, m] = time(t).split(':').map(Number), at = h * 60 + m;
                if (step < 1440 ? at % step : at || days++ % (step / 1440)) continue;
                const left = (t - a) / span * 100, tick = el('span', 'tl-tick', long() && !at ? date.format(t) : time(t));
                tick.style.left = `${left}%`;
                // Am Rand bliebe die Uhrzeit sonst nicht ganz im Bild.
                if (left > 2.5 && left < 97.5) ticks.push(tick);
            }
            axis.replaceChildren(...ticks);
        }
        const at = x => { const r = bar.getBoundingClientRect(); return a + Math.min(1, Math.max(0, (x - r.left) / r.width)) * (b - a); };
        for (const part of [bar, axis]) window.bastionWheel(part, (e, unit) => {
            const sideways = e.shiftKey || Math.abs(e.deltaX) > Math.abs(e.deltaY), by = e.deltaY || e.deltaX;
            if (!sideways) zoom(Math.exp(Math.max(-1, Math.min(1, by * unit * .003))), at(e.clientX));
            else if (zoomed()) view(a + (e.deltaX || by) * unit / bar.clientWidth * (b - a), b + (e.deltaX || by) * unit / bar.clientWidth * (b - a));
        });
        host.addEventListener('pointerdown', e => {
            if (e.button || !zoomed() || !e.target.closest('.timeline, .avail-axis')) return;
            const x = e.clientX, from0 = a, span = b - a, width = bar.clientWidth;
            try { host.setPointerCapture(e.pointerId); } catch { }
            host.classList.add('moving');
            const move = m => view(from0 - (m.clientX - x) / width * span, from0 - (m.clientX - x) / width * span + span);
            const end = () => { host.removeEventListener('pointermove', move); for (const k of ['pointerup', 'pointercancel', 'lostpointercapture']) host.removeEventListener(k, end); host.classList.remove('moving'); };
            host.addEventListener('pointermove', move);
            for (const k of ['pointerup', 'pointercancel', 'lostpointercapture']) host.addEventListener(k, end);
        });
        bar.addEventListener('dblclick', e => zoom(.4, at(e.clientX)));
        bar.addEventListener('keydown', e => {
            const by = (b - a) / 5;
            const act = { '+': () => zoom(.5), '=': () => zoom(.5), '-': () => zoom(2), 0: () => view(from, to), ArrowLeft: () => zoomed() && (view(a - by, b - by), true), ArrowRight: () => zoomed() && (view(a + by, b + by), true) }[e.key];
            if (act && !e.ctrlKey && !e.metaKey && act() !== false) { e.preventDefault(); e.stopPropagation(); }
        });

        return {
            /** keep: neuer Stand für dieselbe Leiste, der gewählte Ausschnitt bleibt. */
            show(data, keep) {
                const part0 = keep && zoomed() ? [a, b] : null;
                ({ from, to } = data);
                const part = t => (t - from) / (to - from) * 100;
                if (!part0) mark.hidden = true;
                track.replaceChildren(...data.segments.map(s => {
                    const e = el('span', `seg ${s.cls}`);
                    e.style.left = `${part(s.from)}%`; e.style.width = `${part(s.to) - part(s.from)}%`; e.dataset.tip = s.tip;
                    return e;
                }), mark);
                a = from; b = to;
                if (part0) view(...part0); else draw();
            },
            covers: (x, y) => y > from && x < to,
            /** Zoomt auf einen Zeitraum und hebt ihn hervor. */
            focus(x, y) {
                x = Math.max(from, x); y = Math.min(to, y);
                mark.style.left = `${(x - from) / (to - from) * 100}%`; mark.style.width = `${(y - x) / (to - from) * 100}%`; mark.hidden = false;
                const room = Math.max(y - x, 10 * Minute);
                view(x - room, y + room);
            },
        };
    };
})();
