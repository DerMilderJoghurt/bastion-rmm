// Bastion RMM – Übertragungen im Dateibrowser und in der Fernwartung (ab 0.80.0): einzelne Dateien und ganze Ordner hochladen,
// herunterladen, alles davon abbrechen. Protokoll: Bastion.Shared/Contracts/RemoteChannelProtocol.cs (RemoteFilesProtocol).
(() => {
    'use strict';
    const T = { Request: 0x40, UploadChunk: 0x41, Cancel: 0x42, Response: 0x50, DownloadChunk: 0x51 };
    const Chunk = 256 * 1024, Batch = 60 * 1024;
    // Mehrere Dateien eines Ordners gleichzeitig, sonst kostet jede kleine Datei einmal den Weg hin und zurück.
    const Parallel = 4;
    // Ab so vielen einzelnen Dateien gibt es eine Zeile für alle statt je einer.
    const Lines = 50;
    const enc = new TextEncoder(), dec = new TextDecoder();
    const stopped = () => new DOMException('Abgebrochen', 'AbortError');
    const aborted = e => e?.name === 'AbortError';
    const count = n => n.toLocaleString(bastionLang.numbers);
    const files = n => n === 1 ? '1 Datei' : `${count(n)} Dateien`;
    const X = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg>';

    /** Anfragen an den Agent. handlers.signal bricht ab: Der Agent hört auf und räumt eine halbe Datei weg. */
    function channel(socket) {
        const pending = new Map();
        let nextId = 1;
        const live = () => socket()?.readyState === WebSocket.OPEN;
        const send = buf => { if (live()) socket().send(buf); };
        function cancel(id) {
            const stop = new Uint8Array(5);
            stop[0] = T.Cancel;
            new DataView(stop.buffer).setUint32(1, id, true);
            send(stop);
        }
        function start(op, fields = {}, handlers = {}) {
            const id = nextId++, signal = handlers.signal;
            const done = new Promise((resolve, reject) => {
                if (signal?.aborted) { reject(stopped()); return; }
                if (!live()) { reject(new Error('Nicht verbunden.')); return; }
                const json = enc.encode(JSON.stringify({ id, op, ...fields })), buf = new Uint8Array(1 + json.length);
                buf[0] = T.Request; buf.set(json, 1);
                const stop = () => { if (pending.delete(id)) { cancel(id); reject(stopped()); } };
                pending.set(id, { ...handlers, resolve, reject, off: () => signal?.removeEventListener('abort', stop) });
                signal?.addEventListener('abort', stop);
                send(buf);
            }).finally(() => { pending.get(id)?.off(); pending.delete(id); });
            return { id, done };
        }
        return {
            start, cancel, send, live,
            request: (op, fields, handlers) => start(op, fields, handlers).done,
            buffered: () => socket()?.bufferedAmount ?? 0,
            receive(ev) {
                const data = new Uint8Array(ev.data);
                if (!data.length) return;
                if (data[0] === T.Response) {
                    const r = JSON.parse(dec.decode(data.subarray(1))), p = pending.get(r.id);
                    if (!p) return;
                    if (!r.ok) p.reject(new Error(bastionSay(r.error) || 'Fehler'));
                    else if (r.done === false) p.onStart?.(r);
                    else p.resolve(r);
                } else if (data[0] === T.DownloadChunk) {
                    pending.get(new DataView(data.buffer, data.byteOffset + 1, 4).getUint32(0, true))?.onChunk?.(data.subarray(5));
                }
            },
            drop(text) { for (const p of [...pending.values()]) p.reject(new Error(text)); pending.clear(); },
        };
    }

    // ---- Was der Benutzer ausgewählt oder abgelegt hat ----
    // Ein Fund ist { files: [{ file, sub }], dirs: [] }, sub und dirs sind Pfade ab dem Zielordner mit „/“, sub ist bei einzelnen Dateien leer.
    const found = () => ({ files: [], dirs: [] });
    async function walk(entry, sub, out, tick) {
        if (entry.isFile) {
            const file = await new Promise((ok, no) => entry.file(ok, no)).catch(() => null);
            if (file) out.files.push({ file, sub }); else out.lost = (out.lost || 0) + 1;
            tick?.(out);
            return;
        }
        const path = sub ? `${sub}/${entry.name}` : entry.name, reader = entry.createReader();
        out.dirs.push(path);
        // readEntries liefert höchstens 100 auf einmal, leer heißt fertig.
        for (;;) {
            const part = await new Promise((ok, no) => reader.readEntries(ok, no)).catch(() => []);
            if (!part.length) break;
            for (const e of part) await walk(e, path, out, tick);
        }
    }
    /** Abgelegte oder eingefügte Dateien und Ordner, auch leere. Muss direkt im Ereignis aufgerufen werden. */
    function dropped(data, tick) {
        const entries = [...(data.items || [])].filter(i => i.kind === 'file').map(i => ({ entry: i.webkitGetAsEntry?.(), file: i.getAsFile() }));
        const plain = [...data.files];
        return (async () => {
            const out = found();
            if (!entries.some(e => e.entry)) { out.files = plain.map(file => ({ file, sub: '' })); return out; }
            for (const e of entries) {
                if (e.entry?.isDirectory) await walk(e.entry, '', out, tick);
                else if (e.file) out.files.push({ file: e.file, sub: '' });
            }
            return out;
        })();
    }
    /** Aus <input type="file">, mit webkitdirectory samt Unterordnern. Leere Unterordner nennt der Browser dort nicht. */
    function picked(list) {
        const out = found();
        for (const file of list) out.files.push({ file, sub: file.webkitRelativePath?.includes('/') ? file.webkitRelativePath.split('/').slice(0, -1).join('/') : '' });
        return out;
    }
    const loose = list => ({ files: [...list].map(file => ({ file, sub: '' })), dirs: [] });
    // Dieselbe Regel wie RemoteFilesProtocol.IsInside. Der Server verwirft alles andere.
    const inside = p => p.length <= 4096 && p.split('/').length <= 100
        && p.split('/').every(n => n.trim() && n.trim().length <= 255 && n.trim() !== '.' && n.trim() !== '..' && !/[\\\p{Cc}]/u.test(n));
    const relative = f => f.sub ? `${f.sub}/${f.file.name}` : f.file.name;
    function parents(pick) {
        const all = new Set();
        for (const p of [...pick.dirs, ...pick.files.map(f => f.sub)]) for (let q = p; q; q = q.includes('/') ? q.slice(0, q.lastIndexOf('/')) : '') { if (all.has(q)) break; all.add(q); }
        return [...all].sort((a, b) => a.split('/').length - b.split('/').length || a.localeCompare(b));
    }
    function* batches(list) {
        let part = [], size = 0;
        for (const item of list) {
            const n = enc.encode(JSON.stringify(item)).length + 1;
            if (part.length && size + n > Batch) { yield part; part = []; size = 0; }
            part.push(item); size += n;
        }
        if (part.length) yield part;
    }

    /**
     * @param box Kasten für die Zeilen.
     * @param link Ergebnis von channel().
     * @param opts.folders Kennt der Agent ganze Ordner? opts.size Größe als Text.
     */
    function transfers(box, link, opts) {
        const rows = new Set();
        const head = document.createElement('div');
        head.className = 'transfers-head'; head.hidden = true;
        const title = document.createElement('strong'), all = document.createElement('button');
        all.type = 'button'; all.className = 'link-button danger'; all.textContent = 'Alle abbrechen';
        all.addEventListener('click', () => { for (const r of [...rows]) r.stop(); });
        head.append(title, all);
        box.prepend(head);
        const live = () => [...rows].filter(r => r.running);
        function paint() {
            const n = live().filter(r => r.canStop).length;
            head.hidden = n < 2;
            title.textContent = `${count(n)} Übertragungen`;
            box.hidden = !rows.size;
        }

        /** Eine Zeile. stop = Funktion hinter „Abbrechen“, ohne sie lässt sich die Zeile nicht abbrechen. */
        function row(label, { busy, stop, wait } = {}) {
            const el = document.createElement('div');
            el.className = 'transfer';
            el.innerHTML = '<span class="t-name"></span><span class="meter small"><span></span></span><span class="t-state muted"></span><span class="t-stop"></span>';
            el.querySelector('.t-name').textContent = label;
            el.querySelector('.t-name').title = label;
            const bar = el.querySelector('.meter > span'), st = el.querySelector('.t-state');
            const self = { running: true, canStop: !!stop, stop() { if (self.running && stop) { button.disabled = true; stop(); } } };
            const button = document.createElement('button');
            button.type = 'button'; button.className = 'link-button danger'; button.textContent = 'Abbrechen';
            button.addEventListener('click', () => { if (self.running) self.stop(); else gone(); });
            if (stop) el.querySelector('.t-stop').append(button);
            const pulse = on => { bar.classList.toggle('busy', on); if (on) bar.style.width = '35%'; };
            if (busy) { pulse(true); st.textContent = 'läuft …'; }
            if (wait) { st.textContent = 'wartet'; bar.style.width = '0'; }
            let timer = 0;
            const gone = () => { clearTimeout(timer); el.remove(); rows.delete(self); paint(); };
            rows.add(self);
            head.after(el);
            paint();
            return Object.assign(self, {
                el,
                progress(done, total, text) {
                    if (total > 0) { pulse(false); bar.style.width = `${Math.min(100, 100 * done / total)}%`; } else pulse(true);
                    st.textContent = text ?? (total > 0 ? `${opts.size(done)} / ${opts.size(total)}` : `${opts.size(done)} …`);
                },
                state(text) { st.textContent = text; },
                /** ok: true fertig, false Fehler, null abgebrochen. keep = bleibt stehen, bis man sie schließt. */
                finish(text, ok = true, keep = false) {
                    self.running = false;
                    bar.className = ok ? '' : ok === null ? 'off' : 'bad'; bar.style.width = '100%';
                    st.textContent = text; st.title = text;
                    if (keep || !ok) {
                        button.className = 'icon-button'; button.innerHTML = X; button.dataset.tip = 'Schließen'; button.setAttribute('aria-label', 'Schließen'); button.disabled = false;
                        el.querySelector('.t-stop').append(button);
                    } else button.remove();
                    if (!keep) timer = setTimeout(gone, ok ? 8000 : 20000);
                    paint();
                },
                fail(e) { if (aborted(e)) self.finish('Abgebrochen', null); else self.finish(e.message, false); },
                note(node) { el.classList.add('with-note'); el.append(node); },
            });
        }

        // ---- Herunterladen ----
        function save(parts, name) {
            const url = URL.createObjectURL(new Blob(parts));
            const a = Object.assign(document.createElement('a'), { href: url, download: name });
            document.body.append(a); a.click(); a.remove();
            setTimeout(() => URL.revokeObjectURL(url), 60000);
        }
        async function download(op, fields, name, size = -1) {
            const stop = new AbortController(), t = row(`↓ ${name}`, { stop: () => stop.abort(), busy: true });
            let parts = [], got = 0, total = size;
            try {
                const r = await link.request(op, fields, {
                    signal: stop.signal,
                    onStart: s => { total = s.size; t.progress(0, total); },
                    onChunk: c => { parts.push(c.slice()); got += c.length; t.progress(got, total); },
                });
                save(parts, name);
                t.finish(r.error ? `fertig (${bastionSay(r.error)})` : `fertig, ${opts.size(got)}`);
            } catch (e) { t.fail(e); } finally { parts = null; }
        }

        // ---- Hochladen ----
        /** Schickt eine Datei. progress bekommt die Zahl der geschickten Bytes. */
        async function send(f, dir, overwrite, signal, progress) {
            const file = f.file, begun = Promise.withResolvers();
            const fields = { path: dir, name: file.name, size: file.size, overwrite };
            if (f.sub) fields.sub = f.sub;
            const { id, done } = link.start('upload', fields, { signal, onStart: () => begun.resolve() });
            let over = false;
            done.catch(() => { }).finally(() => { over = true; });
            // Kleine Dateien gehen gleich mit, sonst erst die Antwort abwarten, bevor viele Daten fließen.
            if (file.size > Chunk) await Promise.race([begun.promise, done]);
            for (let off = 0; off < file.size && !over; off += Chunk) {
                while (link.buffered() > 8 * Chunk && !over) await new Promise(r => setTimeout(r, 20));
                let data;
                try { data = new Uint8Array(await file.slice(off, off + Chunk).arrayBuffer()); }
                catch { link.cancel(id); throw new Error('Die Datei ließ sich nicht lesen.'); }
                if (over) break;
                const buf = new Uint8Array(5 + data.length);
                buf[0] = T.UploadChunk;
                new DataView(buf.buffer).setUint32(1, id, true);
                buf.set(data, 5);
                link.send(buf);
                progress?.(off + data.length);
            }
            await done;
        }

        /** Welche Dateien gibt es schon? Ergebnis: Pfade ab dem Zielordner, null = der Benutzer hat abgebrochen. */
        async function conflicts(pick, dirs, dir, known, signal) {
            const names = pick.files.map(relative).filter(inside), hit = new Set();
            if (!opts.folders) { for (const n of names) if (known?.(n)) hit.add(n); return hit; }
            const ask = async fields => {
                for (const e of (await link.request('uploadcheck', { path: dir, ...fields }, { signal })).entries || []) if (!e.dir) hit.add(e.name);
            };
            for (const part of batches(dirs)) await ask({ folders: part });
            for (const part of batches(names)) await ask({ paths: part });
            return hit;
        }
        /** Eine Frage für alle Dateien, die es schon gibt: 'over', 'skip' oder null = gar nichts hochladen. */
        async function question(hit, total, dir) {
            if (!hit.size) return 'over';
            const list = [...hit].sort((a, b) => a.localeCompare(b, bastionLang.numbers, { numeric: true }));
            if (total === 1) return await bastionConfirm(`„${list[0]}“ gibt es in ${dir} schon. Überschreiben?`) ? 'over' : null;
            return bastionChoose(hit.size === 1 ? `Eine der ${count(total)} Dateien gibt es in ${dir} schon.` : `${count(hit.size)} der ${count(total)} Dateien gibt es in ${dir} schon.`, {
                title: hit.size === 1 ? 'Vorhandene Datei überschreiben?' : 'Vorhandene Dateien überschreiben?', danger: false, value: 'skip', ok: 'Hochladen',
                items: list.length > 200 ? [...list.slice(0, 200), `und ${count(list.length - 200)} weitere`] : list,
                choices: [
                    { value: 'skip', label: 'Überspringen', hint: 'Die vorhandenen bleiben, wie sie sind. Alles andere kommt dazu.' },
                    { value: 'over', label: 'Überschreiben', hint: 'Die Dateien auf dem Gerät werden ersetzt.', danger: true },
                ],
            });
        }

        /**
         * Lädt einen Fund hoch.
         * @param o.dir Zielordner. o.known(name): gibt es die Datei schon (nur für Agents, die nicht selbst nachsehen)?
         * @returns { done, failed } oder null, wenn nichts begonnen hat.
         */
        async function upload(pick, o) {
            const dirs = parents(pick), dir = o.dir;
            if (!pick.files.length && !dirs.length) return null;
            if (dirs.length && !opts.folders) throw new Error(opts.foldersHint);
            const tops = [...new Set(dirs.map(d => d.split('/')[0]))];
            const bulk = dirs.length > 0 || pick.files.length > Lines;
            const label = tops.length === 1 && !pick.files.some(f => !f.sub) ? `↑ Ordner „${tops[0]}“`
                : tops.length ? `↑ ${count(tops.length)} Ordner${pick.files.some(f => !f.sub) ? ' und einzelne Dateien' : ''}` : `↑ ${files(pick.files.length)}`;
            const stop = new AbortController();
            let t = bulk || opts.folders ? row(bulk ? label : `↑ ${pick.files.length === 1 ? pick.files[0].file.name : files(pick.files.length)}`, { stop: () => stop.abort(), busy: true }) : null;
            t?.state('wird vorbereitet …');
            let hit, answer;
            try {
                const bad = dirs.find(d => !inside(d));
                if (bad) throw new Error(`Den Ordner „${bad}“ kann es auf dem Gerät so nicht geben.`);
                hit = await conflicts(pick, dirs, dir, o.known, stop.signal);
                t?.state('wartet auf deine Antwort');
                answer = await question(hit, pick.files.length, dir);
                if (stop.signal.aborted || answer === null) throw stopped();
            } catch (e) { if (t) t.fail(e); else if (!aborted(e)) throw e; return null; }
            const jobs = answer === 'skip' ? pick.files.filter(f => !hit.has(relative(f))) : pick.files, skipped = pick.files.length - jobs.length;
            if (!bulk) {
                if (t) { t.running = false; t.el.remove(); rows.delete(t); paint(); }
                return each(jobs, dir, hit);
            }

            const total = jobs.reduce((n, f) => n + f.file.size, 0), sent = new Map(), failed = [];
            let done = 0, bytes = 0;
            const show = () => t.progress(bytes + done, total + jobs.length, `${count(done)} von ${files(jobs.length)}`);
            try {
                for (const part of batches(dirs)) await link.request('mkdirs', { path: dir, folders: part }, { signal: stop.signal });
                show();
                let next = 0;
                await Promise.all(Array.from({ length: Parallel }, async () => {
                    while (next < jobs.length && !stop.signal.aborted) {
                        const f = jobs[next++];
                        try {
                            if (!inside(relative(f))) throw new Error('Ungültiger Name.');
                            await send(f, dir, hit.has(relative(f)), stop.signal, n => { bytes += n - (sent.get(f) || 0); sent.set(f, n); show(); });
                            done++;
                        } catch (e) {
                            if (stop.signal.aborted) return;
                            if (!link.live()) throw e;
                            failed.push(`${relative(f)}: ${e.message}`);
                        }
                        show();
                    }
                }));
                if (stop.signal.aborted) throw stopped();
                const lost = failed.length + (pick.lost || 0), rest = skipped ? `, ${count(skipped)} übersprungen` : '';
                if (lost) t.finish(`${count(done)} von ${files(jobs.length + (pick.lost || 0))} hochgeladen${rest}`, false, true);
                else t.finish(jobs.length ? `${files(done)} hochgeladen${rest}` : skipped ? 'Alles übersprungen' : 'Ordner angelegt');
                if (failed.length) t.note(errors(failed));
            } catch (e) {
                if (aborted(e)) t.finish(done ? `Abgebrochen, ${count(done)} von ${files(jobs.length)} sind schon auf dem Gerät` : 'Abgebrochen', null);
                else t.finish(e.message, false, true);
            }
            return { done, failed: failed.length };
        }
        function errors(list) {
            const d = document.createElement('details'), s = document.createElement('summary'), ul = document.createElement('ul');
            s.textContent = list.length === 1 ? '1 Datei nicht hochgeladen' : `${count(list.length)} Dateien nicht hochgeladen`;
            for (const text of list.slice(0, 200)) { const li = document.createElement('li'); li.textContent = text; ul.append(li); }
            d.className = 't-errors'; d.append(s, ul);
            return d;
        }
        // Einzelne Dateien nacheinander, jede mit eigener Zeile.
        async function each(jobs, dir, hit) {
            const list = jobs.map(f => { const stop = new AbortController(); return { f, stop, t: null }; });
            for (const j of [...list].reverse()) j.t = row(`↑ ${j.f.file.name}`, { wait: true, stop: () => { j.stop.abort(); if (!j.begun) j.t.finish('Abgebrochen', null); } });
            let done = 0, failed = 0;
            for (const j of list) {
                if (j.stop.signal.aborted) continue;
                j.begun = true;
                try {
                    if (!inside(j.f.file.name)) throw new Error('Ungültiger Name.');
                    j.t.progress(0, j.f.file.size || 1);
                    await send(j.f, dir, hit.has(j.f.file.name), j.stop.signal, n => j.t.progress(n, j.f.file.size));
                    done++;
                    j.t.finish('fertig');
                } catch (e) { if (!aborted(e)) failed++; j.t.fail(e); }
            }
            return { done, failed };
        }
        return { row, download, upload, running: () => live().length > 0 };
    }

    window.bastionFiles = { channel, transfers, dropped, picked, loose, aborted, files };
})();
