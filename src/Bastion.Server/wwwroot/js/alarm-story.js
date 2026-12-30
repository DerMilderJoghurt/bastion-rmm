// „Was war kurz vorher?“ und Lösungen zu Alarmen (ab 0.114.0). Teilen sich Alarme, Cockpit, die Checks am Gerät und Jobs. target = { check, device, kind: 'job' oder leer, name }.
//   bastionAlarm.story(target, fertig)          Fenster mit Lösungen und allem, was vorher war
//   bastionAlarm.box(target)                    dasselbe als Karte in einer Einzelansicht, liefert { el, load }
//   bastionAlarm.finish(targets, { … }, fertig) Fenster „Alarm erledigen“
(() => {
    'use strict';
    const { el, icon, button, iconButton, call, input, field, check } = window.bastionDom;
    const Path = {
        update: 'M12 4v11M7 11l5 5 5-5M5 20h14', software: 'M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z', restart: 'M20 12a8 8 0 1 1-2.300-5.700M20 4v5h-5', offline: 'M4 4l16 16M8.500 8.700A8 8 0 0 0 5 11M12 6a12 12 0 0 1 9 4M12 18h.01',
        job: 'M13 2L4 14h7l-1 8 9-12h-7z', alarm: 'M10 20a2.200 2.200 0 0 0 4 0M6 16V11a6 6 0 0 1 12 0v5l1.500 2h-15z', change: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', action: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0',
        bulb: 'M9 18h6M10 21h4M12 3a6 6 0 0 0-4 10.500c.700.700 1 1.500 1 2.500h6c0-1 .300-1.800 1-2.500A6 6 0 0 0 12 3z', edit: 'M4 20h4L19 9l-4-4L4 16zM13 7l4 4', bin: 'M5 7h14M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3', past: 'M12 21a9 9 0 1 0-8.500-6M3 20v-5h5M12 8v5l3 2',
    };
    const Kinds = { update: 'Updates', software: 'Programme', restart: 'Neustarts', offline: 'Verbindung', job: 'Jobs', alarm: 'Alarme', change: 'Änderungen', action: 'Aktionen' }, Store = 'bastion.alarm.hours', Few = 12;
    const raw = (tag, cls, text) => { const e = el(tag, cls, text); e.translate = false; return e; };
    const when = at => new Date(at).toLocaleString(bastionLang.dates, { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
    const day = at => new Date(at).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' });
    const may = what => window.bastionMay('checks.edit.' + what), pair = t => `${t.check}:${t.device}`;
    const get = async values => { try { return await call('/alarms?' + new URLSearchParams(values)); } catch (e) { return { ok: false, message: e.message }; } };
    const post = async (page, handler, values) => { try { return await call(`${page}?handler=${handler}`, values); } catch (e) { return { ok: false, message: e.message }; } };
    const say = r => { if (r.message) window.bastionToast(r.message, r.ok ? 'ok' : 'error'); return r.ok; };
    const hours = () => { try { return +localStorage.getItem(Store) || 24; } catch { return 24; } };
    /** „2 h vorher“ */
    function before(at, alarm) {
        const min = Math.round((new Date(alarm) - new Date(at)) / 60000);
        return min < 1 ? 'im selben Moment' : min < 60 ? min === 1 ? '1 Minute vorher' : `${min} Minuten vorher` : min < 60 * 48 ? Math.round(min / 60) === 1 ? '1 Stunde vorher' : `${Math.round(min / 60)} Stunden vorher` : `${Math.round(min / 1440)} Tage vorher`;
    }

    // ---------- Lösungen ----------
    const textarea = (text = '') => input(text, { lines: 4, max: 2000, placeholder: 'Zum Beispiel: Dienst neu gestartet und den Ordner „Temp“ geleert' });
    /** Fenster zum Notieren oder Ändern. */
    function note(targets, old, done) {
        const w = window.bastionDialog(old ? 'Lösung ändern' : 'Lösung notieren', 'vl-small'), text = textarea(old?.text);
        w.content.append(field('Was hat geholfen?', text, 'Beim nächsten gleichen Alarm steht es dabei. Bitte keine Kennwörter eintragen.'));
        w.ok.textContent = 'Speichern';
        w.ok.addEventListener('click', async () => {
            w.ok.disabled = true;
            if (say(await post('/alarms', 'Solve', old ? { id: old.id, text: text.value } : { items: targets.map(pair).join(','), kind: targets[0].kind ?? '', text: text.value }))) { w.d.close(); done?.(); } else w.ok.disabled = false;
        });
        text.focus();
    }
    async function drop(s, done) {
        if (await window.bastionConfirm('Die Notiz steht dann bei keinem Alarm mehr.', { title: 'Lösung löschen?', ok: 'Löschen', danger: true }) && say(await post('/alarms', 'SolutionDelete', { id: s.id }))) done?.();
    }
    /** pick(text) = Knopf „Übernehmen“ statt Ändern und Löschen. */
    function solution(s, { pick, done } = {}) {
        const meta = el('small', 'muted', raw('span', null, `${s.by}, ${day(s.at)}`), s.here ? null : raw('span', null, ` · ${s.device}`), s.changed && el('span', null, `, geändert am ${day(s.changed)}`));
        return el('li', null, icon(Path.bulb), el('div', null, raw('p', null, s.text), meta), el('span', 'as-acts', ...pick ? [button('Übernehmen', 'secondary small', () => pick(s.text))] : s.edit ? [iconButton(Path.edit, 'Ändern', () => note(null, s, done)), iconButton(Path.bin, 'Löschen', () => drop(s, done))] : []));
    }

    // ---------- Was war kurz vorher? ----------
    function event(e, alarm) {
        const name = e.name && (e.link ? Object.assign(raw('a', null, e.name), { href: e.link }) : raw('span', null, e.name));
        return el('li', `as-${e.kind} ${e.tone}`, icon(Path[e.kind]), el('div', null, el('strong', null, e.title), name && ' ', name, e.text && el('small', 'muted', e.text), e.by && raw('small', 'muted', e.by)), el('time', 'muted', raw('span', null, when(e.at)), el('small', null, before(e.at, alarm))));
    }
    /** Füllt host und lädt bei jedem Wechsel neu. quiet = ohne Alarm und ohne Lösung bleibt alles unsichtbar. */
    function fill(host, target, { quiet, changed } = {}) {
        let all = false, off = new Set(), asked = 0;
        async function load() {
            const mine = ++asked, r = await get({ handler: 'Story', check: target.check, device: target.device, kind: target.kind ?? '', hours: hours() });
            if (mine !== asked) return;
            if (!r.ok) { host.replaceChildren(el('p', 'muted', r.message)); return; }
            draw(r);
        }
        const again = () => { load(); changed?.(); };
        function draw(r) {
            const old = r.ended && Date.now() - new Date(r.ended) > 7 * 864e5;
            if (host.hidden = quiet && !r.solutions.length && (!r.at || old)) return;
            const helped = el('section', 'as-part', el('div', 'cd-box-head', el('h3', null, 'Was schon geholfen hat'), r.canSolve && button('Lösung notieren …', 'secondary small', () => note([target], null, again))),
                r.solutions.length ? el('ul', 'as-solutions', ...r.solutions.map(s => solution(s, { done: again }))) : el('p', 'muted', 'Noch nichts notiert. Schreib beim Erledigen kurz auf, was geholfen hat, dann steht es beim nächsten Mal hier.'));
            if (!r.at || quiet && old) { host.replaceChildren(helped, ...(quiet ? [] : [el('p', 'muted', 'Hier gab es noch keinen Alarm.')])); return; }
            const spans = el('div', 'ck-chips', ...r.spans.map(h => { const b = el('button', h === r.hours ? 'on' : null, h < 48 ? `${h} h` : `${h / 24} Tage`); b.type = 'button'; b.addEventListener('click', () => { try { localStorage.setItem(Store, h); } catch { /* dann eben nur jetzt */ } all = false; load(); }); return b; }));
            const count = Map.groupBy(r.events, e => e.kind), kinds = Object.keys(Kinds).filter(k => count.has(k)), shown = r.events.filter(e => !off.has(e.kind)), part = all ? shown : shown.slice(0, Few);
            const filter = kinds.length > 1 && el('div', 'as-kinds', ...kinds.map(k => { const b = el('button', off.has(k) ? 'off' : null, icon(Path[k]), `${bastionSay(Kinds[k])} (${count.get(k).length})`); b.type = 'button'; b.setAttribute('aria-pressed', String(!off.has(k))); b.addEventListener('click', () => { if (!off.delete(k)) off.add(k); draw(r); }); return b; }));
            const list = part.length ? el('ol', 'as-events', ...part.map(e => event(e, r.at))) : el('p', 'muted', r.events.length ? 'Alles ausgeblendet.' : 'In diesem Zeitraum ist am Gerät nichts passiert, das Bastion bemerkt hat.');
            host.replaceChildren(helped, el('section', 'as-part', el('div', 'cd-box-head', el('h3', null, 'Was war kurz vorher?'), spans), el('p', 'muted fine', r.ended ? `Letzter Alarm: ${when(r.at)} bis ${when(r.ended)}` : `Alarm seit ${when(r.at)}`), filter, list,
                shown.length > part.length && button(`Alle ${shown.length} zeigen`, 'secondary small', () => { all = true; draw(r); }), r.hidden.length > 0 && el('p', 'muted fine', el('span', null, 'Dafür fehlt dir das Recht:'), ' ', r.hidden.map(h => bastionSay(h)).join(', '))));
        }
        return load;
    }
    function story(target, done) {
        const w = window.bastionDialog('Was war kurz vorher?', 'wide as-dialog'), host = el('div', 'as', el('p', 'muted', 'Lade …'));
        if (target.name) w.content.append(raw('p', 'as-name', target.name)); w.content.append(host);
        w.ok.remove(); w.cancel.textContent = 'Schließen';
        fill(host, target, { changed: done })();
    }
    function box(target) {
        const host = el('div', 'as'), card = el('section', 'card cd-box', host); card.hidden = true;
        const load = fill(host, target, { quiet: true });
        new MutationObserver(() => { card.hidden = host.hidden; }).observe(host, { attributes: true, attributeFilter: ['hidden'], childList: true });
        return { el: card, load };
    }

    // ---------- Erledigen ----------
    /** run() führt den Check gleich noch einmal aus, page und handler nehmen die Bestätigung an. */
    function finish(targets, { run, page = '/alarms', handler = 'Ack', done } = {}) {
        const one = targets.length === 1 ? targets[0] : null, w = window.bastionDialog(one ? 'Alarm erledigen' : `${targets.length} Alarme erledigen`, 'as-finish'), text = textarea(), known = el('div', 'as'), solve = may('solutions');
        const again = check(one?.kind ? 'Job gleich noch einmal ausführen' : 'Check gleich noch einmal ausführen', !one?.kind, null, one?.kind ? '' : 'Ist alles in Ordnung, schließt sich der Alarm von selbst.');
        known.hidden = true;
        w.content.append(one?.name ? raw('p', 'as-name', one.name) : '', known, solve ? field('Was hat geholfen? (optional)', text, 'Beim nächsten gleichen Alarm steht es dabei. Bitte keine Kennwörter eintragen.') : '', run ? again : '');
        w.ok.textContent = 'Erledigt';
        if (one) get({ handler: 'Story', check: one.check, device: one.device, kind: one.kind ?? '', hours: 6 }).then(r => {
            if (!r.ok || !r.solutions.length) return;
            known.hidden = false;
            known.append(el('h3', null, 'Was schon geholfen hat'), el('ul', 'as-solutions', ...r.solutions.slice(0, 5).map(s => solution(s, { pick: solve ? t => { text.value = t; text.dispatchEvent(new Event('input', { bubbles: true })); text.focus(); } : null }))));
        });
        w.ok.addEventListener('click', async () => {
            w.ok.disabled = true;
            const words = text.value.trim(), items = targets.map(pair).join(',');
            if (words && solve) { const r = await post('/alarms', 'Solve', { items, kind: targets[0].kind ?? '', text: words }); if (!r.ok) { say(r); w.ok.disabled = false; return; } }
            const r = await post(page, handler, { items, note: words.slice(0, 500) });
            // Der Alarm kann inzwischen von selbst vorbei sein, die Lösung ist dann trotzdem gespeichert.
            say(r.ok || !words ? r : { ok: true, message: 'Lösung gespeichert. Beim nächsten gleichen Alarm steht sie dabei.' });
            if (!r.ok && !words) { w.ok.disabled = false; return; }
            w.d.close();
            if (run && again.input.checked) await run();
            await done?.();
        });
        (solve ? text : w.ok).focus();
    }
    /** Vermerk in einer Liste. */
    function known(target, done) {
        const b = el('button', 'as-known', icon(Path.bulb), 'Lösung bekannt'); b.type = 'button'; b.dataset.tip = 'Zeigen, was beim gleichen Alarm schon geholfen hat';
        b.addEventListener('click', e => { e.stopPropagation(); story(target, done); });
        return b;
    }
    window.bastionAlarm = { story, box, finish, note, known, Icons: { past: Path.past, bulb: Path.bulb } };
})();
