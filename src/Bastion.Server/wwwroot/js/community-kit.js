// Community (ab 0.111.0): Fenster, die auf vielen Seiten gebraucht werden.
//   bastionShare(art, kennung, name, { form, done })   „Mit der Community teilen“, auch als Datei
//   bastionCommunity.connect(seite, fertig)            GitHub-Konto verbinden
//   bastionCommunity.wish(liste, fertig)               „Wunsch oder Fehler melden“
// Texte aus Einträgen stammen von Fremden: Sie kommen über raw() und werden weder übersetzt noch als HTML gelesen.
(() => {
    'use strict';
    const { el, icon, button, field, input, select, check, token, copy } = window.bastionDom, K = window.bastionScripts, { raw, badge, withIcon, Icons, when } = K, Page = '/community';
    const url = (handler, args = {}, page = Page) => `${page}?${new URLSearchParams({ handler, ...Object.fromEntries(Object.entries(args).filter(([, v]) => v !== undefined && v !== null && v !== '')) })}`;
    async function answer(r) {
        const json = r.headers.get('Content-Type')?.includes('json') ? await r.json() : null;
        return json && (r.ok || json.message) ? json : { ok: false, message: r.status === 403 ? window.bastionDenied() : `Fehler ${r.status}` };
    }
    async function get(handler, args) {
        try { const r = await answer(await fetch(url(handler, args))); if (!r.ok) { bastionToast(r.message, 'error', 8000); return null; } return r; } catch { bastionToast('Der Server ist nicht erreichbar.', 'error'); return null; }
    }
    /** Formularfelder, oder mit json = true ein Objekt. */
    async function post(handler, values = {}, { json = false, page = Page } = {}) {
        try {
            return await answer(await fetch(url(handler, {}, page), {
                method: 'POST', headers: { RequestVerificationToken: token(), ...(json ? { 'Content-Type': 'application/json' } : {}) },
                body: json ? JSON.stringify(values) : new URLSearchParams(Object.entries(values).filter(([, v]) => v !== null && v !== undefined)),
            }));
        } catch { return { ok: false, message: 'Der Server ist nicht erreichbar.' }; }
    }
    async function act(handler, values, options) { const r = await post(handler, values, options); bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? undefined : 9000); return r; }
    const quiet = f => { f.d.dataset.noDraft = ''; return f; };
    const save = (name, text) => { const a = el('a'); a.href = URL.createObjectURL(new Blob([text], { type: 'application/json' })); a.download = name; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 5000); };
    const hidden = () => el('p', 'notice warn-box cm-public', el('strong', null, 'Das ist öffentlich.'), ' ', el('span', null, 'Jeder kann es auf GitHub lesen. Kundendaten, Namen, Adressen und Kennwörter gehören nicht hinein.'));

    /** Funde der Prüfung. */
    function hits(list, good) {
        if (!list.length) return good ? [el('div', 'lb-hit g', icon(Icons.ok), el('div', null, good))] : [];
        const shown = list.slice(0, 30).map(h => el('div', 'lb-hit' + (h.block ? ' b' : ''), icon(Icons.warn), el('div', null, h.part && raw('strong', null, h.part), h.part && ' ', el('span', null, h.text), h.value && ' ', h.value && raw('code', null, h.value), (h.place || h.line > 0) && raw('small', null, [h.place, h.line > 0 && `${bastionSay('Zeile')} ${h.line}`].filter(Boolean).join(' · ')))));
        if (list.length > 30) shown.push(el('small', 'muted', `Und ${list.length - 30} weitere Stellen.`));
        return shown;
    }
    /** Ganzer Inhalt zum Lesen, oder der Vergleich mit einer anderen Fassung. */
    function read(title, text, diff) {
        const f = quiet(K.dialog(title, 'lb-edit')); f.head.translate = false; f.ok.hidden = true; f.cancel.textContent = 'Schließen'; f.content.append(diff ? K.code('', { rows: diff }) : K.code(text)); f.left(!diff && withIcon(Icons.copy, 'Kopieren', 'secondary', () => copy(text)));
    }
    const from = a => a ? el('span', null, el('span', null, a.own ? 'Geteilt wird mit deinem GitHub-Konto' : 'Geteilt wird mit dem GitHub-Konto dieses Bastion:'), ' ', raw('strong', null, a.login)) : null;
    const missing = () => { const a = el('a', 'plain', 'GitHub verbinden'); a.href = window.bastionMay('settings.community') ? '/settings/community' : '/community?connect=1'; return el('span', null, el('span', null, 'Noch ist kein GitHub-Konto verbunden. Als Datei geht es auch ohne.'), ' ', a); };

    /** Tags als Schildchen. */
    const tags = list => el('span', 'cm-tags', ...list.map(t => raw('span', 'tag cm-tag', t)));
    /** Eingabe für Tags: Jeder wird ein Schildchen, das sich einzeln entfernen lässt. */
    function tagInput(changed, { max = 8, hint = 'Tag', held = () => false } = {}) {
        const text = input('', { max: 200, placeholder: hint, label: hint }), box = el('div', 'cm-tagbox', text); let all = [], known = [];
        const draw = () => {
            box.replaceChildren(...all.map(t => { const x = el('button', null, '×'); x.type = 'button'; x.title = 'Entfernen'; x.setAttribute('aria-label', `${bastionSay('Entfernen')}: ${t}`); x.addEventListener('click', () => { all = all.filter(o => o !== t); draw(); text.focus(); changed(); }); return el('span', 'tag', raw('span', null, t), x); }), text);
            text.hidden = all.length >= max;
        };
        window.bastionTags.suggest(text, { list: () => known, taken: () => all, pick: t => { if (add(t)) { draw(); changed(); } text.focus(); } });
        const add = value => { let before = all.length; for (const t of value.split(',').map(v => v.trim().slice(0, 30)).filter(Boolean)) if (held(t)) before = -1; else if (all.length < max && !all.some(o => o.toLowerCase() === t.toLowerCase())) all.push(t); return all.length > before; };
        const take = () => { const had = text.value.trim(), more = add(text.value); text.value = ''; if (had) draw(); if (more) changed(); };
        text.addEventListener('keydown', e => {
            if (e.key === 'Enter' && text.value.trim()) { e.preventDefault(); take(); text.focus(); }
            else if (e.key === 'Backspace' && !text.value && all.length) { e.preventDefault(); all.pop(); draw(); text.focus(); changed(); }
        });
        text.addEventListener('input', () => { if (text.value.includes(',')) { take(); text.focus(); } });
        text.addEventListener('blur', () => { if (text.isConnected) take(); });
        box.addEventListener('mousedown', e => { if (e.target === box) { e.preventDefault(); text.focus(); } });
        return { box, list: () => [...all], know(list) { known = list; }, fill(list) { all = []; add(list.join(',')); draw(); } };
    }

    /** Zeile über den Knöpfen: warum sich der Eintrag noch nicht abschicken lässt. */
    function lacking(f) {
        const line = el('p', 'cm-lack'); line.setAttribute('role', 'status'); line.hidden = true;
        const say = reasons => { const list = reasons.filter(Boolean); f.ok.disabled = list.length > 0; line.hidden = !list.length; line.replaceChildren(...(list.length > 1 ? [el('span', null, 'Es fehlt noch:'), el('ul', null, ...list.map(t => el('li', null, t)))] : list.map(t => el('span', null, t)))); };
        return { line, say };
    }
    const Reasons = { looking: 'Bastion prüft gerade …', account: 'Es ist kein GitHub-Konto verbunden.', problem: 'Die Verbindung zu GitHub ist abgelaufen. Bitte neu verbinden.', block: 'Kennwörter und Schlüssel verhindern das Teilen. Entferne sie zuerst.', fine: 'Bestätige, dass die gefundenen Stellen öffentlich werden dürfen.' };
    /** Hinweis direkt am Feld, solange der Text zu kurz ist. */
    function atLeast(control, min) {
        const note = el('small', 'cm-short');
        control.after(note);
        return () => { const n = min - control.value.trim().length; note.hidden = n <= 0; note.textContent = n === 1 ? 'Noch mindestens 1 Zeichen.' : `Noch mindestens ${n} Zeichen.`; return n > 0; };
    }

    // ---------- Teilen ----------
    async function share(kind, local, name, { form = {}, done } = {}) {
        const f = K.dialog(kind === 'bundle' ? 'Paket teilen' : 'Teilen', 'cm-share'); let now = null, first = true, timer = 0;
        const title = input('', { max: 120 }), about = input('', { lines: 3, max: 2000 }), vendor = input('', { max: 60, placeholder: 'z. B. Microsoft' }), tags = tagInput(() => later()), news = input('', { lines: 2, max: 500 });
        const Systems = { windows: 'Windows', linux: 'Linux', macos: 'macOS', opnsense: 'OPNsense', mikrotik: 'MikroTik', snmp: 'SNMP-Geräte' }, systems = Object.entries(Systems).map(([key, label]) => { const c = check(label, false, () => later()); c.dataset.key = key; return c; }), more = tagInput(() => later(), { max: 6, hint: 'Weiteres System', held: t => { const c = systems.find(c => [c.dataset.key, Systems[c.dataset.key].toLowerCase()].includes(t.toLowerCase())); if (c) c.input.checked = true; return !!c; } });
        const found = el('div', 'lb-box'), inside = el('div', 'lb-box'), account = el('p', 'muted fine'), sort = el('select', 'select'), fresh = input('', { max: 40, placeholder: 'z. B. Backup', label: 'Neue Kategorie' }), doubt = el('p', 'notice warn-box cm-doubt'), sortBox = field('Kategorie', el('div', 'cm-sort', sort, fresh), 'Gibt es noch keine passende, leg eine neue an. Danach sehen sie alle.'), newsBox = field('Was ist neu', news, 'Steht bei der neuen Fassung und in ihrem Verlauf.');
        const fine = check('Die gefundenen Stellen dürfen öffentlich werden.', false, () => ready()), rights = check('Ich habe das selbst erstellt oder darf es veröffentlichen. Andere dürfen es frei benutzen und ändern.', false, () => ready());
        const values = () => first ? { ...form } : { name: title.value.trim(), description: about.value.trim(), vendor: vendor.value.trim(), systems: [...systems.filter(c => c.input.checked).map(c => c.dataset.key), ...more.list()], tags: tags.list(), news: news.value.trim(), items: form.items ?? null, category: sort.options.length ? sort.value === '+' ? fresh.value.trim() : sort.value : null };
        const lack = lacking(f);
        function ready() {
            lack.say(!now ? [Reasons.looking] : now.foreign ? ['Das kommt selbst aus der Community. Teilen lässt sich nur, was von dir ist.'] : [
                !now.account ? Reasons.account : now.account.problem && Reasons.problem, now.hints.some(h => h.block) ? Reasons.block : now.hints.length > 0 && !fine.input.checked && Reasons.fine,
                sort.value === '+' && !now.category && 'Gib der neuen Kategorie einen Namen.', !!now.shared && now.shared.state !== 'refused' && !news.value.trim() && 'Schreib kurz, was sich geändert hat.',
                !rights.input.checked && 'Bestätige, dass du das veröffentlichen darfst.']);
        }
        async function look() {
            const r = await post('Preview', { kind, local, form: values() }, { json: true }); if (!f.d.isConnected) return; if (!r.ok) { f.say(r.message); now = null; ready(); return; } f.say(''); now = r;
            if (first) {
                first = false; const e = r.entry, old = r.shared?.form ?? {}; title.value = old.name || e.name; about.value = old.description ?? e.description; vendor.value = old.vendor ?? e.vendor; tags.fill(old.tags ?? e.tags); const on = old.systems ?? e.systems; for (const c of systems) c.input.checked = on.includes(c.dataset.key); more.fill(on.filter(x => !Systems[x])); tags.know(r.known.tags); more.know(r.known.systems);
                if (r.categories) {
                    const pick = () => { fresh.hidden = sort.value !== '+'; };
                    // Ein Name, den es beim letzten Teilen noch nicht gab, steht inzwischen vielleicht in der Liste.
                    const last = old.category ?? r.category, same = r.categories.find(c => c.key === last || c.label.toLowerCase() === last.toLowerCase());
                    sort.replaceChildren(new Option('Ohne Kategorie', ''), ...r.categories.map(c => { const o = new Option(c.label, c.key); o.translate = false; return o; }), new Option('Neue Kategorie …', '+'));
                    sort.value = same ? same.key : last ? '+' : ''; if (last && !same) fresh.value = last; pick(); sort.dispatchEvent(new Event('change'));
                    sort.addEventListener('change', () => { pick(); later(); if (sort.value === '+') fresh.focus(); }); fresh.addEventListener('input', later);
                }
                if (r.shared) return look();
            }
            found.replaceChildren(el('h3', null, 'Prüfung'), ...hits(r.hints, 'Keine Kennwörter, keine Namen und keine internen Adressen gefunden.'), ...(r.hints.some(h => h.block) ? [el('p', 'av-error', 'Kennwörter und Schlüssel verhindern das Teilen. Entferne sie zuerst.')] : r.hints.length ? [fine] : []), el('small', 'muted', 'Bastion findet nicht alles. Lies den Inhalt vor dem Teilen durch.'));
            inside.replaceChildren(el('h3', null, 'Das geht hinaus'), ...(r.entry.parts.length ? [el('ul', 'cm-parts', ...r.entry.parts.map(p => el('li', null, badge('outline', Names[p.kind] ?? p.kind), ' ', raw('span', null, p.name))))] : []), withIcon(Icons.eye, 'Ganzen Inhalt ansehen', 'secondary small', () => read(now.entry.name, now.entry.text)),
                ...(r.removed.length ? [el('small', 'muted', 'Hier geblieben ist:'), el('ul', 'cm-gone', ...r.removed.map(t => el('li', null, t)))] : []));
            account.replaceChildren(r.foreign ? el('span', 'av-error', 'Das kommt selbst aus der Community. Teilen lässt sich nur, was von dir ist. Als Datei weitergeben geht.') : from(r.account) ?? missing()); if (r.account?.problem) account.append(' ', el('span', 'av-error', 'Die Verbindung zu GitHub ist abgelaufen. Bitte neu verbinden.'));
            const other = r.doubt && r.categories?.find(c => c.key === r.doubt); doubt.hidden = !other;
            if (other) doubt.replaceChildren(el('span', null, 'Das sieht eher nach dieser Kategorie aus:'), ' ', raw('strong', null, other.label), ' ', button('Ändern', 'secondary small', () => { sort.value = other.key; sort.dispatchEvent(new Event('change')); }));
            newsBox.hidden = !r.shared; f.ok.textContent = r.shared ? 'Neue Fassung teilen' : 'Mit der Community teilen'; ready();
        }
        const later = () => { clearTimeout(timer); now = null; ready(); timer = setTimeout(look, 500); };
        for (const i of [title, about, vendor, news]) i.addEventListener('input', later);
        f.content.append(hidden(), el('div', 'cm-two', el('div', 'cm-col', field('Name', title), field('Beschreibung', about, 'Was es tut und worauf man achten muss.'), el('div', null, sortBox, doubt), el('div', 'lb-2', field('Hersteller', vendor), field('Tags', tags.box, 'Enter oder Komma macht aus dem Wort einen Tag.')), kind === 'language' || kind === 'message' ? '' : el('fieldset', 'cm-sys', el('legend', null, 'Systeme'), ...systems, more.box, el('small', 'muted', 'Fehlt eines, trag es ein. Danach sehen es alle.')), newsBox), el('div', 'cm-col', found, inside)), rights, account, lack.line);
        f.left(withIcon(Icons.down, 'Als Datei speichern', 'secondary', () => f.busy(async () => {
            if (now?.hints.length && !await bastionConfirm('In der Datei stehen die Stellen, die Bastion gefunden hat. Gib sie nur an jemanden weiter, der das sehen darf.', { title: 'Trotzdem speichern?', ok: 'Speichern' })) return;
            const r = await post('Export', { kind, local, form: values() }, { json: true }); if (!r.ok) f.say(r.message); else save(r.extra.name, r.extra.text);
        })));
        f.ok.textContent = 'Mit der Community teilen'; f.ok.disabled = true;
        f.ok.onclick = () => f.busy(async () => {
            const r = await post('Share', { kind, local, form: values(), seen: now.seen, fine: fine.input.checked }, { json: true }); if (!r.ok) { f.say(r.message); await look(); return; }
            f.d.close(); bastionToast(r.message, 'ok', 8000); done?.();
        });
        await look();
    }
    const Names = { script: 'Skript', workflow: 'Workflow', assignment: 'Zuweisung', job: 'Job', checkpackage: 'Check-Paket', snmp: 'SNMP-Vorlage', command: 'KI-Befehl', opnsense: 'OPNsense-Vorlage', mikrotik: 'MikroTik-Vorlage', programs: 'Programm-Konfiguration', patch: 'Patch-Richtlinie', fields: 'Eigene Felder', language: 'Übersetzung', view: 'Filtervorlage', message: 'Nachrichtentext', network: 'Netzwerkerkennung', bundle: 'Paket' };

    // ---------- Konto verbinden ----------
    async function connect(page, done) {
        const r = await post('Connect', {}, { page }); if (!r.ok) { bastionToast(r.message, 'error', 9000); return; }
        const f = quiet(K.dialog('Mit GitHub verbinden', 'cm-connect')), code = raw('strong', 'cm-code', r.extra.code), open = el('a', 'button', 'GitHub öffnen'); open.href = r.extra.address; open.target = '_blank'; open.rel = 'noopener noreferrer';
        const state = el('p', 'muted', 'Bastion wartet auf deine Bestätigung …'); state.setAttribute('role', 'status');
        f.content.append(el('ol', 'cm-steps', el('li', null, el('span', null, 'Kopiere diesen Code:'), el('div', 'cm-codeline', code, withIcon(Icons.copy, 'Kopieren', 'secondary small', () => copy(r.extra.code)))), el('li', null, el('span', null, 'Öffne GitHub, melde dich dort an und gib den Code ein.'), el('div', null, open)), el('li', null, 'Bestätige die App „Bastion RMM Community“.')), state,
            el('p', 'muted fine', 'Bastion sieht dein Kennwort nicht. Die App darf nur Einträge im Repository der Community schreiben, sonst nichts in deinem Konto.'));
        f.ok.hidden = true;
        while (f.d.isConnected) {
            await new Promise(go => setTimeout(go, 3000)); if (!f.d.isConnected) return;
            const p = await post('Poll', {}, { page }); if (!f.d.isConnected) return;
            if (!p.ok) { state.className = 'av-error'; state.textContent = p.message; return; }
            if (!p.extra.waiting) { f.d.close(); bastionToast(p.message, 'ok'); done?.(); return; }
        }
    }

    // ---------- Wunsch oder Fehler ----------
    const words = text => new Set(text.toLowerCase().normalize('NFKD').split(/[^\p{L}\p{N}]+/u).filter(w => w.length > 3));
    async function wish(list, done) {
        const f = K.dialog('Wunsch oder Fehler melden', 'cm-wish'), kind = select([['wish', 'Wunsch'], ['bug', 'Fehler']], 'wish'), title = input('', { max: 120, placeholder: 'Kurz und knapp' }), text = input('', { lines: 7, max: 4000, placeholder: 'Was soll Bastion können, oder was geht nicht? Bei einem Fehler: Was hast du gemacht, was ist passiert?' }), system = input('', { max: 60, placeholder: 'z. B. Windows 11' });
        const like = el('div', 'lb-box'), found = el('div'), out = el('div', 'lb-box'), fine = check('Die gefundenen Stellen dürfen öffentlich werden.', false, () => ready()); like.hidden = true; let now = null, timer = 0;
        const lack = lacking(f); let shortTitle = () => true, shortText = shortTitle;
        const ready = () => {
            const short = [shortTitle() && 'Der Titel ist zu kurz.', shortText() && 'Die Beschreibung ist zu kurz.'];
            lack.say([...short, ...(!now ? short.some(Boolean) ? [] : [Reasons.looking] : [!now.account ? Reasons.account : now.account.problem && Reasons.problem, now.hints.some(h => h.block) ? Reasons.block : now.hints.length > 0 && !fine.input.checked && Reasons.fine])]);
        };
        async function look() {
            const r = await post('CheckWish', { title: title.value, text: text.value }); if (!f.d.isConnected) return; if (!r.ok) { f.say(r.message); return; } now = r.extra;
            found.replaceChildren(...hits(now.hints), ...(now.hints.length && !now.hints.some(h => h.block) ? [fine] : []));
            const mine = words(title.value), near = (list ?? []).map(w => [w, [...words(w.title)].filter(x => mine.has(x)).length]).filter(([, n]) => n > 0).sort((a, b) => b[1] - a[1]).slice(0, 4); like.hidden = !near.length;
            like.replaceChildren(el('h3', null, 'Gibt es das schon?'), ...near.map(([w]) => { const a = raw('a', 'plain', w.title); a.href = w.link; a.target = '_blank'; a.rel = 'noopener noreferrer'; return el('div', null, a, ' ', el('small', 'muted', `${w.up} Daumen hoch`)); }), el('small', 'muted', 'Ein Daumen hoch dort hilft mehr als ein zweiter Eintrag.'));
            out.replaceChildren(el('h3', null, 'Das geht hinaus'), raw('div', null, `[${bastionSay(kind.value === 'bug' ? 'Fehler' : 'Wunsch')}] ${title.value.trim() || '…'}`), raw('div', 'cm-pre', text.value.trim() || '…'), raw('small', 'muted', ['Bastion ' + now.bastion, system.value.trim()].filter(Boolean).join(', ')), from(now.account) ?? missing()); ready();
        }
        for (const i of [kind, title, text, system]) i.addEventListener('input', () => { clearTimeout(timer); now = null; ready(); timer = setTimeout(look, 400); });
        f.content.append(hidden(), el('div', 'lb-2', field('Art', kind), field('System', system, 'Nur wenn es daran liegen kann.')), field('Titel', title), like, field('Beschreibung', text), found, out, lack.line);
        [shortTitle, shortText] = [atLeast(title, 5), atLeast(text, 10)]; ready();
        f.ok.textContent = 'Auf GitHub veröffentlichen'; f.ok.disabled = true;
        f.ok.onclick = () => f.busy(async () => {
            const r = await post('Wish', { kind: kind.value, title: title.value, text: text.value, system: system.value, fine: fine.input.checked }); if (!r.ok) { f.say(r.message); return; }
            f.d.close(); done?.(); const g = quiet(K.dialog('Danke!', 'lb-m')), a = el('a', 'button secondary', 'Bild auf GitHub hinzufügen'); a.href = r.extra.link; a.target = '_blank'; a.rel = 'noopener noreferrer'; g.ok.hidden = true; g.cancel.textContent = 'Schließen'; g.left(a);
            g.content.append(el('p', null, 'Dein Eintrag steht jetzt auf GitHub. In Bastion erscheint er nach dem nächsten Abgleich.'), el('p', 'muted', 'Ein Bild kannst du dort als Kommentar anhängen. Auch Bilder sind öffentlich: Achte darauf, dass keine Kunden, Namen oder Adressen zu sehen sind.'));
        });
        await look(); title.focus();
    }

    window.bastionShare = share;
    /** „Mit der Community teilen“ für ein Rechtsklickmenü. Wer nicht teilen darf, sieht es nicht. Listen ohne eigenes Menü setzen nur data-share="art:kennung" an die Zeile (row-menu.js). */
    window.bastionShare.item = () => window.bastionMay('community.share') ? window.bastionMenu.item('community', window.bastionShare.icon, 'Mit der Community teilen') : '';
    window.bastionShare.icon = 'M12 15V4M7.500 8.500L12 4l4.500 4.500M5 13v7h14v-7';
    window.bastionCommunity = { get, post, act, url, hits, read, connect, wish, Names, quiet, tags };
})();
