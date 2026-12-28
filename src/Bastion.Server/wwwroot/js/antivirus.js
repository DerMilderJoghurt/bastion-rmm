// Bastion RMM – Reiter „Virenscanner“ am Gerät (ab 0.100.0): Übersicht, Funde, Einstellungen und Ausnahmen. Bausteine: defender-common.js.
(() => {
    'use strict';
    const root = document.querySelector('[data-antivirus]');
    if (!root) return;
    const { el, icon, button, call, field, select } = window.bastionDom, A = window.bastionAv, { I, badge, btn, notice, cell, stamp, ago, clock, many } = A;
    const id = root.dataset.antivirus, name = root.dataset.name, platform = root.dataset.platform, rights = new Set(root.dataset.rights.split(' ').filter(Boolean)), ops = new Set(root.dataset.ops.split(' ').filter(o => o.startsWith(A.Area + ':')).map(o => o.split(':')[1]));
    const windows = platform === 'windows', body = el('div', 'vir-body'), info = el('span', 'status vir-state', 'Lade …'), live = btn(I.again, 'Live abfragen', 'secondary small', () => load({ refresh: true }));
    const Views = [['uebersicht', 'Übersicht'], ['funde', 'Funde'], ['einstellungen', 'Einstellungen'], ['ausnahmen', 'Ausnahmen']], sub = A.tabs(Views, null, 'tabs sub vir-sub');
    sub.nav.append(el('span', 'remote-spacer'), info, live);
    root.replaceChildren(sub.nav, body);
    let data = null, view = '', editor = null, lists = {}, draft = null, asking = false;
    const base = () => ({ id, name, windows, online: data.online }), ctx = () => ({ ...base(), scan: ops.has('scan'), weaken: ops.has('allow'), done: () => load() });
    const dirty = () => (editor?.edits.size ?? 0) > 0;
    const bar = A.saveBar(root, save, () => { draft?.saved(); editor = null; draw(); });

    // ---- Übersicht ----
    const Marks = { active: ['ok', 'Schutz aktiv'], running: ['ok', 'Läuft'], passive: ['outline', 'Passiv'], off: ['outline', 'Aus'], demand: ['outline', 'Prüft nur auf Anfrage'], rest: ['warn', 'Vermutlich ein Rest'], missing: ['outline', 'Nicht installiert'] };
    const Cloud = { 0: 'Aus', 1: 'Einfach', 2: 'Erweitert' };
    function product(p) {
        const d = p.id === 'defender' ? data.state.defender : null, others = data.state.products.some(x => x !== p && (x.state === 'active' || x.state === 'running')), open = (data.state.threats ?? []).filter(t => t.state === 'open').length;
        // Ist Defender aus, ohne dass ein anderer schützt, ist das Gerät offen.
        const tone = p.state === 'active' || p.state === 'running' ? open && d || p.outdated ? 'warn' : p.realtime === false ? 'bad' : 'ok' : p.state === 'rest' ? 'warn' : p.state === 'off' && !others ? 'bad' : '';
        const mark = p.state === 'off' && d && others ? ['outline', 'Aus, ein anderer schützt'] : p.state === 'off' && !others ? ['bad', 'Aus'] : Marks[p.state] ?? ['outline', p.state];
        const facts = [], fact = (label, ...value) => facts.push(el('div', null, el('dt', null, label), el('dd', null, ...value)));
        if (d?.enabled) {
            fact('Definitionen', p.outdated ? badge('warn', 'Veraltet') : 'Aktuell', p.definitionsUtc ? `, vom ${stamp(p.definitionsUtc)}` : '');
            fact('Letzte Schnellprüfung', d.quickUtc ? stamp(d.quickUtc) : 'Noch nie'); fact('Letzte vollständige Prüfung', d.fullUtc ? stamp(d.fullUtc) : 'Noch nie');
            fact('Manipulationsschutz', d.tamper === null || d.tamper === undefined ? 'Nicht bekannt' : d.tamper ? 'An' : 'Aus');
            if (d.values.cloud !== undefined) fact('Cloudschutz', Cloud[d.values.cloud] ?? d.values.cloud);
            if (data.state.server && d.values.roles !== undefined) fact('Automatische Ausnahmen', d.values.roles === '1' ? 'An, passend zu den Serverrollen' : 'Aus');
            const link = el('a', null, many(open, 'offener Fund', 'offene Funde')); link.href = '#funde';
            fact('Offene Funde', open ? link : 'Keine');
        }
        for (const f of p.facts ?? []) fact(bastionSay(f.label), bastionSay(f.value));
        const right = el('div', 'vir-r', p.realtime === true ? badge('ok', 'Echtzeitschutz an') : p.realtime === false && p.state !== 'missing' && p.state !== 'rest' ? badge(others || p.state === 'demand' ? 'outline' : 'bad', d?.pausedUntil ? 'Echtzeitschutz auf Zeit aus' : 'Echtzeitschutz aus') : '',
            p.definitions || p.definitionsUtc ? el('small', 'muted', ['Definitionen', p.definitions, p.definitionsUtc && `· ${ago(p.definitionsUtc)}`].filter(Boolean).join(' ')) : '');
        const busy = data.state.scan && !data.state.scan.endedUtc, can = new Set(p.can ?? []), foot = el('div', 'vir-foot', el('span', 'muted fine vir-source', icon(I.info), ` Erkannt über: ${p.source || 'nicht bekannt'}`), el('span', 'remote-spacer'));
        const start = (op, order) => async b => { b.disabled = true; const r = await A.act(id, op, { ...order, product: p.id, name: p.name }); b.disabled = false; if (r.ok) load({ refresh: data.online }); };
        if (can.has('update') && ops.has('update')) foot.append(btn(I.again, 'Definitionen aktualisieren', 'secondary', start('update', { kind: 'update' })));
        const scan = ops.has('scan'), pausable = d && ops.has('pause') && d.enabled && p.realtime;
        if (can.has('scan') && (scan || d && ops.has('offline') || pausable)) {
            const quick = btn(I.play, d ? 'Schnellprüfung' : 'Prüfung starten', '', start('scan', { kind: 'quick' })), more = el('button', 'button secondary icon-only', icon(I.down));
            quick.disabled = busy; more.type = 'button'; more.setAttribute('aria-label', 'Weitere Prüfungen'); more.dataset.tip = 'Weitere Prüfungen';
            more.addEventListener('click', e => A.menu(more, p.name, [
                ...(e.detail ? [] : [scan && { key: 'quick', icon: I.play, label: d ? 'Schnellprüfung' : 'Prüfung starten', off: busy && 'Es läuft schon eine Prüfung.', run: () => quick.click() }, can.has('update') && ops.has('update') && { key: 'update', icon: I.again, label: 'Definitionen aktualisieren', run: () => start('update', { kind: 'update' })(more) }]),
                scan && { key: 'full', icon: I.glass, label: 'Vollständige Prüfung', off: busy && 'Es läuft schon eine Prüfung.', run: async () => { if (await window.bastionConfirm(`${name} prüft dann alle Laufwerke. Das dauert oft Stunden und kann das Gerät bremsen.`, { title: 'Vollständige Prüfung starten?', ok: 'Prüfung starten' })) start('scan', { kind: 'full' })(more); } },
                scan && { key: 'path', icon: I.folder, label: 'Ordner oder Datei prüfen …', off: busy && 'Es läuft schon eine Prüfung.', run: () => A.scanPath(base(), p, () => load({ refresh: data.online })) },
                d && ops.has('offline') && { key: 'offline', icon: I.power, label: 'Prüfung beim Neustart …', danger: true, off: data.offlineNever ? bastionSay(data.offlineNever) : !data.online && 'Das Gerät ist offline.', run: async () => { const yes = await window.bastionConfirm(`${name} startet sofort neu und prüft vor dem Start von Windows. Das dauert bis zu 15 Minuten. Wer gerade angemeldet ist, verliert nicht gespeicherte Arbeit.` + (data.offline ? `\n\n${bastionSay(data.offline.text)}` : ''), { title: 'Jetzt neu starten und prüfen?', ok: 'Neu starten und prüfen', danger: true, check: data.offline?.suspend && { label: 'BitLocker für diesen Neustart anhalten', hint: 'Dann fragt Windows nicht nach dem Schlüssel. Das Laufwerk lässt sich in dieser Zeit ohne Schlüssel lesen, danach läuft der Schutz von selbst weiter.' } }); if (yes) start('offline', data.offline ? { bitLockerChecked: true, suspendBitLocker: yes.checked === true } : {})(more); } },
                pausable && null, pausable && { key: 'pause', icon: I.no, label: 'Echtzeitschutz auf Zeit ausschalten …', danger: true, off: d.locks?.realtime ? 'Der Manipulationsschutz oder eine Richtlinie hält ihn fest.' : !data.online && 'Das Gerät ist offline.', run: () => pause() },
            ]));
            foot.append(...scan ? [quick, more] : [more]);
        }
        const last = data.state.scan?.endedUtc && data.state.scan.product === p.name ? data.state.scan : null;
        const card = el('article', `vir-prod ${tone}`, el('div', 'vir-top', el('span', `vir-i ${tone}`, icon(tone === 'ok' ? I.ok : tone === 'bad' ? I.no : I.bug)), el('div', 'vir-h', el('h3', null, p.name, ' ', badge(...mark)), el('p', 'muted', [p.maker, p.version && `Version ${p.version}`].filter(Boolean).join(' · ') || 'Hersteller nicht bekannt')), right),
            p.why && notice(p.state === 'rest' || tone === 'bad' ? 'warn-box' : 'info-box', bastionSay(p.why)),
            last && notice(last.ok ? 'info-box' : 'warn-box', el('strong', null, `${Kinds[last.kind] ?? Kinds.quick} vom ${stamp(last.startedUtc)}: `), bastionSay(last.result || 'Beendet.')), facts.length > 0 && el('dl', 'vir-kv', ...facts), foot);
        A.rightClick(card, () => foot.querySelector('.icon-only'));
        return card;
    }
    const Kinds = { quick: 'Schnellprüfung', full: 'Vollständige Prüfung', path: 'Prüfung eines Ordners', update: 'Aktualisierung der Definitionen', offline: 'Prüfung beim Neustart' };
    function notes() {
        const s = data.state, d = s?.defender, out = [];
        if (data.message) out.push(notice('error-box', data.message));
        if (data.old) out.push(notice('info-box', el('strong', null, `Alles zu Virenscannern braucht Agent ${data.old} oder neuer. `), `Hier läuft Agent ${data.version || 'nicht bekannt'}.${windows ? ' Ausnahmen in Defender kannst du schon jetzt ansehen und ändern.' : ''}`));
        else if (!data.online) out.push(notice('info-box', `Das Gerät ist offline. Du siehst den Stand vom ${stamp(data.at)}, Änderungen kommen beim nächsten Verbinden an.`));
        if (s?.scan && !s.scan.endedUtc) {
            const stop = s.scan.product === 'Microsoft Defender' && s.scan.kind !== 'update' && ops.has('cancel') && btn(I.stop, 'Abbrechen', 'secondary small', async b => { b.disabled = true; await A.act(id, 'cancel'); load({ refresh: true }); });
            out.push(el('div', 'notice info-box vir-note vir-run', el('i', 'vir-spin'), el('span', null, el('strong', null, `${Kinds[s.scan.kind] ?? Kinds.quick} läuft`), ` seit ${clock(s.scan.startedUtc)}, ${s.scan.product}${s.scan.path ? `: ${s.scan.path}` : ''}`), stop));
        }
        if (d?.pausedUntil) out.push(el('div', 'notice error-box vir-note vir-run', el('span', null, el('strong', null, 'Der Echtzeitschutz ist aus. '), `Der Agent schaltet ihn um ${clock(d.pausedUntil)} von selbst wieder ein, auch ohne Verbindung.`), ops.has('resume') && btn(I.ok, 'Jetzt wieder einschalten', 'small', async b => { b.disabled = true; await A.act(id, 'resume'); load(); })));
        if (d?.restart) out.push(notice('warn-box', 'Defender braucht einen Neustart, um einen Fund ganz zu entfernen.'));
        return out;
    }
    function overview() {
        const s = data.state, out = notes();
        if (!s) return [...out, data.old ? '' : nothing('Noch kein Stand', data.online ? 'Dieses Gerät hat noch nichts zu seinen Virenscannern gemeldet.' : 'Das Gerät ist offline und hat noch nichts zu seinen Virenscannern gemeldet.')];
        if (s.doubled) out.push(notice('warn-box', el('strong', null, 'Zwei Virenscanner prüfen gleichzeitig. '), `Windows Server schaltet Defender nicht von selbst ab, wenn ein anderer dazukommt. Das kann das Gerät bremsen. Soll nur ${s.doubled} schützen, entferne das Defender-Feature im Server-Manager (mit Neustart).`));
        const v = data.verdict, text = v.gaps.filter(g => g.why !== 'wait').map(g => { const [kind, ...rest] = g.key.split('|'); return `${A.byKey.get(kind)?.title ?? rest.join('|')}: ${bastionSay(A.why(g.why))}`; });
        if (v.state === 'drift' || v.state === 'wait' && text.length) out.push(notice('warn-box', el('strong', null, `${v.done} von ${v.total} Vorgaben gelten hier. `), el('ul', 'vir-gaps', ...text.map(t => el('li', null, t))), rights.has('set') && data.online && button('Noch einmal versuchen', 'secondary small', apply)));
        else if (v.state === 'wait') out.push(notice('info-box', `${v.done} von ${v.total} Vorgaben gelten schon, der Rest wird ${data.online ? 'gerade' : 'beim nächsten Verbinden'} gesetzt.`));
        else if (v.state === 'skipped') out.push(notice('info-box', `Vorgaben aus „Windows Defender“ lässt Bastion hier aus: ${bastionSay(v.reason)}.`));
        // Eine Liste ohne Schutz soll nicht nach „alles gut“ aussehen.
        if (!s.products.some(p => p.state !== 'missing')) out.push(nothing('Kein Virenscanner erkannt', 'Das heißt nicht sicher, dass keiner da ist. Bastion hat an diesen Stellen gesucht:', s.searched));
        else out.push(el('div', 'vir-list', ...s.products.map(product)));
        if (platform === 'linux' && !s.products.some(p => p.state === 'active' || p.state === 'running')) out.push(notice('info-box', 'Viele Linux-Server haben absichtlich keinen Virenscanner mit Echtzeitschutz. Bastion zeigt das neutral und nicht als Fehler.'));
        return out;
    }
    const nothing = (title, text, list) => el('section', 'card vir-empty', el('span', null, icon(I.bug)), el('h2', null, title), el('p', 'muted', text), list?.length > 0 && el('ul', null, ...list.map(x => el('li', null, bastionSay(x)))), data.online && !data.old && btn(I.again, 'Jetzt live abfragen', 'secondary', () => load({ refresh: true })));
    async function apply(b) {
        b.disabled = true;
        try { A.results(await call('/security/defender?handler=Apply', { target: id })); } catch (e) { A.failed(e); }
        load();
    }

    // ---- Funde ----
    function threats() {
        const s = data.state, items = s?.threats ?? [], open = items.filter(t => t.state === 'open').length;
        const clean = btn(I.bin, 'Offene Funde entfernen …', 'secondary', () => A.removeThreats([ctx()]));
        clean.hidden = !open || !ops.has('remove');
        if (lists.threats) lists.threats.set(items);
        else lists.threats = A.table('vir-threats', ['Fund', 'Gefahr', 'Gefunden', 'Stand', 'Datei', 'Benutzer', ''], items, t => {
            const more = window.bastionDom.iconButton(I.dots, 'Weitere Aktionen', b => A.menu(b, t.name, [{ key: 'open', icon: I.info, label: 'Einzelheiten', run: () => A.threatDetails(t, ctx()) }, ...A.threatActions(t, ctx())])), tr = el('tr', null, cell(t.name, A.label(t.name)), cell(null, A.severity(t)), cell(stamp(t.foundUtc), stamp(t.foundUtc)), cell(null, A.found(t)),
                cell(t.files.join(' '), A.path(t.files[0] ?? '–'), t.files.length > 1 && el('small', 'muted block', many(t.files.length - 1, 'weitere Datei', 'weitere Dateien'))), cell(t.user, t.user || '–'), el('td', 'live-actions', more));
            tr.cells[1].dataset.filter = tr.cells[1].textContent; tr.cells[3].dataset.filter = A.states(t).map(x => x[1]).join(', ');
            tr.dataset.rowDetails = ''; tr.classList.add('vir-click');
            tr.addEventListener('click', e => { if (!e.target.closest('button, a, input') && !String(getSelection())) A.threatDetails(t, ctx()); });
            return tr;
        }, s ? 'Defender hat auf diesem Gerät noch nichts gefunden.' : 'Dieses Gerät hat noch nichts gemeldet.');
        return [...notes(), el('div', 'vir-bar', el('p', 'muted fine', 'Funde von Microsoft Defender. Was andere Virenscanner finden, steht nur in deren Programm oder Konsole.'), el('span', 'remote-spacer'), clean), el('section', 'card vir-card', lists.threats.box)];
    }

    // ---- Einstellungen ----
    function settings() {
        const d = data.state?.defender, out = notes();
        if (!d?.enabled) return [...out, nothing('Hier gibt es gerade nichts einzustellen', data.state ? `${bastionSay(data.verdict.reason) || 'Defender ist auf diesem Gerät aus'}. Einstellen lässt er sich, sobald er wieder schützt.` : 'Dieses Gerät hat noch nichts gemeldet.')];
        const locks = Object.values(d.locks ?? {}), held = locks.filter(l => l !== 'tamper').length, page = el('a', null, 'Sicherheit › Windows Defender');
        page.href = '/security/defender#konfiguration';
        out.push(notice('info-box', 'Vorgaben kommen aus ', page, '. Was du hier änderst, gilt als eigener Wert nur für dieses Gerät und geht der Vorgabe vor.'));
        if (held) out.push(notice('info-box', el('strong', null, `Eine Gruppenrichtlinie oder Intune gibt ${many(held, 'Einstellung', 'Einstellungen')} vor. `), 'Du siehst sie hier, ändern kannst du sie nur dort.'));
        if (d.tamper) out.push(notice('info-box', el('strong', null, 'Der Manipulationsschutz ist an. '), 'Er hält die wichtigsten Schutzfunktionen fest, auch gegenüber Bastion. Einschalten geht immer, ausschalten lassen sie sich erst, wenn der Manipulationsschutz am Gerät oder über Intune aus ist.'));
        const own = {};
        for (const [k, v] of Object.entries(data.plan)) if (v.level === 'device') own[k] = v.value;
        const kept = editor?.values();
        editor = A.settings({ device: true, own, above: data.above, now: d.values, locks: d.locks ?? {}, gaps: Object.fromEntries(data.verdict.gaps.map(g => [g.key, g.why])), server: data.state.server, change: rights.has('set'), changed });
        if (kept) editor.load(kept);
        const host = el('div');
        if (!draft) { draft = window.bastionDraft({ key: `antivirus:${id}`, base: own, isDirty: dirty, read: () => editor?.values() ?? {}, apply: v => editor.load(v) }); setTimeout(() => draft.offer(host)); }
        return [...out, host, editor.node];
    }
    function changed() { bar(view === 'einstellungen' ? editor.edits.size : 0); draft?.changed(); }
    /** Fragt, wie lange der Echtzeitschutz aus sein soll. Ergibt { minutes, reason }, 0 = bis auf Weiteres. */
    async function askPause() {
        const d = select([['60', '1 Stunde, dann wieder an'], ['15', '15 Minuten, dann wieder an'], ['240', '4 Stunden, dann wieder an'], ['480', '8 Stunden, dann wieder an'], ...(rights.has('set') ? [['0', 'Bis ich ihn wieder einschalte']] : [])], '60'), hint = el('small', 'muted'), show = () => { hint.textContent = d.value === '0' ? 'Er bleibt aus, als eigener Wert dieses Geräts.' : 'Der Agent schaltet ihn selbst wieder ein, auch ohne Verbindung.'; };
        const box = field('Wie lange?', d); box.append(hint); d.addEventListener('change', show); show();
        const reason = await A.reason('Echtzeitschutz ausschalten?', 'Schutz ausschalten', el('p', null, el('strong', null, name), ' ist danach nicht mehr vor Schadsoftware geschützt. Dateien prüft Defender nur noch, wenn du es von Hand startest.'), box);
        return reason ? { minutes: Number(d.value), reason } : null;
    }
    async function pause() {
        const p = await askPause();
        if (!p) return;
        if (p.minutes) await A.act(id, 'pause', p); else await A.saveRule('device', id, { realtime: '0' }, { name, reason: p.reason });
        load();
    }
    async function save() {
        if (!editor.valid()) return;
        const values = editor.values();
        let reason;
        if (values.realtime === '0' && data.state.defender.values.realtime === '1') {
            const p = await askPause();
            if (!p) return;
            reason = p.reason;
            if (p.minutes) {
                // Auf Zeit ist es kein eigener Wert, sonst bliebe der Schutz danach aus.
                if (!(await A.act(id, 'pause', p)).ok) return;
                delete values.realtime;
            }
        }
        if (Object.keys(values).length && !await A.saveRule('device', id, values, { name, reason })) { if (!('realtime' in values)) editor.drop('realtime'); load(); return; }
        draft?.saved(); editor = null;
        await load();
    }

    // ---- Ausnahmen ----
    const locked = r => !r.kind || !(r.own || !r.level && r.origin === 'Dieses Gerät');
    async function drop(r) {
        if (data.old) return A.act(id, 'delete', { kind: r.kind, value: r.value }, { quiet: true, area: 'sys.defender' });
        const x = await call('/security/defender?handler=Unexclude', { level: 'device', target: id, kind: r.kind, value: r.value }), bad = x.results?.find(y => !y.ok);
        return bad ? { ok: false, message: A.why(bad.why) || x.message } : { ok: x.ok, message: x.saved && x.ok && !x.results?.length ? x.message : x.ok ? 'Ausnahme entfernt.' : x.message };
    }
    const without = 'Defender prüft dann dort wieder alles.';
    function edit(old) {
        A.exclusion({
            title: old ? `Ausnahme auf ${name} ändern` : `Neue Ausnahme auf ${name}`, old, device: base(), note: !data.old, top: !data.online ? notice('info-box', 'Das Gerät ist offline, die Ausnahme kommt beim nächsten Verbinden an.') : null,
            async save(v) {
                if (data.old) { const r = await A.act(id, 'save', { kind: v.kind, value: v.value }, { area: 'sys.defender' }); if (r.ok) load(); return r.ok; }
                try {
                    const r = await call('/security/defender?handler=Exclusion', { level: 'device', target: id, ...v, oldKind: old?.level ? old.kind : null, oldValue: old?.level ? old.value : null });
                    if (!r.ok) { window.bastionToast(r.message, 'error', 10000); return false; }
                    A.results(r); load(); return true;
                } catch (e) { A.failed(e); return false; }
            },
        });
    }
    function exclusions() {
        const can = rights.has('exclude'), add = btn(I.plus, 'Neue Ausnahme …', '', () => edit());
        add.hidden = !can;
        if (lists.exclusions) lists.exclusions.set(data.exclusions);
        else lists.exclusions = A.table('vir-exclusions', ['Ausgenommen', 'Art', 'Einschätzung', 'Festgelegt durch', 'Notiz', ''], data.exclusions, (r, bulk) => {
            const mine = can && !locked(r), key = `${r.kindText}|${r.value}`, menu = window.bastionDom.iconButton(I.dots, 'Weitere Aktionen', b => A.menu(b, r.value, [
                mine && r.level && !data.old && { key: 'edit', icon: I.set, label: 'Ändern …', run: () => edit(r) },
                mine && { key: 'drop', icon: I.bin, label: 'Entfernen …', danger: true, run: async () => {
                    if (!await window.bastionConfirm(`Diese Ausnahme von ${name} entfernen? ${without}`, { title: 'Ausnahme entfernen', ok: 'Entfernen', danger: true, items: [r.value] })) return;
                    try { const x = await drop(r); window.bastionToast(x.message, x.ok ? 'ok' : 'error', x.ok ? 5000 : 10000); } catch (e) { A.failed(e); } load();
                } },
                A.copy(r.value), !mine && r.level && { key: 'rule', icon: I.link, label: 'Vorgabe öffnen', run: () => { location.href = '/security/defender#ausnahmen'; } },
            ]));
            return el('tr', null, mine ? bulk.cell(key, r.value, r) : bulk.cell(), cell(r.value, A.path(r.value), r.waits && badge('info', 'Wird noch gesetzt', 'vir-gap')), cell(r.kindText, r.kindText), cell(r.rate, ...(r.kind ? A.rating(r.tone, r.rate) : ['–'])),
                cell(r.origin, !r.own && r.origin !== 'Dieses Gerät' && el('span', 'vir-by', icon(I.lock)), r.origin || '–'), cell(r.note, r.note || ''), el('td', 'live-actions', menu));
        }, 'Defender prüft hier alles, es gibt keine Ausnahmen.', { bulk: { one: 'Ausnahme', many: 'Ausnahmen', take: true, final: false, text: without, remove: drop, done: () => load() } });
        return [...notes(), el('div', 'vir-bar', el('p', 'muted fine', 'Ausnahmen aller Ebenen gelten zusammen. Was nicht von Bastion kommt, bleibt am Gerät stehen, bis du es hier entfernst.'), el('span', 'remote-spacer'), add), el('section', 'card vir-card', lists.exclusions.box)];
    }

    // ---- Zeichnen ----
    const Draw = { uebersicht: overview, funde: threats, einstellungen: settings, ausnahmen: exclusions };
    const allowed = key => key === 'uebersicht' || windows && (key === 'ausnahmen' ? data?.exclusions.length || data?.state?.defender || data?.old : data?.state?.defender);
    function draw() {
        // Nur eigene Bereiche: Draw['constructor'] gäbe es sonst auch.
        view = Object.keys(Draw).find(k => k === location.hash.slice(1) && allowed(k)) ?? 'uebersicht'; sub.open(view);
        for (const [key, a] of sub.links) a.hidden = !allowed(key);
        const open = (data.state?.threats ?? []).filter(t => t.state === 'open').length;
        sub.count('funde', open, 'bad'); sub.count('ausnahmen', data.exclusions.length);
        info.textContent = data.at ? `Stand ${stamp(data.at)}` : 'Noch kein Stand'; live.disabled = asking || !data.online || !!data.old;
        body.replaceChildren(...Draw[view]().filter(Boolean));
        bar(view === 'einstellungen' && editor ? editor.edits.size : 0);
    }
    async function load({ refresh, quiet } = {}) {
        if (refresh) { asking = true; live.disabled = true; info.textContent = 'Frage das Gerät …'; }
        try {
            const next = await call(`/devices/${id}?handler=Antivirus${refresh ? '&refresh=true' : ''}`);
            if (window.bastionFresh.same(root, next) && quiet) return;
            data = next;
        } catch (e) { if (!data) body.replaceChildren(el('p', 'muted', e.message)); else if (!quiet) A.failed(e); return; }
        finally { if (refresh) asking = false; }
        draw();
    }
    addEventListener('hashchange', () => { if (data) draw(); });
    load();
    // Läuft eine Prüfung, fragt Bastion öfter nach, sonst genügt der gespeicherte Stand.
    const running = () => data?.online && data.state?.scan && !data.state.scan.endedUtc;
    window.bastionFresh.every(() => load({ quiet: true, refresh: running() }), { seconds: () => running() ? 15 : 20, busy: dirty });
})();
