// „Entra Connect“ im Reiter „Serverrollen“ (ab 0.103.0): Zustand, Fehler und Läufe von Entra Connect und Entra Cloud Sync.
// Der Änderungsabgleich startet direkt, der vollständige fragt nach. Die Löschbremse von Entra Connect hebt Bastion nie auf.
(() => {
    'use strict';
    const root = document.querySelector('[data-entra]');
    if (!root) return;
    const Page = root.dataset.base, { el, icon, iconButton, copy } = window.bastionDom, kit = window.bastionAdKit(Page), { I, raw, act, badge, name, link, when, facts, card, notice, blank, grid, item } = kit;
    const sync = window.bastionMay('entra.control.sync'), onOff = window.bastionMay('entra.control.switch'), can = root.dataset.can.includes('control') && (sync || onOff), main = root.querySelector('[data-entra-main]'), nav = root.querySelector('[data-entra-nav]'), off = window.bastionMenu.off, Offline = 'Dafür muss der Server online sein';
    const num = n => n.toLocaleString(bastionLang.numbers), clock = iso => new Date(iso).toLocaleTimeString(bastionLang.dates, { hour: '2-digit', minute: '2-digit' });
    let data = null, online = root.dataset.online === '1', drawn = null, turn = 0;
    const tab = () => { const t = new URLSearchParams(location.search).get('entra'); return ['err', 'run'].includes(t) ? t : 'ov'; };
    const href = t => `${Page}?tab=entra${t === 'ov' ? '' : '&entra=' + t}`;
    function go(t) { history.pushState(null, '', href(t)); paint(); }
    nav.addEventListener('click', e => { const a = e.target.closest('[data-entra-tab]'); if (!a || e.button || e.ctrlKey || e.metaKey || e.shiftKey) return; e.preventDefault(); go(a.dataset.entraTab); });
    addEventListener('popstate', () => { if (new URLSearchParams(location.search).get('tab') === 'entra') paint(); });

    const stand = window.bastionStand({ root, setState: (text, kind) => { const s = root.querySelector('[data-live-state]'); s.textContent = text; s.className = 'status ' + (kind || ''); }, load });
    async function load(live) {
        const mine = ++turn;
        if (live) { const p = await kit.post('AdLive', { kind: 'entra.state' }); if (!p.ok) window.bastionToast(p.message, 'error', 9000); }
        const r = await kit.ask('Entra');
        if (mine !== turn || !live && data && r.ok && window.bastionFresh.busy()) return;
        if (!r.ok && !r.empty) { if (live || !data) { window.bastionToast(r.message, 'error'); if (!data) main.replaceChildren(blank('warn', 'Das ließ sich nicht laden', r.message)); } return; }
        online = r.online !== false;
        const show = stand.show(live && r.ok ? { ...r, live: true } : r);
        if (!r.ok) { data = null; main.replaceChildren(blank('cloud', 'Noch keine Daten', r.message)); return; }
        if (!show && data) return;
        data = { ...r.data, at: r.at, error: r.error }; paint();
        clearTimeout(soon);
        // Läuft gerade einer, sieht Bastion nach einer Weile wieder nach.
        if (data.running && online && can) soon = setTimeout(() => { if (!document.hidden) stand.refresh(); }, 20000);
    }
    let soon = 0;

    // ---- Steuern ----
    async function send(op, button) {
        if (button) button.disabled = true;
        const r = await kit.post('Entra', { op });
        window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? undefined : 10000);
        if (button) button.disabled = false;
        if (r.ok) { await new Promise(done => setTimeout(done, 2500)); stand.refresh(); }
    }
    const full = async () => { if (await window.bastionConfirm('Entra Connect liest dann alles neu ein, nicht nur die Änderungen. Bei großen Domänen dauert das Stunden, und so lange läuft kein normaler Abgleich. Nötig ist das nur nach geänderten Regeln oder einem Fehler. Sonst reicht „Jetzt abgleichen“.', { title: 'Vollständig abgleichen?', ok: 'Vollständig abgleichen' })) send('full'); };
    const pause = async () => { if (await window.bastionConfirm('Danach kommt nichts mehr in Entra an, bis du den Abgleich wieder einschaltest: keine neuen Benutzer, keine Änderungen an Gruppen. Kennwörter überträgt Entra Connect weiter.', { title: 'Abgleich anhalten?', ok: 'Anhalten', danger: true })) send('off'); };
    const cancel = async () => { if (await window.bastionConfirm('Was schon übertragen ist, bleibt. Der nächste Abgleich macht dort weiter.', { title: 'Laufenden Abgleich abbrechen?', ok: 'Abbrechen', danger: true })) send('stop'); };
    const wait = () => online ? data.control ? '' : 'Das geht gerade nicht, siehe Auffälligkeiten' : Offline;
    const controls = () => [(data.running ? !onOff ? '' : item('stop', I.x, 'Laufenden Abgleich abbrechen …', off(online ? '' : Offline)) : !sync ? '' : item('delta', I.sync, 'Jetzt abgleichen', off(wait()))) + (sync ? item('full', I.again, 'Vollständig abgleichen …', off(data.running ? 'Es läuft gerade ein Abgleich' : wait())) : ''), !onOff ? '' : data.enabled === false ? item('on', I.on, 'Abgleich wieder einschalten', off(online ? '' : Offline)) : item('off', I.off, 'Abgleich anhalten …', off(online ? '' : Offline))];
    const run = a => ({ delta: () => send('delta'), full, stop: cancel, on: () => send('on'), off: pause, copy: () => copy(data.version ?? '') })[a]();
    const menu = (x, y) => window.bastionMenu(x, y, data.kind === 'cloud' ? 'Entra Cloud Sync' : 'Microsoft Entra Connect', [...can && data.kind === 'connect' && !data.staging ? controls() : [], data.version ? item('copy', I.copy, 'Version kopieren') : ''], run);

    // ---- Übersicht ----
    const box = el('article', 'card ad-prod'), list = el('div'), over = el('div', 'ad-view', box, list);
    box.addEventListener('contextmenu', e => { if (e.shiftKey || e.target.closest('a, input') || !data) return; e.preventDefault(); menu(e.clientX, e.clientY); });
    const Services = { running: 'läuft', stopped: 'angehalten', missing: 'fehlt' };
    function overview() {
        const d = data, cloud = d.kind === 'cloud', tone = d.state.tone === 'outline' ? '' : d.issues.some(i => i.tone === 'bad') ? 'bad' : d.issues.length ? 'warn' : d.state.tone, small = el('p', 'muted');
        small.append(...d.domains.length ? [raw('span', null, d.domains.join(', ')), ...d.tenant ? [` mit ${d.tenant}`] : [], ' · '] : [], d.version ? `Version ${d.version}` : 'Version unbekannt');
        box.className = 'card ad-prod ' + tone;
        const right = cloud ? null : el('div', 'ad-r', d.last && badge({ tone: d.last.mark.tone, text: `Zuletzt am ${when(d.last.start)}, ${d.last.mark.text}` }), d.running ? el('small', 'muted', 'Läuft gerade …') : d.next && d.enabled !== false && !d.staging && el('small', 'muted', `Nächster Abgleich um ${clock(d.next)}`));
        const rows = cloud ? [['Dienst', d.service === 'running' ? d.since ? `Läuft seit ${when(d.since)}` : 'Läuft' : 'Läuft nicht']] : [
            ['Abstand', d.enabled === false ? 'Angehalten' : d.everyMinutes ? d.everyMinutes === 1 ? 'Jede Minute' : `Alle ${d.everyMinutes} Minuten` : null],
            ['Kennwörter', d.passwordSync === null ? null : !d.passwordSync ? 'Werden nicht übertragen' : d.passwordUtc ? `Werden übertragen, zuletzt am ${when(d.passwordUtc)}` : 'Werden übertragen'],
            ['Abgeglichen', d.objects === null ? null : d.objects === 1 ? '1 Objekt' : `${num(d.objects)} Objekte`],
            ['Fehler', d.errors.length ? link(href('err'), d.errors.length === 1 ? '1 Objekt' : `${num(d.errors.length)} Objekte`) : 'Keine'],
            ['Art', d.staging === null ? null : d.staging ? 'Zweiter Server zur Reserve (Staging)' : 'Aktiver Server, kein Staging'],
            ['Anmeldung bei Entra', d.appSignIn === null ? null : d.appSignIn ? 'Über eine App' : 'Noch über ein Konto statt über eine App'],
            ['Dienst', d.service === 'running' && d.since ? `ADSync läuft seit ${when(d.since)}` : `ADSync ${Services[d.service] ?? Services.stopped}`],
            ['Datenbank', d.database && raw('span', null, d.databaseMb ? /localdb/i.test(d.database) ? `LocalDB, ${(d.databaseMb / 1024).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} GB / 10 GB` : `${d.database}, ${(d.databaseMb / 1024).toLocaleString(bastionLang.numbers, { maximumFractionDigits: 1 })} GB` : d.database)]];
        const foot = [];
        if (can && !cloud && !d.staging) {
            const main1 = d.running ? act('x', 'Abbrechen …', 'secondary', cancel) : act('sync', 'Jetzt abgleichen', '', () => send('delta', main1)), rest = iconButton(I.dots, 'Weitere Aktionen', () => { const at = rest.getBoundingClientRect(); menu(at.left, at.bottom + 4); }), stop = d.enabled === false ? act('on', 'Wieder einschalten', 'secondary', () => send('on', stop)) : act('off', 'Abgleich anhalten …', 'secondary', pause);
            const lock = (b, why) => { if (why) { b.disabled = true; b.dataset.tip = why; } };
            lock(main1, d.running ? online ? '' : Offline : wait()); lock(stop, online ? '' : Offline);
            foot.push(el('div', 'ad-foot', el('span', 'remote-spacer'), onOff && stop, (d.running ? onOff : sync) && main1, rest));
        }
        box.replaceChildren(el('div', 'ad-top1', el('span', 'ad-i ' + (d.state.tone === 'outline' ? '' : d.state.tone), icon(I.cloud)), el('div', 'ad-h', el('h3', null, cloud ? 'Entra Cloud Sync' : 'Microsoft Entra Connect', badge(d.state), d.old && badge({ tone: 'warn', text: 'Update nötig' })), small), right), facts(rows), ...foot);
        const say = cloud ? notice('info', null, 'Die kleinere Variante, nur mit einem Agent. Abgleich und Fehler stehen nur im Entra-Portal, Bastion zeigt hier Dienst und Version.') : d.staging ? notice('info', null, 'Zweiter Server zur Reserve: liest mit, überträgt aber nichts. Das ist so gewollt und kein Fehler.') : null;
        const extra = !cloud && d.cloud ? notice('info', 'Auf diesem Server läuft auch der Agent von Entra Cloud Sync.', 'Dessen Abgleich und Fehler stehen nur im Entra-Portal.') : null;
        list.replaceChildren(...[say, extra, d.issues.length ? card('Auffälligkeiten', null, kit.issues(d.issues, go)) : !say && card('Auffälligkeiten', null, el('p', 'ad-fine', icon(I.check), 'Alles in Ordnung. Bastion hat nichts gefunden.'))].filter(Boolean));
        return over;
    }

    // ---- Fehler ----
    const inAd = e => data.directory && e.objectId ? `/devices/${data.directory}?tab=ad&ad=dir&folder=${e.objectId}&item=${e.objectId}` : null;
    function details(e) {
        window.bastionDetails(e.name, [{ title: '', facts: [['Objekt', e.name], ['Konto', e.account], ['Was los ist', [e.title, e.text].filter(Boolean).join('. ')], ['Was hilft', e.help], ['Seit', when(e.since)], ['Fehler bei Microsoft', e.code, 1], ['Meldung', e.raw, 1]].filter(f => f[1]).map(([n, value, mono]) => ({ name: n, value, mono: !!mono, badge: '' })) }]);
    }
    const errors = grid('entra-errors', {
        id: e => e.id, title: e => e.name, one: 'Objekt', many: 'Objekte', none: 'Alles kommt in Entra an.', open: details,
        menu: ([e], x, y) => window.bastionMenu(x, y, e.name, [item('show', I.info, 'Einzelheiten') + (inAd(e) ? item('ad', I.dir, 'Im AD öffnen') + item('tab', I.tab, 'Im AD in neuem Tab öffnen') : ''), item('copy', I.copy, 'Fehler kopieren')], a => a === 'show' ? details(e) : a === 'ad' ? location.assign(inAd(e)) : a === 'tab' ? open(inAd(e), '_blank', 'noopener') : copy([e.name, e.account, e.code, e.raw].filter(Boolean).join('\n'))),
        cols: [{ t: 'Objekt', k: 'name', v: e => e.name, c: e => name(e.kind, e.name, e.account) }, { t: 'Was los ist', k: 'title', v: e => e.title, f: e => e.title, c: e => el('span', 'ad-two-lines', el('strong', null, e.title), e.text && el('small', 'muted', e.text)) }, { t: 'Was hilft', k: 'help', v: e => e.help, c: e => e.help }, { t: 'Seit', k: 'since', v: e => e.since ?? '', kind: 'date', c: e => when(e.since) },
            { act: true, c: e => { const to = inAd(e); if (!to) return null; const a = el('a', 'button secondary small', icon(I.dir), el('span', null, 'Im AD öffnen')); a.href = to; return a; } }],
    });

    // ---- Läufe ----
    const long = r => { if (!r.end) return ''; const s = Math.max(0, Math.round((new Date(r.end) - new Date(r.start)) / 1000)), h = Math.floor(s / 3600), m = Math.floor(s % 3600 / 60); return h ? `${h} h ${m} min` : m ? `${m} min ${s % 60} s` : `${s} s`; };
    const kind = r => r.full ? 'Vollständig' : 'Nur Änderungen';
    function steps(r) {
        const w = window.bastionDialog(`Abgleich vom ${when(r.start)}`, 'wide ad-dialog ad-run-dialog');
        w.d.dataset.noDirty = ''; w.ok.remove(); w.cancel.textContent = 'Schließen';
        const t = grid('entra-steps', { small: true, id: s => s.name + s.host + s.start, title: s => s.title, none: 'Zu diesem Lauf gibt es keine Schritte.', cols: [{ t: 'Schritt', k: 'name', v: s => s.title, c: s => el('span', 'ad-two-lines', el('strong', null, s.title), s.host && raw('small', 'muted', s.host)) }, { t: 'Beginn', k: 'start', v: s => s.start ?? '', kind: 'date', c: s => s.start && new Date(s.start).toLocaleTimeString(bastionLang.dates) }, { t: 'Neu', k: 'added', v: s => s.added, kind: 'num', cls: 'num', c: s => num(s.added) }, { t: 'Geändert', k: 'changed', v: s => s.changed, kind: 'num', cls: 'num', c: s => num(s.changed) }, { t: 'Entfernt', k: 'removed', v: s => s.removed, kind: 'num', cls: 'num', c: s => num(s.removed) }, { t: 'Ergebnis', k: 'code', v: s => s.code, c: s => s.ok ? badge({ tone: 'ok', text: 'In Ordnung' }) : raw('span', 'mono', s.code) }] });
        t.set(r.steps);
        w.content.append(facts([['Art', kind(r)], r.by && ['Von Hand', raw('span', null, r.by)], ['Dauer', long(r) || 'Läuft noch'], ['Ergebnis', badge(r.mark)], r.code && ['Meldung', raw('span', 'mono', r.code)]]), t.box);
    }
    const runs = grid('entra-runs', {
        id: r => r.id, title: r => when(r.start), one: 'Lauf', many: 'Läufe', none: 'Noch kein Lauf aufgezeichnet.', open: steps,
        menu: ([r], x, y) => window.bastionMenu(x, y, `Abgleich vom ${when(r.start)}`, [item('show', I.eye, 'Einzelheiten') + (r.errors ? item('err', I.warn, 'Fehler ansehen') : ''), r.code ? item('copy', I.copy, 'Meldung kopieren') : ''], a => a === 'show' ? steps(r) : a === 'err' ? go('err') : copy(r.code)),
        cols: [{ t: 'Beginn', k: 'start', v: r => r.start, kind: 'date', c: r => when(r.start) }, { t: 'Dauer', k: 'long', v: r => r.end ? new Date(r.end) - new Date(r.start) : 0, kind: 'num', c: long }, { t: 'Art', k: 'kind', c: r => [kind(r), r.by && [', von Hand durch ', raw('span', null, r.by)]].flat(), f: kind }, { t: 'Neu', k: 'added', v: r => r.added, kind: 'num', cls: 'num', c: r => num(r.added) }, { t: 'Geändert', k: 'changed', v: r => r.changed, kind: 'num', cls: 'num', c: r => num(r.changed) }, { t: 'Entfernt', k: 'removed', v: r => r.removed, kind: 'num', cls: 'num', c: r => num(r.removed) }, { t: 'Ergebnis', k: 'mark', f: r => r.mark.text, c: r => badge(r.mark) }],
    });
    const pages = { err: el('div', 'ad-view', el('section', 'card ad-list', errors.box)), run: el('div', 'ad-view', el('section', 'card ad-list', runs.box)) };

    function paint() {
        const t = tab();
        for (const a of nav.querySelectorAll('[data-entra-tab]')) { const on = a.dataset.entraTab === t; a.classList.toggle('active', on); if (on) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); }
        if (!data) return;
        const e = nav.querySelector('[data-entra-tab="err"]'); e.querySelector('.count-badge')?.remove(); if (data.errors.length) e.append(el('span', 'count-badge bad', num(data.errors.length)));
        for (const k of ['err', 'run']) nav.querySelector(`[data-entra-tab="${k}"]`).hidden = data.kind === 'cloud';
        const view = t === 'ov' || data.kind === 'cloud' ? overview() : pages[t];
        if (t === 'err') errors.set(data.errors); else if (t === 'run') runs.set(data.runs);
        const text = !online ? notice('warn', `${root.dataset.name} ist gerade offline.`, `Du siehst den Stand vom ${when(data.at)}. Steuern kannst du den Abgleich erst wieder, wenn der Server da ist.`) : data.error ? notice('warn', 'Der letzte Abruf hat nicht geklappt.', data.error) : null;
        if (drawn !== view || text || main.children.length !== 1) main.replaceChildren(...[text, view].filter(Boolean));
        drawn = view;
    }
    main.replaceChildren(el('section', 'card ad-empty', el('p', 'muted', 'Lade …')));
    paint(); load(false);
})();
