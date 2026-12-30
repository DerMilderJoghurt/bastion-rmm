// Bildschirmfoto und Aufnahme der Fernwartung. Beides entsteht im Browser des Technikers und bleibt auf seinem Computer, der Server bekommt nur den Eintrag im Protokoll.
(() => {
    const MaxW = 3840, MaxH = 2160;
    // H.264 in MP4 läuft überall. Kann der Browser es nicht aufnehmen (Firefox), wird es WebM.
    const Formats = [
        ['video/mp4;codecs=avc1.640033', 'mp4', 'H.264'], ['video/mp4;codecs=avc1.4d0033', 'mp4', 'H.264'], ['video/mp4;codecs=avc1', 'mp4', 'H.264'],
        ['video/webm;codecs=vp9', 'webm', 'VP9'], ['video/webm;codecs=vp8', 'webm', 'VP8'], ['video/webm', 'webm', 'WebM'],
    ];
    // Bit je Bildpunkt und Bild. Ein Desktop steht meistens still, deshalb reicht wenig.
    const Rates = { small: .03, normal: .07, high: .15 };
    const Folder = 'bastion-aufnahmen';

    const two = n => String(n).padStart(2, '0');
    const stamp = (d = new Date()) => `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())}_${two(d.getHours())}-${two(d.getMinutes())}-${two(d.getSeconds())}`;
    const fileName = (host, ending) => `${host.replace(/[^\p{L}\p{N}._-]+/gu, '-') || 'bastion'}_${stamp()}.${ending}`;
    const size = n => (n >= 1e9 ? [n / 1e9, 'GB', 2] : n >= 1e6 ? [n / 1e6, 'MB', 1] : [n / 1e3, 'KB', 0]);
    const sizeText = n => { const [v, unit, digits] = size(n); return `${v.toLocaleString(bastionLang.numbers, { minimumFractionDigits: digits, maximumFractionDigits: digits })} ${unit}`; };
    const span = ms => { const s = Math.floor(ms / 1000); return (s >= 3600 ? `${Math.floor(s / 3600)}:` : '') + `${two(Math.floor(s / 60) % 60)}:${two(s % 60)}`; };

    function download(blob, name) {
        const a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = name;
        a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 600000);
    }

    // ---- Wohin die Aufnahme beim Schreiben geht ----
    /** Reste früherer Aufnahmen aus dem Zwischenspeicher des Browsers löschen, sobald sie sicher heruntergeladen sind. */
    async function tidy() {
        try {
            const dir = await (await navigator.storage.getDirectory()).getDirectoryHandle(Folder);
            for await (const [name, handle] of dir.entries())
                if (Date.now() - (await handle.getFile()).lastModified > 86400000) await dir.removeEntry(name);
        } catch { }
    }
    /** Chrome und Edge schreiben gleich in die gewählte Datei, Firefox und neuere Safari in den Zwischenspeicher auf der Platte. Nur sonst bleibt alles im Arbeitsspeicher. */
    async function target(name, ending) {
        if (window.showSaveFilePicker) {
            try {
                const file = await showSaveFilePicker({ suggestedName: name, types: [{ accept: { [`video/${ending}`]: [`.${ending}`] } }] });
                const out = await file.createWritable();
                return { write: b => out.write(b), done: () => out.close(), drop: () => out.abort() };
            } catch (err) {
                if (err.name === 'AbortError') return null;
                console.warn('Datei lässt sich nicht direkt schreiben', err);
            }
        }
        try {
            const dir = await (await navigator.storage.getDirectory()).getDirectoryHandle(Folder, { create: true });
            const file = await dir.getFileHandle(name, { create: true }), out = await file.createWritable();
            return { write: b => out.write(b), async done() { await out.close(); download(await file.getFile(), name); }, async drop() { await out.abort(); await dir.removeEntry(name); } };
        } catch { }
        const parts = [];
        return { memory: true, write: async b => { parts.push(b); }, done: async () => download(new Blob(parts, { type: `video/${ending}` }), name), drop: async () => { parts.length = 0; } };
    }

    /**
     * @param root Bereich der Fernwartung
     * @param canvas Bild des Geräts
     * @param tell schickt dem Gerät „nimmt auf“ (true) oder „fertig“ (false)
     * @param log Verlauf als Text (nur Shell): begin() beim Start, end() liefert ihn, null = keiner
     */
    window.bastionRemoteRecord = ({ root, canvas, toast, tell, prefs, savePrefs, log = null }) => {
        const $ = sel => root.querySelector(sel);
        const host = root.dataset.host, broken = new Set();

        // ---- Bildschirmfoto ----
        async function logged(file) {
            const body = new FormData();
            body.append('__RequestVerificationToken', $('input[name="__RequestVerificationToken"]').value);
            body.append('session', root.dataset.session);
            body.append('file', file);
            const r = await fetch('?handler=Screenshot', { method: 'POST', body });
            if (!r.ok) throw new Error('Protokoll');
        }
        const picture = () => new Promise((resolve, reject) => canvas.toBlob(b => b ? resolve(b) : reject(new Error('leer')), 'image/png'));
        async function shoot(file) {
            if (!canvas.width) { toast('Es ist noch kein Bild da.'); return; }
            const image = picture(), log = logged(file), ready = Promise.all([image, log]).then(([b]) => b);
            try {
                if (file) { download(await ready, fileName(host, 'png')); toast('Bildschirmfoto gespeichert'); return; }
                // Die Zwischenablage will den Klick sehen, deshalb bekommt sie das Bild als Versprechen.
                await navigator.clipboard.write([new ClipboardItem({ 'image/png': ready })]);
                toast('Bildschirmfoto liegt in deiner Zwischenablage');
            } catch (err) {
                console.warn('Bildschirmfoto fehlgeschlagen', err);
                toast(file ? 'Das Bildschirmfoto hat nicht geklappt.' : 'Der Browser hat die Zwischenablage nicht hergegeben. Speichere das Foto als Datei.', 5000);
            }
        }
        root.querySelectorAll('[data-remote-shot]').forEach(b => b.addEventListener('click', () => {
            b.closest('details')?.removeAttribute('open');
            shoot(b.dataset.remoteShot === 'file');
        }));

        // ---- Aufnahme ----
        const menu = $('[data-remote-record-menu]'), stopButton = $('[data-remote-record-stop]');
        if (!menu) return { drawn() { }, state() { }, stop: async () => { }, active: () => false };
        const quality = $('[data-record-quality]');
        quality.value = prefs.record;
        quality.addEventListener('change', () => { prefs.record = quality.value; savePrefs(); });
        let now = null, answer = null;

        const format = () => typeof MediaRecorder !== 'undefined' && Formats.find(([type]) => !broken.has(type) && MediaRecorder.isTypeSupported(type));
        const found = format();
        $('[data-record-format]').textContent = !found ? 'Dieser Browser kann nicht aufnehmen.'
            : found[1] === 'mp4' ? `Dieser Browser speichert MP4 (${found[2]}).` : `Dieser Browser speichert WebM (${found[2]}). MP4 können Chrome, Edge und Safari.`;
        $('[data-remote-record-start]').disabled = !found;

        function draw() {
            const r = now, w = canvas.width, h = canvas.height;
            if (!r || !w || !h) return;
            // Die Größe der Aufnahme steht fest. Ein anderer Monitor oder eine andere Auflösung wird eingepasst.
            const k = Math.min(r.w / w, r.h / h), dw = Math.round(w * k), dh = Math.round(h * k), x = (r.w - dw) >> 1, y = (r.h - dh) >> 1;
            if (r.fit !== `${w}x${h}`) { r.fit = `${w}x${h}`; r.ctx.fillStyle = '#000'; r.ctx.fillRect(0, 0, r.w, r.h); }
            r.ctx.drawImage(canvas, x, y, dw, dh);
            r.drawnAt = performance.now();
        }

        async function start() {
            if (now || answer) return;
            if (!canvas.width) { toast('Es ist noch kein Bild da.'); return; }
            const [type, ending] = format();
            // Zuerst die Datei wählen, das erlaubt der Browser nur direkt nach dem Klick.
            const out = await target(fileName(host, ending), ending);
            if (!out) return;
            menu.removeAttribute('open');
            // Erst wenn der Hinweis am Gerät steht, geht es los.
            const shown = await new Promise(resolve => { answer = resolve; setTimeout(() => resolve(false), 10000); tell(true); });
            answer = null;
            if (!shown) { tell(false); await out.drop().catch(() => { }); toast('Das Gerät hat die Aufnahme nicht bestätigt, es wird nichts aufgenommen.', 6000); return; }
            const k = Math.min(1, MaxW / canvas.width, MaxH / canvas.height), even = n => Math.max(2, Math.round(n * k / 2) * 2);
            const own = document.createElement('canvas');
            own.width = even(canvas.width);
            own.height = even(canvas.height);
            const fps = Math.min(30, Number(prefs.fps) || 20), bits = Math.min(40e6, Math.max(4e5, own.width * own.height * fps * (Rates[prefs.record] ?? Rates.normal)));
            now = { w: own.width, h: own.height, ctx: own.getContext('2d', { alpha: false }), out, type, bytes: 0, from: Date.now(), writing: Promise.resolve(), failed: '' };
            const r = now;
            draw();
            try {
                r.stream = own.captureStream(fps);
                r.recorder = new MediaRecorder(r.stream, { mimeType: type, videoBitsPerSecond: Math.round(bits) });
                r.ended = new Promise(resolve => { r.recorder.onstop = resolve; });
                r.recorder.onerror = ev => { r.failed ||= 'Der Browser konnte das Bild nicht aufnehmen.'; if (!r.bytes) broken.add(type); console.warn('Aufnahme', ev.error); finish(); };
                r.recorder.ondataavailable = ev => {
                    if (!ev.data.size) return;
                    r.bytes += ev.data.size;
                    r.writing = r.writing.then(() => out.write(ev.data)).catch(err => {
                        console.warn('Aufnahme schreiben', err);
                        if (!r.failed) { r.failed = 'Die Aufnahme ließ sich nicht weiter speichern, zum Beispiel weil kein Platz mehr ist.'; finish(); }
                    });
                };
                r.recorder.start(2000);
            } catch (err) {
                console.warn('Aufnahme', err);
                broken.add(type);
                now = null;
                tell(false);
                await out.drop().catch(() => { });
                toast('Der Browser konnte die Aufnahme nicht starten. Versuch es noch einmal, dann nimmt er ein anderes Format.', 6000);
                return;
            }
            // Steht das Bild still, kommt nichts vom Gerät. Einmal je Sekunde neu zeichnen, damit die Länge stimmt.
            r.timer = setInterval(() => { if (performance.now() - r.drawnAt > 900) draw(); show(); }, 1000);
            log?.begin();
            r.name = fileName(host, 'txt');
            menu.hidden = true;
            stopButton.hidden = false;
            show();
            toast(out.memory ? 'Aufnahme läuft. Dieser Browser hält sie bis zum Ende im Arbeitsspeicher, nimm deshalb nicht zu lange auf.' : 'Aufnahme läuft. Lass dieses Fenster dabei sichtbar.', 5000);
        }
        function show() {
            if (now) stopButton.querySelector('span').textContent = `${span(Date.now() - now.from)} · ${sizeText(now.bytes)}`;
        }

        let finishing = null;
        function finish() {
            if (!now) return finishing ?? Promise.resolve();
            const r = now;
            draw();
            now = null;
            clearInterval(r.timer);
            menu.hidden = false;
            stopButton.hidden = true;
            const text = log?.end();
            return finishing = (async () => {
                if (r.recorder.state !== 'inactive') { r.recorder.stop(); await r.ended; }
                r.stream.getTracks().forEach(t => t.stop());
                tell(false);
                await r.writing;
                try {
                    if (!r.bytes) { await r.out.drop(); toast(r.failed || 'Die Aufnahme war zu kurz, es wurde nichts gespeichert.', 6000); return; }
                    await r.out.done();
                    if (text) download(new Blob(['\ufeff', text], { type: 'text/plain' }), r.name);
                    toast(r.failed ? `${r.failed} Gespeichert ist die Aufnahme bis dahin.` : `Aufnahme gespeichert (${span(Date.now() - r.from)}, ${sizeText(r.bytes)})`, 6000);
                } catch (err) {
                    console.warn('Aufnahme abschließen', err);
                    toast('Die Aufnahme ließ sich nicht speichern.', 6000);
                }
            })().finally(() => { finishing = null; });
        }

        $('[data-remote-record-start]').addEventListener('click', start);
        stopButton.addEventListener('click', finish);
        window.addEventListener('beforeunload', ev => { if (now || finishing) ev.preventDefault(); });
        document.addEventListener('visibilitychange', () => {
            if (!now) return;
            if (document.hidden) now.hidden = true;
            else if (now.hidden) { now.hidden = false; draw(); toast('Solange das Fenster verdeckt war, kann das Bild in der Aufnahme stehen geblieben sein.', 6000); }
        });
        tidy();
        return {
            /** Es gibt ein neues Bild vom Gerät. */
            drawn() { if (now) draw(); },
            /** Antwort des Geräts: Der Hinweis steht oder ist weg. */
            state(on) { answer?.(on); },
            stop: finish,
            active: () => !!(now || finishing),
        };
    };
})();
