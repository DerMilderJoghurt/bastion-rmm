// Screenshot und Aufzeichnung der Shell (ab 0.113.0). Das Terminal besteht aus Text, deshalb zeichnet diese Datei es auf ein Bild. Alles Weitere macht remote-record.js, wie in der Fernwartung.
// Aufgezeichnet wird nur, was auf dem Bildschirm steht, nie die Tasten. Verdeckte Eingaben, etwa Kennwörter, sind also nicht dabei.
(() => {
    'use strict';
    const Steps = [0, 95, 135, 175, 215, 255], two = n => n.toString(16).padStart(2, '0'), rgb = n => '#' + n.toString(16).padStart(6, '0');
    /** @param o { root, term, theme, toast } */
    window.bastionShellRecord = ({ root, term, theme, toast }) => {
        const canvas = document.createElement('canvas'), g = canvas.getContext('2d', { alpha: false });
        const base = [theme.black, theme.red, theme.green, theme.yellow, theme.blue, theme.magenta, theme.cyan, theme.white, theme.brightBlack, theme.brightRed, theme.brightGreen, theme.brightYellow, theme.brightBlue, theme.brightMagenta, theme.brightCyan, theme.brightWhite];
        const palette = n => n < 16 ? base[n] : n < 232 ? (n -= 16, `#${two(Steps[Math.floor(n / 36)])}${two(Steps[Math.floor(n / 6) % 6])}${two(Steps[n % 6])}`) : `#${two(8 + (n - 232) * 10).repeat(3)}`;
        function paint() {
            const area = root.querySelector('.xterm-screen');
            if (!area?.clientWidth) return;
            const k = Math.max(1, window.devicePixelRatio || 1), cw = area.clientWidth / term.cols, ch = area.clientHeight / term.rows, w = Math.round(area.clientWidth * k), h = Math.round(area.clientHeight * k);
            if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }
            g.setTransform(k, 0, 0, k, 0, 0);
            g.fillStyle = theme.background; g.fillRect(0, 0, w, h);
            g.textBaseline = 'middle';
            const buffer = term.buffer.active, size = term.options.fontSize, family = term.options.fontFamily;
            for (let y = 0; y < term.rows; y++) {
                const line = buffer.getLine(buffer.viewportY + y);
                for (let x = 0; line && x < term.cols; x++) {
                    const c = line.getCell(x);
                    if (!c || !c.getWidth()) continue;
                    let ink = c.isFgRGB() ? rgb(c.getFgColor()) : c.isFgPalette() ? palette(c.getFgColor() + (c.isBold() && c.getFgColor() < 8 ? 8 : 0)) : theme.foreground, back = c.isBgRGB() ? rgb(c.getBgColor()) : c.isBgPalette() ? palette(c.getBgColor()) : null;
                    if (c.isInverse()) [ink, back] = [back ?? theme.background, ink];
                    const wide = cw * c.getWidth(), text = c.getChars();
                    if (back) { g.fillStyle = back; g.fillRect(x * cw, y * ch, wide + .5, ch + .5); }
                    if (c.isInvisible() || !text || text === ' ' && !c.isUnderline()) continue;
                    g.globalAlpha = c.isDim() ? .5 : 1; g.fillStyle = ink; g.font = `${c.isItalic() ? 'italic ' : ''}${c.isBold() ? 'bold ' : ''}${size}px ${family}`;
                    g.fillText(text, x * cw, (y + .5) * ch);
                    if (c.isUnderline()) g.fillRect(x * cw, (y + 1) * ch - 2, wide, 1);
                    g.globalAlpha = 1;
                }
            }
            if (buffer.viewportY === buffer.baseY) { g.fillStyle = theme.cursor; g.globalAlpha = .6; g.fillRect(buffer.cursorX * cw, buffer.cursorY * ch, cw, ch); g.globalAlpha = 1; }
        }

        // ---- Verlauf als Text ----
        const withText = root.querySelector('[data-record-text]');
        let from = null, started = null;
        const log = {
            begin() { started = new Date(); from = term.registerMarker(0); },
            /** Der sichtbare Text seit dem Anfang. Was schon aus dem Speicher des Terminals gefallen ist, fehlt. */
            end() {
                if (!withText?.checked || !started) return null;
                const buffer = term.buffer.normal, lines = [], lost = !from || from.isDisposed || from.line < 0;
                for (let i = lost ? 0 : from.line; i < buffer.length; i++) {
                    const line = buffer.getLine(i), text = line?.translateToString(true) ?? '';
                    if (line?.isWrapped && lines.length) lines[lines.length - 1] += text; else lines.push(text);
                }
                while (lines.length && !lines.at(-1).trim()) lines.pop();
                const head = [`${root.dataset.host}, ${started.toLocaleString(bastionLang.numbers)} – ${new Date().toLocaleString(bastionLang.numbers)}`, ...(lost ? [bastionSay('Der Anfang fehlt, das Terminal merkt sich nur die letzten 10.000 Zeilen.')] : []), ''];
                from?.dispose(); from = started = null;
                return [...head, ...lines, ''].join('\r\n');
            },
        };

        const Key = 'bastion-shell-record', prefs = { fps: 10, record: localStorage.getItem(Key) || 'normal' };
        async function tell(on) {
            const body = new FormData();
            body.append('__RequestVerificationToken', root.querySelector('input[name="__RequestVerificationToken"]').value);
            body.append('session', root.dataset.session); body.append('on', on);
            const ok = await fetch('?handler=Record', { method: 'POST', body, keepalive: true }).then(r => r.ok, () => false);
            if (on) recorder.state(ok);
        }
        // Vor dem ersten Foto und vor dem Start gibt es noch kein Bild.
        root.addEventListener('click', ev => { if (ev.target.closest('[data-remote-shot], [data-remote-record-start]')) paint(); }, true);
        const recorder = window.bastionRemoteRecord({ root, canvas, toast, tell, prefs, savePrefs: () => localStorage.setItem(Key, prefs.record), log });
        let wait = 0;
        term.onRender(() => { if (recorder.active() && !wait) wait = requestAnimationFrame(() => { wait = 0; paint(); recorder.drawn(); }); });
        return recorder;
    };
})();
