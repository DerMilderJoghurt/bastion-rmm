// Bastion RMM – „Sicherheit“ → „Windows Defender“ (ab 0.100.0): Stand je Gerät, Konfiguration je Ebene, Ausnahmen und Funde. Bausteine: defender-common.js.
(() => {
    'use strict';
    const root = document.querySelector('[data-defender]');
    if (!root) return;
    const { el, icon, button, iconButton, call, field, select } = window.bastionDom, A = window.bastionAv, { I, badge, btn, notice, cell, stamp, ago, many } = A, P = window.bastionPick;
    const Url = '/security/defender?handler=', body = el('div', 'vir-body');
    const tabs = A.tabs([['stand', 'Stand je Gerät', 'M3 4h18v12H3zM8 20h8M12 16v4'], ['konfiguration', 'Konfiguration', I.set], ['ausnahmen', 'Ausnahmen', 'M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6zM8 12h8'], ['funde', 'Funde und Quarantäne', I.bug]], null, 'tabs df-tabs');
    root.replaceChildren(tabs.nav, body);
    const Levels = [['all', 'Global'], ['customer', 'Kunde'], ['site', 'Standort'], ['device', 'Gerät']], LevelName = Object.fromEntries(Levels);
    let targets = null, stand = null, threats = null, exclusions = null, lists = {}, view = '', rule = null, editor = null, drafts = new Map(), at = { level: 'all', target: null };
    const dirty = () => (editor?.edits.size ?? 0) > 0;
    const bar = A.saveBar(root, save, () => { drafts.get(place())?.saved(); editor = null; config(); });
    const search = (hint, change) => { const i = el('input'); i.type = 'search'; i.placeholder = hint; i.setAttribute('aria-label', hint); i.autocomplete = 'off'; i.addEventListener('input', change); return { input: i, node: el('label', 'dev-search', icon(I.glass), i) }; };
    const host = d => { const a = el('a', 'plain', d.name); a.href = `/devices/${d.id}?tab=antivirus`; a.dataset.rowLink = ''; return a; };
    const placeOf = d => [d.customer, d.site].filter(Boolean).join(' · ') || 'Nicht zugeordnet';

    // ---- Stand je Gerät ----
    const Rule = { ok: ['ok', 'Übernommen'], drift: ['warn', 'Weicht ab'], wait: ['info', 'Wartet'], skipped: ['outline', 'Ausgelassen'], old: ['outline', 'Agent zu alt'], none: ['outline', 'Nichts vorgegeben'] };
    const f = { q: '', tile: '', customer: '', rule: '' };
    const Tiles = { safe: d => d.protection.key === 'ok', ok: d => d.rule.state === 'ok', drift: d => d.rule.state === 'drift', skipped: d => d.rule.state === 'skipped', open: d => d.open > 0 };
    const fits = d => (!f.tile || Tiles[f.tile](d)) && window.bastionDom.finds(`${d.name} ${d.customer ?? ''} ${d.site ?? ''}`, f.q) && P.has(f.customer, d.customer ?? 'Nicht zugeordnet') && P.has(f.rule, d.rule.state);
    const usable = d => d.scan && d.active, mayRun = window.bastionMay('antivirus.scan.run'), mayUpdate = window.bastionMay('antivirus.scan.update'), mayClean = window.bastionMay('antivirus.scan.clean');
    async function scan(devices, op, order, title, text) {
        const list = devices.filter(usable), rest = devices.length - list.length;
        if (!list.length) { window.bastionToast('Keines dieser Geräte lässt sich gerade prüfen: Defender ist dort aus, oder dir fehlt das Recht.', 'warn'); return; }
        if (!await window.bastionConfirm([text, list.some(d => !d.online) && 'Geräte, die offline sind, machen das beim nächsten Verbinden.', rest && `${many(rest, 'Gerät bleibt', 'Geräte bleiben')} aus: Defender ist dort aus, oder dir fehlt das Recht.`].filter(Boolean).join(' '), { title: `${title} auf ${many(list.length, 'Gerät', 'Geräten')}?`, ok: title, items: list.length > 1 && list.length <= 30 ? list.map(d => d.name) : undefined })) return;
        if (list.length === 1) await A.act(list[0].id, op, order); else await A.each(list, op, order, title);
        load(true);
    }
    const quick = list => scan(list, 'scan', { kind: 'quick' }, 'Schnellprüfung', 'Dauert meist ein paar Minuten und bremst die Geräte kaum.'), update = list => scan(list, 'update', { kind: 'update' }, 'Definitionen aktualisieren', 'Jedes Gerät holt sich die neueste Liste bekannter Schadsoftware.');
    const reachable = d => d.online && d.rule.state !== 'old';
    /** Fragt die Geräte jetzt nach ihrem Stand, er ersetzt den gespeicherten. */
    async function ask(devices, b) {
        const list = devices.filter(reachable), total = list.length; let bad = 0;
        if (!total) { window.bastionToast('Keines dieser Geräte ist gerade erreichbar. Du siehst den letzten gespeicherten Stand.', 'info'); return; }
        if (b) b.disabled = true;
        window.bastionToast(`Frage ${many(total, 'Gerät', 'Geräte')} …`, 'info', 4000);
        await Promise.all(Array.from({ length: 4 }, async () => { for (let d; (d = list.shift());) try { if ((await call(`/devices/${d.id}?handler=Antivirus&refresh=true`)).message) bad++; } catch { bad++; } }));
        if (b) b.disabled = false;
        window.bastionToast(bad ? `${many(bad, 'Gerät hat', 'Geräte haben')} nicht geantwortet, dort bleibt der letzte Stand.` : `Stand von ${many(total, 'Gerät', 'Geräten')} aktualisiert.`, bad ? 'warn' : 'ok');
        load(true);
    }
    function state() {
        const all = stand.devices, n = key => all.filter(Tiles[key]).length;
        const tile = (key, tone, title, sub, cls = '') => { const b = el('button', `card stat ${cls}`, badge(tone, title), el('div', 'stat-value', n(key).toLocaleString(bastionLang.numbers)), el('small', null, sub)); b.type = 'button'; b.setAttribute('aria-pressed', String(f.tile === key)); b.addEventListener('click', () => { f.tile = f.tile === key ? '' : key; state(); }); return b; };
        const open = all.filter(d => d.open).length;
        const tiles = el('div', 'vuln-tiles df-tiles', tile('safe', 'ok', 'Geschützt', `von ${many(all.length, 'Windows-Gerät', 'Windows-Geräten')}`), tile('ok', 'ok', 'Übernommen', 'haben alle Vorgaben'), tile('drift', 'warn', 'Weicht ab', 'mit Grund je Gerät'), tile('skipped', 'outline', 'Ausgelassen', 'anderer Virenscanner'), tile('open', 'bad', 'Offene Funde', open === 1 ? 'Gerät mit offenem Fund' : 'Geräte mit offenen Funden', open ? 'hot' : ''));
        if (lists.stand) { lists.tiles.replaceWith(tiles); lists.tiles = tiles; lists.stand.set(all.filter(fits)); lists.sync(); return; }
        const q = search('Gerät oder Kunde suchen …', () => { f.q = q.input.value; state(); });
        const customer = filter('Kunde', [...new Set(all.map(d => d.customer ?? 'Nicht zugeordnet'))].sort((a, b) => a.localeCompare(b, 'de')).map(c => [c, c]), v => { f.customer = v; state(); }), rules = filter('Vorgaben', Object.entries(Rule).map(([k, [, t]]) => [k, t]), v => { f.rule = v; state(); });
        const refresh = btn(I.again, 'Definitionen aktualisieren', 'secondary', () => update(lists.stand.shown())), go = btn(I.play, 'Schnellprüfung', '', () => quick(lists.stand.shown()));
        const live = btn(I.again, 'Live abfragen', 'secondary', () => ask(lists.stand.shown(), live));
        live.dataset.tip = 'Fragt alle angezeigten Geräte, die online sind';
        refresh.hidden = !root.dataset.scan || !mayUpdate; go.hidden = !root.dataset.scan || !mayRun; go.dataset.tip = 'Auf allen angezeigten Geräten'; refresh.dataset.tip = go.dataset.tip;
        const reset = button('Filter zurücksetzen', 'ghost small', () => { f.tile = f.q = f.customer = f.rule = ''; lists.stand = null; state(); });
        lists.sync = () => { reset.hidden = !(f.tile || f.q || f.customer || f.rule); };
        lists.stand = A.table('defender-devices', ['Gerät', 'Schutz', 'Definitionen', 'Letzte Prüfung', 'Vorgaben', ''], all.filter(fits), (d, bulk) => {
            const last = [d.quick, d.full].filter(Boolean).sort().at(-1), [tone, text] = Rule[d.rule.state], tr = el('tr', null, bulk.cell(d.id, d.name, d), cell(`${d.name} ${placeOf(d)}`, host(d), el('small', 'pm-under muted', placeOf(d))),
                cell(d.protection.text, badge(d.protection.tone, d.protection.text), d.running && el('small', 'pm-under muted', 'Prüfung läuft')), cell(d.definitions ? stamp(d.definitions) : '', d.active ? ago(d.definitions) : '–'), cell(last ? stamp(last) : '', last && d.active ? stamp(last) : d.active ? 'Noch nie' : '–'),
                cell(text, badge(tone, text), el('small', 'pm-under muted', [d.rule.total > 0 && ['ok', 'drift', 'wait'].includes(d.rule.state) && `${d.rule.done} von ${d.rule.total}`, d.rule.own > 0 && `davon ${many(d.rule.own, 'eigener Wert', 'eigene Werte')}`, d.rule.why && bastionSay(d.rule.why)].filter(Boolean).join(', '))),
                el('td', 'live-actions', iconButton(I.dots, 'Weitere Aktionen', b => A.menu(b, d.name, [
                    usable(d) && mayRun && { key: 'quick', icon: I.play, label: 'Schnellprüfung', run: () => quick([d]) }, usable(d) && mayUpdate && { key: 'update', icon: I.again, label: 'Definitionen aktualisieren', run: () => update([d]) },
                    d.open > 0 && d.scan && mayClean && { key: 'remove', icon: I.bin, label: 'Offene Funde entfernen …', danger: true, run: () => A.removeThreats([{ ...d, done: () => load(true) }]) }, null,
                    reachable(d) && { key: 'live', icon: I.again, label: 'Live abfragen', run: () => ask([d]) },
                    { key: 'config', icon: I.set, label: 'Werte dieses Geräts', run: () => go2('device', d.id) }, { key: 'open', icon: I.link, label: 'Gerät öffnen', run: () => { location.href = `/devices/${d.id}?tab=antivirus`; } },
                ]))));
            return tr;
        }, 'Es gibt noch keine Windows-Geräte.', { filtered: () => f.tile || f.q || f.customer || f.rule, bulk: { one: 'Gerät', many: 'Geräte', actions: [{ label: 'Live abfragen', run: list => ask(list) }, ...(root.dataset.scan ? [{ label: 'Definitionen aktualisieren', need: 'antivirus.scan.update', run: update }, { label: 'Schnellprüfung', need: 'antivirus.scan.run', run: quick }] : [])] } });
        lists.tiles = tiles; lists.sync();
        body.replaceChildren(tiles, el('section', 'card dev-filters', el('div', 'dev-row', q.node, customer, rules, reset, el('span', 'remote-spacer'), live, refresh, go)), el('section', 'card vir-card', lists.stand.box));
    }
    /** Filterfeld mit drei Zuständen, pick.js macht daraus sein Feld. */
    function filter(label, options, change) {
        const s = select([['', 'Alle'], ...options], ''); s.dataset.pick = '';
        s.addEventListener('change', () => change(s.value));
        return el('label', 'dev-field', label, s);
    }

    // ---- Konfiguration ----
    const place = () => `defender:${at.level}:${at.target ?? ''}`, hash = (level, target) => '#konfiguration' + (level === 'all' ? '' : `/${level}/${target}`);
    /** Wechselt die Ebene, offene Änderungen gehen erst nach Rückfrage verloren. */
    async function go2(level, target) {
        if (dirty() && !await window.bastionConfirm('Ebene wechseln? Deine Änderungen sind noch nicht gespeichert. Bastion merkt sie sich in diesem Browser und bietet sie dir hier beim nächsten Mal wieder an.', { ok: 'Wechseln', cancel: 'Hier bleiben' })) return false;
        // Beim Wiederkommen bietet ein neuer Entwurf das Gemerkte an.
        drafts.get(place())?.keep(); drafts.delete(place());
        editor = null; rule = null; bar(0);
        location.hash = hash(level, target);
        return true;
    }
    const nameOf = (level, id) => ({ customer: targets.customers, site: targets.sites, device: targets.devices })[level]?.find(x => x.id === id)?.name;
    const customerOf = id => targets.customers.find(c => c.id === id)?.name ?? '';
    function choices(level) {
        const own = x => x.own ? ` · ${many(x.own, 'eigener Wert', 'eigene Werte')}` : '';
        return level === 'customer' ? targets.customers.map(c => [c.id, c.name + own(c)]) : level === 'site' ? targets.sites.map(s => [s.id, `${s.name} · ${customerOf(s.customerId)}${own(s)}`]) : targets.devices.map(d => [d.id, `${d.name} · ${d.customer ?? 'Nicht zugeordnet'}${own(d)}`]);
    }
    /** Auswahl der Ebene als Knöpfe, daneben Kunde, Standort oder Gerät. */
    function picker(level, target, change, only = Levels) {
        const seg = el('div', 'df-seg'), spot = el('span', 'df-spot'); seg.setAttribute('role', 'group'); seg.setAttribute('aria-label', 'Ebene');
        for (const [key, title] of only) {
            const b = button(title, '', () => { const first = key === 'all' ? null : choices(key)[0]?.[0]; if (key !== 'all' && !first) { window.bastionToast({ customer: 'Es gibt noch keine Kunden.', site: 'Es gibt noch keine Standorte.', device: 'Es gibt noch keine Windows-Geräte.' }[key], 'info'); return; } change(key, first); });
            b.className = key === level ? 'on' : ''; b.setAttribute('aria-pressed', String(key === level)); seg.append(b);
        }
        if (level !== 'all') {
            const list = choices(level), s = select(list, target); s.classList.add('df-pick'); s.setAttribute('aria-label', LevelName[level]);
            // Lange Listen durchsucht man lieber.
            if (list.length > 12) {
                const id = `df-list-${Math.random().toString(36).slice(2)}`, i = window.bastionDom.input(nameOf(level, target) ?? '', { label: LevelName[level], placeholder: 'Suchen …' }), dl = el('datalist'); dl.id = id; dl.append(...list.map(([, t]) => new Option(t))); i.setAttribute('list', id); i.className = 'df-pick'; i.dataset.noDraft = '';
                i.addEventListener('focus', () => i.select()); i.addEventListener('change', () => { const text = i.value.trim().toLocaleLowerCase('de'), hit = list.find(([, t]) => t.toLocaleLowerCase('de') === text) ?? list.find(([, t]) => t.toLocaleLowerCase('de').startsWith(text)); if (text && hit) change(level, hit[0]); else i.value = nameOf(level, target) ?? ''; });
                spot.append(i, dl);
            } else { s.addEventListener('change', () => change(level, s.value)); spot.append(s); }
        }
        return [seg, spot];
    }
    async function config() {
        const [, level = 'all', target = null] = location.hash.slice(1).split('/'), known = LevelName[level] && (level === 'all' || nameOf(level, target)) ? { level, target: level === 'all' ? null : target } : { level: 'all', target: null };
        const moved = known.level !== at.level || known.target !== at.target; at = known;
        if (moved || !rule) { editor = null; if (!body.querySelector('.df-lvl')) body.replaceChildren(el('p', 'muted', 'Lade …')); }
        const mine = place();
        try { rule = await call(`${Url}Rule&level=${at.level}${at.target ? `&target=${at.target}` : ''}`); } catch (e) { body.replaceChildren(el('p', 'muted', e.message)); return; }
        if (mine !== place() || view !== 'konfiguration') return;
        const n = Object.keys(rule.own).length, up = (lvl, id, name) => { const a = el('a', null, name); a.href = hash(lvl, id); a.addEventListener('click', e => { if (e.ctrlKey || e.metaKey || e.shiftKey || !dirty()) return; e.preventDefault(); go2(lvl, id); }); return a; };
        const path = el('span', 'df-path muted'), counted = rule.devices === 1 ? 'gilt für 1 Windows-Gerät' : `gilt für ${rule.devices} Windows-Geräte`;
        if (at.level === 'all') path.append(rule.devices ? `Gilt für alle ${rule.devices} Windows-Geräte, solange Kunde, Standort oder Gerät nichts anderes festlegen.` : 'Gilt für alle Windows-Geräte, solange Kunde, Standort oder Gerät nichts anderes festlegen.');
        else path.append('Erbt von ', ...[rule.place?.site && up('site', rule.place.site, rule.place.siteName), rule.place?.customer && up('customer', rule.place.customer, rule.place.customerName), up('all', null, 'Global')].filter(Boolean).flatMap((x, i) => i ? [' › ', x] : [x]), at.level === 'device' ? '' : ` · ${counted}`, ` · ${n ? many(n, 'eigener Wert', 'eigene Werte') : 'noch kein eigener Wert'}`);
        const others = [...targets.customers.map(x => ['customer', x]), ...targets.sites.map(x => ['site', x]), ...targets.devices.map(x => ['device', x])].filter(([, x]) => x.own);
        const extra = at.level === 'all' ? others.length > 0 && button(`Abweichungen (${others.length})`, 'secondary small', () => differ(others)) : n > 0 && rule.change && button('Alle eigenen Werte entfernen …', 'secondary small', async () => { if (await window.bastionConfirm(`„${rule.name}“ erbt danach wieder alles von der Ebene darüber. Das gilt, sobald du speicherst.`, { title: 'Alle eigenen Werte entfernen?', ok: 'Entfernen', danger: true })) editor.clear(); });
        const kept = editor?.values(), out = [el('div', 'df-lvl card', ...picker(at.level, at.target, (l, t) => go2(l, t)), path, el('span', 'remote-spacer'), extra)];
        if (!rule.change) out.push(notice('info-box', at.level === 'all' ? 'Du kannst die globalen Vorgaben ansehen. Ändern darf sie nur, wer das Recht „Windows Defender: Vorgaben festlegen“ für alle Kunden hat.' : 'Du kannst die Vorgaben ansehen. Zum Ändern fehlt dir das Recht „Windows Defender: Vorgaben festlegen“.'));
        else if (at.level === 'all' && !n && !others.length) out.push(notice('info-box', el('strong', null, 'Bastion gibt noch nichts vor. '), 'Jedes Gerät behält seine Defender-Einstellungen, bis du hier etwas festlegst. „Nicht vorgeben“ lässt den Wert am Gerät in Ruhe.'));
        if (at.level === 'device') { const a = el('a', null, 'Reiter „Virenscanner“'); a.href = `/devices/${at.target}?tab=antivirus#einstellungen`; out.push(notice('info-box', 'Was am Gerät wirklich gilt, siehst du dort im ', a, '.')); }
        editor = A.settings({ all: at.level === 'all', own: rule.own, above: rule.above, change: rule.change, changed });
        if (kept) editor.load(kept);
        const spot = el('div');
        if (!drafts.has(mine)) { const key = mine; drafts.set(key, window.bastionDraft({ key, base: rule.own, isDirty: () => place() === key && dirty(), read: () => place() === key ? editor?.values() ?? {} : {}, apply: v => editor.load(v) })); setTimeout(() => drafts.get(key).offer(spot)); }
        body.replaceChildren(...out, spot, editor.node); bar(editor.edits.size);
    }
    function changed() { bar(view === 'konfiguration' ? editor.edits.size : 0); drafts.get(place())?.changed(); }
    function differ(list) {
        const w = window.bastionDialog('Wo etwas anderes gilt', 'wide vir-dlg');
        const t = A.table('defender-levels', ['Ebene', 'Name', 'Eigene Werte'], list, ([level, x]) => { const a = el('a', 'plain', x.name); a.href = hash(level, x.id); a.addEventListener('click', () => w.d.close()); return el('tr', null, cell(LevelName[level], LevelName[level]), cell(x.name, a, el('small', 'pm-under muted', level === 'site' ? customerOf(x.customerId) : level === 'device' ? x.customer ?? 'Nicht zugeordnet' : '')), cell(String(x.own), String(x.own))); }, 'Überall gilt die globale Vorgabe.');
        w.content.append(el('p', 'muted', 'Diese Kunden, Standorte und Geräte haben eigene Werte, sie gehen der globalen Vorgabe vor.'), t.box); w.ok.remove(); w.cancel.textContent = 'Schließen';
    }
    async function save() {
        if (!editor.valid()) return;
        const values = editor.values();
        // Damit niemand aus Versehen alles umstellt: Bei vielen Geräten sagt Bastion vorher, wie viele es sind.
        if (rule.devices > 1 && !await window.bastionConfirm(`Die Vorgabe gilt danach für ${rule.devices} Windows-Geräte, außer dort, wo eine genauere Ebene etwas anderes festlegt.`, { title: `${many(editor.edits.size, 'Änderung', 'Änderungen')} speichern?`, ok: 'Speichern', items: Object.entries(values).map(([k, v]) => { const s = A.byKey.get(k); return `${bastionSay(s.title)}: ${bastionSay(v === null ? 'zurückgesetzt' : A.say(s, v))}`; }) })) return;
        if (!await A.saveRule(at.level, at.target, values, { name: rule.name })) return;
        drafts.get(place())?.saved(); editor = null;
        await loadTargets(); await config(); load(true);
    }

    // ---- Ausnahmen ----
    let exLevel = '', exQuery = '';
    async function drop(x) { return call(Url + 'Unexclude', { level: x.level, target: x.target, kind: x.kind, value: x.value }).then(r => { const bad = r.results?.find(y => !y.ok); return bad ? { ok: false, message: A.why(bad.why) || r.message } : { ok: r.ok, message: r.ok ? 'Ausnahme entfernt.' : r.message }; }); }
    const without = 'Defender prüft dann dort wieder alles.';
    function edit(old) {
        const top = el('div'); let level = old?.level ?? (exclusions.all ? 'all' : 'customer'), target = old?.target ?? (level === 'all' ? null : targets.customers[0]?.id);
        const count = () => level === 'all' ? targets.devices.length : level === 'customer' ? targets.devices.filter(d => targets.sites.some(s => s.id === d.siteId && s.customerId === target)).length : level === 'site' ? targets.devices.filter(d => d.siteId === target).length : 1;
        const draw = () => top.replaceChildren(el('div', 'field', el('span', null, 'Gilt für'), old ? el('div', null, badge('outline', LevelName[level]), ' ', old.name ?? '') : el('div', 'df-lvl', ...picker(level, target, (l, t) => { level = l; target = t; draw(); }, exclusions.all ? Levels : Levels.slice(1)))), el('p', 'muted fine', level === 'device' ? '' : `Das sind gerade ${many(count(), 'Windows-Gerät', 'Windows-Geräte')}. Neue kommen von selbst dazu.`));
        draw();
        A.exclusion({
            title: old ? 'Ausnahme ändern' : 'Neue Ausnahme', old, top, note: true, count,
            async save(v) {
                try {
                    const r = await call(Url + 'Exclusion', { level, target, ...v, oldKind: old?.kind, oldValue: old?.value });
                    if (!r.ok) { window.bastionToast(r.message, 'error', 10000); return false; }
                    A.results(r); load(true); return true;
                } catch (e) { A.failed(e); return false; }
            },
        });
    }
    function exceptions() {
        const rows = exclusions.rows.filter(x => (!exLevel || x.level === exLevel) && window.bastionDom.finds(`${x.value} ${x.note ?? ''} ${x.name ?? ''} ${x.place ?? ''}`, exQuery));
        if (lists.exclusions) { lists.exclusions.set(rows); return; }
        const q = search('Ausnahme suchen …', () => { exQuery = q.input.value; exceptions(); }), level = select([['', 'Alle Ebenen'], ...Levels], exLevel), add = btn(I.plus, 'Neue Ausnahme …', '', () => edit());
        level.setAttribute('aria-label', 'Ebene'); level.addEventListener('change', () => { exLevel = level.value; exceptions(); }); add.hidden = !root.dataset.exclude;
        lists.exclusions = A.table('defender-exclusions', ['Ausgenommen', 'Art', 'Gilt für', 'Geräte', 'Einschätzung', 'Notiz', ''], rows, (x, bulk) => el('tr', null, x.change ? bulk.cell(`${x.level}|${x.target}|${x.kind}|${x.value}`, x.value, x) : bulk.cell(), cell(x.value, A.path(x.value)), cell(x.kindText, x.kindText),
            cell(`${LevelName[x.level]} ${x.name ?? ''}`.trim(), badge(x.level === 'all' ? 'info' : 'outline', LevelName[x.level]), x.name && ` ${x.name}`, x.place && el('small', 'pm-under muted', x.place)), cell(String(x.devices), x.devices.toLocaleString(bastionLang.numbers)), cell(x.rate, ...A.rating(x.tone, x.rate)), cell(x.note, x.note || ''),
            el('td', 'live-actions', iconButton(I.dots, 'Weitere Aktionen', b => A.menu(b, x.value, [x.change && { key: 'edit', icon: I.set, label: 'Ändern …', run: () => edit(x) }, x.change && { key: 'drop', icon: I.bin, label: 'Entfernen …', danger: true, run: async () => {
                if (!await window.bastionConfirm(`${x.devices === 1 ? '' : `Das betrifft ${x.devices} Geräte. `}${without}`, { title: 'Ausnahme entfernen?', ok: 'Entfernen', danger: true, items: [x.value] })) return;
                try { const r = await drop(x); window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 10000); } catch (e) { A.failed(e); } load(true);
            } }, A.copy(x.value)])))), 'Noch keine Ausnahmen. Defender prüft überall alles, außer was direkt am Gerät eingetragen ist.', { filtered: () => exLevel || exQuery, bulk: { one: 'Ausnahme', many: 'Ausnahmen', take: true, final: false, text: without, remove: drop, done: () => load(true) } });
        body.replaceChildren(el('div', 'vir-bar', q.node, level, el('span', 'remote-spacer'), add), el('section', 'card vir-card', lists.exclusions.box), notice('info-box', 'Ausnahmen aller Ebenen gelten zusammen. Ausnahmen, die nicht von hier kommen, lässt Bastion am Gerät stehen.'));
    }

    // ---- Funde ----
    const t = { q: '', state: '', customer: '' };
    const ctx = r => ({ id: r.device, name: r.deviceName, place: r.customer ?? 'Nicht zugeordnet', online: r.online, scan: r.scan, weaken: r.weaken, threat: r.threat, done: () => load(true) });
    function finds() {
        const rows = threats.rows.filter(r => window.bastionDom.finds(`${r.threat.name} ${r.threat.files.join(' ')} ${r.deviceName} ${r.customer ?? ''} ${r.threat.user ?? ''}`, t.q) && (A.isState(r.threat, 'allowed') ? P.has(t.state, r.threat.state) || P.has(t.state, 'allowed') : P.has(t.state, r.threat.state)) && P.has(t.customer, r.customer ?? 'Nicht zugeordnet'));
        if (lists.threats) { lists.threats.set(rows); return; }
        const q = search('Fund, Datei oder Gerät suchen …', () => { t.q = q.input.value; finds(); });
        const states = filter('Stand', Object.entries(A.Found).map(([k, [, x]]) => [k, x]), v => { t.state = v; finds(); }), customer = filter('Kunde', [...new Set(threats.rows.map(r => r.customer ?? 'Nicht zugeordnet'))].sort((a, b) => a.localeCompare(b, 'de')).map(c => [c, c]), v => { t.customer = v; finds(); });
        lists.threats = A.table('defender-threats', ['Gerät', 'Fund', 'Gefahr', 'Gefunden', 'Stand', 'Datei', ''], rows, (r, bulk) => {
            const x = r.threat, tr = el('tr', null, r.scan && mayClean && x.state === 'open' ? bulk.cell(`${r.device}|${x.id}`, `${x.name} auf ${r.deviceName}`, r) : bulk.cell(), cell(`${r.deviceName} ${r.customer ?? ''}`, host({ id: r.device, name: r.deviceName }), el('small', 'pm-under muted', r.customer ?? 'Nicht zugeordnet')), cell(x.name, A.label(x.name)),
                cell('', A.severity(x)), cell(stamp(x.foundUtc), stamp(x.foundUtc)), cell('', A.found(x)), cell(x.files.join(' '), A.path(x.files[0] ?? '–')), el('td', 'live-actions', iconButton(I.dots, 'Weitere Aktionen', b => A.menu(b, x.name, [{ key: 'open', icon: I.info, label: 'Einzelheiten', run: () => A.threatDetails(x, ctx(r)) }, ...A.threatActions(x, ctx(r))]))));
            tr.cells[3].dataset.filter = tr.cells[3].textContent; tr.cells[5].dataset.filter = A.states(x).map(s => s[1]).join(', ');
            tr.dataset.rowDetails = ''; tr.classList.add('vir-click');
            tr.addEventListener('click', e => { if (!e.target.closest('button, a, input, td.sel') && !e.ctrlKey && !e.metaKey && !String(getSelection())) A.threatDetails(x, ctx(r)); });
            return tr;
        }, 'Defender hat auf keinem Gerät etwas gefunden.', { filtered: () => t.q || t.state || t.customer, bulk: { one: 'Fund', many: 'Funde', actions: [{ label: 'Entfernen …', need: 'antivirus.scan.clean', run: list => A.removeThreats(list.map(ctx)) }] } });
        body.replaceChildren(el('section', 'card dev-filters', el('div', 'dev-row', q.node, states, customer)), el('section', 'card vir-card', lists.threats.box));
    }

    // ---- Laden ----
    async function loadTargets() { targets = await call(Url + 'Targets'); }
    async function show() {
        const wanted = location.hash.slice(1).split('/')[0], next = tabs.links.has(wanted) ? wanted : 'stand';
        if (next !== view) { lists = {}; view = next; tabs.open(view); if (view !== 'konfiguration') bar(0); body.replaceChildren(el('p', 'muted', 'Lade …')); }
        else if (view === 'konfiguration') { config(); return; }
        try {
            if (view === 'stand') { stand ??= await call(Url + 'Devices'); if (view === 'stand') state(); }
            else if (view === 'funde') { threats ??= await call(Url + 'Threats'); if (view === 'funde') finds(); }
            else { targets ?? await loadTargets(); if (view === 'ausnahmen') { exclusions ??= await call(Url + 'Exclusions'); if (view === 'ausnahmen') exceptions(); } else if (view === 'konfiguration') await config(); }
        } catch (e) { body.replaceChildren(el('p', 'muted', e.message)); }
    }
    /** Zahlen in den Reitern und der offene Reiter. force = auch ohne Unterschied neu zeichnen. */
    async function load(force) {
        const [a, b, c] = await Promise.all(['Devices', 'Threats', 'Exclusions'].map(h => call(Url + h)));
        const same = [['d', a], ['t', b], ['e', c]].map(([k, x]) => window.bastionFresh.same('defender-' + k, x));
        stand = a; threats = b; exclusions = c;
        tabs.count('funde', b.rows.filter(r => r.threat.state === 'open').length, 'bad'); tabs.count('ausnahmen', c.rows.length);
        if (view === 'stand' && (!same[0] || force === true)) state(); else if (view === 'funde' && (!same[1] || force === true)) finds(); else if (view === 'ausnahmen' && (!same[2] || force === true)) exceptions();
    }
    addEventListener('hashchange', show);
    show().then(() => load()).catch(() => { });
    window.bastionFresh.every(() => load(), { seconds: 20, busy: dirty });
})();
