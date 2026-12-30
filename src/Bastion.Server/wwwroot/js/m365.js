// Seite eines Microsoft 365 (ab 0.115.0): Kopf, Übersicht und die neun Bereiche. Gelesen hat das alles der Server, hier wird es nur gezeigt.
//   /m365/Kennung?tab=users&view=groups   öffnet einen Bereich und darin eine Ansicht
// Namen, Titel und Meldungen stammen vom Kunden und von Microsoft: Sie kommen über raw() und werden nicht übersetzt.
(() => {
    'use strict';
    const root = document.querySelector('[data-m365]');
    if (!root) return;
    const { el, icon, button, copy, finds } = window.bastionDom, { size, amount, when, tile, status } = window.bastionM365;
    const start = JSON.parse(root.querySelector('[data-m365-state]').textContent), id = root.dataset.id, area = root.dataset.area, Page = '/m365/' + id;
    const kit = window.bastionAdKit(Page), { raw, badge, blank, facts, card, item, I } = kit, main = root.querySelector('[data-m365-main]'), $ = s => root.querySelector(s);
    const can = [start.canConnect && 'connect', start.canRead && 'read', start.canDisconnect && 'disconnect'].filter(Boolean).join(' ');
    const m = window.bastionM365(root.dataset.customer, can, what => { if (what === 'gone') location.href = `/customers/${root.dataset.customer}?tab=m365`; else state(); });
    let head = start.state, data = null;

    // ---- Kopf ----
    function top() {
        const t = head.tenant;
        $('[data-m365-name]').textContent = t.name; $('[data-m365-status]').replaceChildren(status(t));
        $('[data-m365-sub]').replaceChildren(...[t.organization && raw('span', null, t.organization), t.domain && raw('span', null, t.domain), el('span', null, t.read ? `Stand ${when(t.read)}` : 'Noch nicht gelesen')].filter(Boolean).flatMap((x, i) => i ? [el('span', null, '·'), x] : [x]));
        $('[data-m365-error]').replaceChildren(...t.error ? [el('p', 'notice error-box', el('strong', null, 'Bastion kommt gerade nicht hinein.'), ' ', el('span', null, t.error), t.errorSince ? el('span', 'muted', ` Seit ${when(t.errorSince)}.`) : '', ' ', start.canConnect && !t.demo ? button('Neu verbinden', 'secondary small', () => t.byHand ? m.byHand(t) : m.connect(t)) : '')] : []);
        const go = $('[data-m365-read]'); if (go) { go.disabled = !!t.reading || t.demo; go.dataset.tip = t.demo ? 'In der Demo geht das nicht' : t.reading ? 'Bastion liest gerade' : 'Alles bei Microsoft neu lesen'; }
    }
    $('[data-m365-read]')?.addEventListener('click', () => m.read(head.tenant));
    $('[data-m365-more]')?.addEventListener('click', e => { const at = e.currentTarget.getBoundingClientRect(); m.menu(head.tenant, at.right - 240, at.bottom + 4); });

    // ---- Bausteine ----
    const day = v => v ? new Date(v).toLocaleDateString(bastionLang.dates, { day: '2-digit', month: '2-digit', year: 'numeric' }) : '';
    const time = v => v ? +new Date(v) : null, days = v => Math.ceil((time(v) - Date.now()) / 864e5), num = n => n === null || n === undefined ? '' : n.toLocaleString(bastionLang.numbers);
    const tag = (text, tone) => badge({ text, tone }), yes = v => v === null || v === undefined ? '' : v ? 'Ja' : 'Nein';
    const text = (t, k, get, more) => ({ t, k, v: get, c: r => { const v = get(r); return v ? raw('span', null, v) : null; }, ...more });
    const count = (t, k, get, more) => ({ t, k, v: get, kind: 'num', cls: 'num', c: r => num(get(r)), ...more });
    const date = (t, k, get, more) => ({ t, k, v: r => time(get(r)), kind: 'date', c: r => day(get(r)), ...more });
    const bytes = (t, k, get, more) => ({ t, k, v: get, kind: 'num', cls: 'num', c: r => size(get(r)), ...more });
    const list = (t, k, get, more) => ({ t, k, v: r => (get(r) ?? []).join(', '), f: r => get(r)?.length ? get(r) : ['–'], c: r => { const all = get(r) ?? []; if (!all.length) return null; const s = raw('span', null, all.slice(0, 2).join(', ')); return all.length > 2 ? [s, el('small', 'muted', ` +${all.length - 2}`)] : s; }, ...more });
    /** Abzeichen aus einer Tabelle { wert: [text, ton] }. */
    const mark = (t, k, map, get, more) => ({ t, k, v: r => Object.keys(map).indexOf(get(r)), c: r => { const x = map[get(r)]; return x ? tag(...x) : get(r) ? raw('span', null, get(r)) : null; }, kind: 'rank', ...more });
    const two = (t, k, get, under, open) => ({ t, k, v: get, f: r => [get(r)], c: r => el('span', 'ad-two-lines', open ? el('strong', null, raw('span', null, get(r))) : raw('span', null, get(r)), under(r) && under(r) !== get(r) && raw('small', 'muted', under(r))) });
    const meter = (t, k, get) => ({ t, k, v: get, kind: 'num', c: r => { const p = get(r); if (p === null || p === undefined) return null; const bar = el('i'), box = el('span', 'sv-meter ' + (p >= 98 ? 'bad' : p >= 90 ? 'warn' : ''), bar); bar.style.width = Math.min(100, p) + '%'; return el('span', 'sv-percent', box, el('span', null, `${num(Math.round(p))} %`)); } });
    const fact = (name, value, more) => value === null || value === undefined || value === '' ? null : { name, value: String(value), mono: true, ...more };
    const show = (title, blocks, more) => window.bastionDetails(title, blocks.map(([t, ...f]) => ({ title: t, facts: f.flat().filter(Boolean) })).filter(b => b.facts.length), more);
    const word = (map, key) => bastionSay(map[key]?.[0] ?? key ?? '');

    // ---- Wörter von Microsoft ----
    const Groups = { m365: ['Microsoft 365', 'brand'], security: ['Sicherheit', 'outline'], mail: ['Sicherheit mit E-Mail', 'outline'], list: ['Verteiler', 'outline'], dynamic: ['Dynamisch', 'outline'] };
    const Boxes = { user: ['Benutzer', 'outline'], shared: ['Freigegeben', 'brand'], room: ['Raum', 'outline'], equipment: ['Gerät', 'outline'] };
    const Levels = { high: ['Hoch', 'bad'], medium: ['Mittel', 'warn'], low: ['Niedrig', 'outline'], hidden: ['Verborgen', 'outline'], none: ['Keins', 'ok'] };
    const Risky = { atRisk: ['Offen', 'bad'], confirmedCompromised: ['Übernommen', 'bad'], remediated: ['Behoben', 'ok'], dismissed: ['Verworfen', 'outline'], confirmedSafe: ['Sicher', 'ok'], none: ['Keins', 'outline'] };
    const Kinds = {
        unfamiliarFeatures: 'Ungewohnte Anmeldung', anonymizedIPAddress: 'Anonyme IP-Adresse', maliciousIPAddress: 'Bösartige IP-Adresse', unlikelyTravel: 'Unmögliche Reise', leakedCredentials: 'Kennwort im Internet aufgetaucht', passwordSpray: 'Kennwörter durchprobiert',
        malwareInfectedIPAddress: 'IP-Adresse mit Schadsoftware', suspiciousIPAddress: 'Verdächtige IP-Adresse', adminConfirmedUserCompromised: 'Vom Admin als übernommen gemeldet', anomalousToken: 'Auffälliges Token', newCountry: 'Neues Land', suspiciousInboxForwarding: 'Verdächtige Weiterleitung',
        suspiciousInboxManipulationRules: 'Verdächtige Regel im Posteingang', mcasImpossibleTravel: 'Unmögliche Reise', generic: 'Auffällige Anmeldung', investigationsThreatIntelligence: 'Von Microsoft als Angriff erkannt', tokenIssuerAnomaly: 'Auffälliger Aussteller',
    };
    const Methods = {
        mobilePhone: 'Telefon', alternateMobilePhone: 'Zweites Telefon', officePhone: 'Bürotelefon', email: 'E-Mail', microsoftAuthenticatorPush: 'Authenticator', microsoftAuthenticatorPasswordless: 'Authenticator ohne Kennwort', softwareOneTimePasscode: 'Code aus einer App', hardwareOneTimePasscode: 'Code-Generator',
        windowsHelloForBusiness: 'Windows Hello', fido2SecurityKey: 'Sicherheitsschlüssel', passKeyDeviceBound: 'Passkey', passKeyDeviceBoundAuthenticator: 'Passkey im Authenticator', passKeyDeviceBoundWindowsHello: 'Passkey in Windows Hello', temporaryAccessPass: 'Befristeter Zugangscode', securityQuestion: 'Sicherheitsfrage', macOsSecureEnclaveKey: 'Mac Secure Enclave',
    };
    const Policy = { enabled: ['An', 'ok'], report: ['Nur Bericht', 'warn'], disabled: ['Aus', 'outline'] };
    const Controls = { mfa: 'Mehrfaktor', block: 'Sperren', compliantDevice: 'Gerät nach Richtlinie', domainJoinedDevice: 'Gerät der Domäne', approvedApplication: 'Freigegebene App', compliantApplication: 'App mit Schutzrichtlinie', passwordChange: 'Kennwort ändern', authenticationStrength: 'Starke Anmeldung' };
    const Terms = { locked: ['Gesperrt', 'bad'], grace: ['Abgelaufen, Nachfrist', 'warn'], active: ['Aktiv', 'ok'], replaced: ['Ersetzt', 'outline'], deleted: ['Gelöscht', 'outline'] };
    const Sharing = { disabled: ['Nur intern', 'ok'], existing: ['Nur vorhandene Gäste', 'ok'], guests: ['Neue und vorhandene Gäste', 'outline'], anyone: ['Jeder mit dem Link', 'warn'] };
    const Joins = { entra: ['Entra', 'brand'], hybrid: ['Domäne und Entra', 'brand'], registered: ['Nur registriert', 'outline'] };
    const Fits = { noncompliant: ['Verstößt', 'bad'], grace: ['Nachfrist', 'warn'], conflict: ['Konflikt', 'warn'], error: ['Fehler', 'warn'], compliant: ['In Ordnung', 'ok'], unknown: ['Unbekannt', 'outline'] };
    const Health = {
        serviceInterruption: ['Ausgefallen', 'bad'], extendedRecovery: ['Erholt sich', 'warn'], serviceDegradation: ['Eingeschränkt', 'warn'], investigating: ['Wird untersucht', 'warn'], restoringService: ['Wird behoben', 'warn'], verifyingService: ['Wird geprüft', 'warn'], investigationSuspended: ['Untersuchung ruht', 'outline'],
        serviceRestored: ['Behoben', 'ok'], resolved: ['Behoben', 'ok'], resolvedExternal: ['Behoben', 'ok'], falsePositive: ['Fehlalarm', 'ok'], postIncidentReviewPublished: ['Behoben', 'ok'], serviceOperational: ['In Ordnung', 'ok'], mitigated: ['Gemildert', 'warn'], mitigatedExternal: ['Gemildert', 'warn'], confirmed: ['Bestätigt', 'warn'], reported: ['Gemeldet', 'warn'],
    };
    const Plans = { preventOrFixIssue: ['Handeln nötig', 'warn'], planForChange: ['Änderung geplant', 'brand'], stayInformed: ['Zur Kenntnis', 'outline'] };
    const Dns = { bad: ['Fehlt', 'bad'], warn: ['Schwach', 'warn'], ok: ['In Ordnung', 'ok'], unknown: ['Unbekannt', 'outline'] };
    const words = (map, all) => (all ?? []).map(x => bastionSay(map[x] ?? x));
    /* Microsoft hat es verweigert, „Es gibt keine“ wäre dann falsch. */
    const shut = (d, rows, right) => !rows.length && d.closed?.[right] ? 'Das ist hier nicht zu sehen. Der Grund steht oben.' : '';
    const rank = (map, get) => { const order = Object.keys(map); return (a, b) => { const x = order.indexOf(get(a)), y = order.indexOf(get(b)); return (x < 0 ? 99 : x) - (y < 0 ? 99 : y); }; };
    const by = get => (a, b) => String(get(a) ?? '').localeCompare(String(get(b) ?? ''), bastionLang.numbers, { numeric: true, sensitivity: 'base' }), most = get => (a, b) => (get(b) ?? -1) - (get(a) ?? -1);

    /** Schlüssel einer App: der mit dem spätesten Ende zählt. */
    const ends = a => a.keys.length ? a.keys.some(k => !k.end) ? null : a.keys.map(k => k.end).sort().at(-1) : null;
    const until = v => v ? days(v) < 0 ? tag(`Abgelaufen am ${day(v)}`, 'bad') : days(v) <= 30 ? tag(`Bis ${day(v)}`, 'warn') : day(v) : null;

    // ---- Die neun Bereiche ----
    // views(d) = [{ key, title, rows, cols, name, find, open, none, one, many, top, off }], off = warum es das hier nicht gibt
    const Areas = {
        users: d => [
            { key: 'users', title: 'Benutzer', rows: d.users.toSorted(by(u => u.name)), one: 'Benutzer', many: 'Benutzer', name: u => u.name, mail: u => u.upn, find: u => [u.name, u.upn, u.mail, u.department, u.title, ...u.roles, ...u.skus], open: user,
                cols: [two('Name', 'name', u => u.name, u => u.upn, true), { t: 'Konto', k: 'state', v: u => u.enabled ? u.guest ? 1 : 0 : 2, kind: 'rank', c: u => u.enabled ? u.guest ? tag('Gast', 'outline') : tag('Aktiv', 'ok') : tag('Gesperrt', 'warn') }, list('Admin-Rollen', 'roles', u => u.roles), list('Lizenzen', 'skus', u => u.skus),
                    d.signIns && { t: 'Letzte Anmeldung', k: 'seen', v: u => time(u.lastSignIn), kind: 'date', c: u => u.lastSignIn ? day(u.lastSignIn) : el('span', 'muted', 'Noch nie') }, text('Abteilung', 'department', u => u.department, { hide: true }), text('Position', 'job', u => u.title, { hide: true }), { t: 'Quelle', k: 'source', v: u => u.synced ? 1 : 0, kind: 'rank', c: u => u.synced ? 'Active Directory' : 'Cloud', hide: true }, date('Angelegt', 'created', u => u.created, { hide: true })] },
            { key: 'groups', title: 'Gruppen', rows: d.groups.toSorted(by(g => g.name)), one: 'Gruppe', many: 'Gruppen', name: g => g.name, mail: g => g.mail, find: g => [g.name, g.mail, ...g.owners ?? []], open: group,
                cols: [two('Name', 'name', g => g.name, g => g.mail, true), mark('Art', 'kind', Groups, g => g.kind), { t: 'Team', k: 'team', v: g => g.team ? 1 : 0, kind: 'rank', c: g => g.team ? 'Ja' : 'Nein' }, count('Mitglieder', 'members', g => g.members), count('Gäste', 'guests', g => g.guests), list('Besitzer', 'owners', g => g.owners), date('Angelegt', 'created', g => g.created, { hide: true })] },
            { key: 'admins', title: 'Administratoren', rows: d.admins.toSorted((a, b) => b.global - a.global || by(x => x.name)(a, b)), one: 'Zuweisung', many: 'Zuweisungen', name: a => a.name, mail: a => a.upn, find: a => [a.name, a.upn, a.role],
                cols: [two('Name', 'name', a => a.name, a => a.upn, true), { t: 'Rolle', k: 'role', v: a => a.role, f: a => [a.role], c: a => a.global ? el('span', 'badge warn', raw('span', null, a.role)) : raw('span', null, a.role) }, { t: 'Art', k: 'kind', v: a => a.kind, c: a => ({ user: 'Benutzer', group: 'Gruppe', app: 'App' })[a.kind] ?? '' }] },
        ],
        security: d => [
            { key: 'score', title: 'Empfehlungen', off: d.score ? '' : d.closed?.['SecurityEvents.Read.All'] ? 'Das ist hier nicht zu sehen. Der Grund steht oben.' : 'Microsoft hat für dieses Verzeichnis noch keine Sicherheitsbewertung.', rows: (d.score?.tips ?? []).toSorted(most(t => t.gain)), one: 'Empfehlung', many: 'Empfehlungen', name: t => t.title, find: t => [t.title, t.service], open: tip,
                top: () => d.score && sums([['Sicherheitsbewertung', amount(d.score.percent, '%'), d.score.percent < 40 ? 'bad' : d.score.percent < 60 ? 'warn' : ''], ['Punkte', `${num(d.score.current)} / ${num(d.score.max)}`], ['Offene Empfehlungen', num(d.score.tips.filter(t => t.gain > 0).length)], d.defaults !== null && d.defaults !== undefined && ['Sicherheitsstandards von Microsoft', d.defaults ? 'An' : 'Aus']]),
                cols: [{ ...text('Empfehlung', 'title', t => t.title), cls: 'm3-wide' }, text('Dienst', 'service', t => t.service), { t: 'Stand', k: 'state', v: t => t.gain <= 0 ? 2 : t.points > 0 ? 1 : 0, kind: 'rank', c: t => t.gain <= 0 ? tag('Erledigt', 'ok') : t.points > 0 ? tag('Teilweise', 'warn') : tag('Offen', 'outline') }, count('Bringt Punkte', 'gain', t => t.gain), count('Möglich', 'max', t => t.max, { hide: true })] },
            { key: 'mfa', title: 'Mehrfaktor', off: d.mfa ? '' : 'Wer Mehrfaktor eingerichtet hat, zeigt Microsoft hier nicht. Der Grund steht oben.', rows: (d.mfa ?? []).toSorted((a, b) => a.registered - b.registered || b.admin - a.admin || by(x => x.name)(a, b)), one: 'Benutzer', many: 'Benutzer', name: u => u.name, mail: u => u.upn, find: u => [u.name, u.upn],
                cols: [two('Name', 'name', u => u.name, u => u.upn, true), { t: 'Mehrfaktor', k: 'mfa', v: u => u.registered ? 1 : 0, kind: 'rank', c: u => u.registered ? tag('Eingerichtet', 'ok') : tag('Fehlt', !u.enabled || u.guest ? 'outline' : u.admin ? 'bad' : 'warn') }, { t: 'Administrator', k: 'admin', v: u => u.admin ? 0 : 1, kind: 'rank', c: u => yes(u.admin) }, { t: 'Konto', k: 'state', v: u => u.enabled ? u.guest ? 1 : 0 : 2, kind: 'rank', c: u => u.enabled ? u.guest ? 'Gast' : 'Aktiv' : 'Gesperrt' }, list('Eingerichtet', 'methods', u => words(Methods, u.methods))] },
            { key: 'policies', title: 'Regeln für den Zugriff', off: d.policies ? '' : 'Die Regeln für den bedingten Zugriff sind hier nicht zu sehen. Der Grund steht oben.', rows: (d.policies ?? []).toSorted(by(p => p.name)), one: 'Regel', many: 'Regeln', name: p => p.name, find: p => [p.name], none: d.defaults ? 'Es gibt keine eigenen Regeln. Die Sicherheitsstandards von Microsoft sind an.' : 'Es gibt keine Regeln.',
                cols: [text('Name', 'name', p => p.name), mark('Stand', 'state', Policy, p => p.state), { t: 'Gilt für', k: 'who', v: p => p.everyone ? 0 : 1, kind: 'rank', f: p => p.everyone ? 'Alle Benutzer' : 'Ausgewählte', c: p => [p.everyone ? 'Alle Benutzer' : [p.users && `${p.users} Benutzer`, p.groups && `${p.groups} Gruppen`].filter(Boolean).join(', ') || 'Ausgewählte', p.excluded ? el('small', 'muted', ` · ${p.excluded} ausgenommen`) : null] },
                    { t: 'Apps', k: 'apps', v: p => p.allApps ? 1e6 : p.apps, kind: 'num', c: p => p.allApps ? 'Alle' : num(p.apps) }, list('Verlangt', 'controls', p => words(Controls, p.controls)), date('Geändert', 'changed', p => p.changed)] },
            { key: 'risky', title: 'Gefährdete Konten', off: d.riskyUsers ? '' : 'Gefährdete Konten sind hier nicht zu sehen. Der Grund steht oben.', rows: (d.riskyUsers ?? []).toSorted(rank(Levels, u => u.level)), one: 'Konto', many: 'Konten', name: u => u.name, mail: u => u.upn, find: u => [u.name, u.upn], none: 'Microsoft hält gerade kein Konto für gefährdet.',
                cols: [two('Name', 'name', u => u.name, u => u.upn, true), mark('Risiko', 'level', Levels, u => u.level), mark('Stand', 'state', Risky, u => u.state), { t: 'Zuletzt geändert', k: 'at', v: u => time(u.at), kind: 'date', c: u => u.at ? when(u.at) : null }] },
            { key: 'risks', title: 'Verdächtige Anmeldungen', off: d.risks ? '' : 'Verdächtige Anmeldungen sind hier nicht zu sehen. Der Grund steht oben.', rows: (d.risks ?? []).toSorted(most(r => time(r.at))), one: 'Meldung', many: 'Meldungen', name: r => r.user, mail: r => r.upn, find: r => [r.user, r.upn, r.ip, r.city, r.country, Kinds[r.type]], none: 'In den letzten 30 Tagen war nichts verdächtig.',
                cols: [{ t: 'Zeit', k: 'at', v: r => time(r.at), kind: 'date', c: r => r.at ? when(r.at) : null }, two('Benutzer', 'user', r => r.user, r => r.upn, true), { t: 'Was', k: 'type', v: r => bastionSay(Kinds[r.type] ?? r.type), c: r => Kinds[r.type] ?? raw('span', null, r.type) }, mark('Risiko', 'level', Levels, r => r.level), mark('Stand', 'state', Risky, r => r.state), text('IP-Adresse', 'ip', r => r.ip), text('Ort', 'place', r => [r.city, r.country].filter(Boolean).join(', '))] },
        ],
        licenses: d => [
            { key: 'skus', title: 'Lizenzen', rows: d.skus.toSorted((a, b) => a.gratis - b.gratis || by(s => s.name)(a, b)), one: 'Lizenz', many: 'Lizenzen', name: s => s.name, find: s => [s.name, s.part], none: 'Hier sind keine Lizenzen gebucht.',
                cols: [two('Lizenz', 'name', s => s.name, s => s.part, true), count('Gekauft', 'bought', s => s.bought), count('Vergeben', 'used', s => s.used), { t: 'Frei', k: 'free', v: s => s.over ? -s.over : s.free, kind: 'num', cls: 'num', c: s => s.over ? tag(`${s.over} zu wenig`, 'bad') : num(s.free) }, { t: 'Kosten', k: 'gratis', v: s => s.gratis ? 1 : 0, kind: 'rank', c: s => s.gratis ? el('span', 'muted', 'Kostenlos') : 'Bezahlt' }, count('In der Nachfrist', 'warning', s => s.warning, { hide: true }), count('Gesperrt', 'suspended', s => s.suspended, { hide: true })] },
            { key: 'terms', title: 'Abos', rows: d.terms.toSorted((a, b) => rank(Terms, t => t.state)(a, b) || (time(a.end) ?? Infinity) - (time(b.end) ?? Infinity)), one: 'Abo', many: 'Abos', name: t => t.name, find: t => [t.name, t.part], none: 'Microsoft nennt hier keine Abos.', hint: 'Ein aktives Abo verlängert sich an diesem Tag oder läuft ab, welches von beidem, verrät Microsoft hier nicht. Ein gesperrtes löscht Microsoft dann. „Ersetzt“ heißt: Ein aktives Abo desselben Produkts deckt alle vergebenen Lizenzen.',
                cols: [text('Abo', 'name', t => t.name), count('Lizenzen', 'total', t => t.total), mark('Stand', 'state', Terms, t => t.state), { t: 'Nächster Termin', k: 'end', v: t => time(t.end), kind: 'date', c: t => !t.end ? null : t.status === 'Suspended' ? [day(t.end), el('small', 'muted', ' · wird gelöscht')] : t.status === 'Warning' ? [day(t.end), el('small', 'muted', ' · wird gesperrt')] : days(t.end) <= 30 && t.status === 'Enabled' ? tag(day(t.end), 'warn') : day(t.end) }, { t: 'Testversion', k: 'trial', v: t => t.trial ? 0 : 1, kind: 'rank', c: t => yes(t.trial) }, date('Seit', 'created', t => t.created, { hide: true })] },
            { key: 'idle', title: 'An gesperrten Konten', rows: d.idle.toSorted(by(u => u.name)), one: 'Konto', many: 'Konten', name: u => u.name, mail: u => u.upn, find: u => [u.name, u.upn, ...u.licenses], none: 'Kein gesperrtes Konto hat noch eine bezahlte Lizenz.', hint: 'Diese Konten sind gesperrt, ihre Lizenzen kosten aber weiter.',
                cols: [two('Name', 'name', u => u.name, u => u.upn, true), list('Bezahlte Lizenzen', 'licenses', u => u.licenses)] },
        ],
        mailboxes: d => [
            { key: 'boxes', title: 'Postfächer', off: shut(d, d.boxes, 'Reports.Read.All'), rows: d.boxes.toSorted(most(b => b.percent)), one: 'Postfach', many: 'Postfächer', name: b => b.name, mail: b => b.upn, find: b => [b.name, b.upn], none: 'Microsoft nennt noch keine Postfächer. Ein neues Verzeichnis braucht dafür bis zu zwei Tage.',
                cols: [two('Postfach', 'name', b => b.name, b => b.upn, true), mark('Art', 'kind', Boxes, b => b.kind), meter('Voll', 'percent', b => b.percent), bytes('Belegt', 'used', b => b.used), { ...bytes('Grenze', 'quota', b => b.quota || null), c: b => b.quota ? size(b.quota) : null }, count('Elemente', 'items', b => b.items), { t: 'Archiv', k: 'archive', v: b => b.archive ? 0 : 1, kind: 'rank', c: b => yes(b.archive) }, date('Zuletzt benutzt', 'active', b => b.active), date('Angelegt', 'created', b => b.created, { hide: true })] },
            { key: 'forwards', title: 'Weiterleitungen', rows: d.forwards.toSorted((a, b) => b.external - a.external || by(f => f.name)(a, b)), one: 'Weiterleitung', many: 'Weiterleitungen', name: f => f.name, mail: f => f.upn, find: f => [f.name, f.upn, f.to], none: 'Bastion hat keine Weiterleitungen gefunden.',
                cols: [two('Postfach', 'name', f => f.name, f => f.upn, true), text('Geht an', 'to', f => f.to), { t: 'Ziel', k: 'external', v: f => f.external ? 0 : 1, kind: 'rank', c: f => f.external ? tag('Nach außen', f.enabled ? 'warn' : 'outline') : tag('Intern', 'outline') }, { t: 'Eingestellt', k: 'from', v: f => f.from, c: f => f.from === 'rule' ? 'Regel im Posteingang' : 'Am Postfach' }, { t: 'Kopie bleibt', k: 'keeps', v: f => f.keeps ? 1 : 0, kind: 'rank', c: f => yes(f.keeps) }, { t: 'Stand', k: 'state', v: f => f.enabled ? 0 : 1, kind: 'rank', c: f => f.enabled ? 'An' : 'Aus' }] },
        ],
        storage: d => [
            { key: 'sites', title: 'SharePoint', off: shut(d, d.sites, 'Reports.Read.All'), rows: d.sites.toSorted(most(s => s.used)), one: 'Seite', many: 'Seiten', name: s => s.name, link: s => s.url, find: s => [s.name, s.url, s.owner], none: 'Microsoft nennt noch keine Seiten.', top: () => d.sharing && sums([['Freigaben nach außen', word(Sharing, d.sharing), Sharing[d.sharing]?.[1] === 'warn' ? 'warn' : ''], ['SharePoint', size(d.sites.reduce((n, s) => n + s.used, 0))], ['OneDrive', size(d.drives.reduce((n, s) => n + s.used, 0))]]),
                cols: [two('Seite', 'name', s => s.name, s => s.url, true), text('Besitzer', 'owner', s => s.owner), bytes('Belegt', 'used', s => s.used), meter('Voll', 'percent', s => s.percent), count('Dateien', 'files', s => s.files), date('Zuletzt benutzt', 'active', s => s.active), text('Freigabe nach außen', 'external', s => s.external, { hide: d.sites.every(s => !s.external) }), count('Links für jeden', 'links', s => s.links, { hide: d.sites.every(s => !s.links) }), text('Vorlage', 'template', s => s.template, { hide: true })] },
            { key: 'drives', title: 'OneDrive', off: shut(d, d.drives, 'Reports.Read.All'), rows: d.drives.toSorted(most(s => s.used)), one: 'OneDrive', many: 'OneDrives', name: s => s.name, mail: s => s.upn, find: s => [s.name, s.upn], none: 'Microsoft nennt noch keine OneDrives.',
                cols: [two('Benutzer', 'name', s => s.name, s => s.upn, true), bytes('Belegt', 'used', s => s.used), { ...bytes('Grenze', 'quota', s => s.quota || null), c: s => s.quota ? size(s.quota) : null }, meter('Voll', 'percent', s => s.percent), count('Dateien', 'files', s => s.files), date('Zuletzt benutzt', 'active', s => s.active)] },
            { key: 'teams', title: 'Teams', rows: d.teams.toSorted((a, b) => (a.owners?.length === 0 ? 0 : 1) - (b.owners?.length === 0 ? 0 : 1) || by(t => t.name)(a, b)), one: 'Team', many: 'Teams', name: t => t.name, mail: t => t.mail, find: t => [t.name, t.mail, ...t.owners ?? []], none: 'Es gibt keine Teams.',
                cols: [two('Team', 'name', t => t.name, t => t.mail, true), { t: 'Besitzer', k: 'owners', v: t => (t.owners ?? []).join(', '), f: t => t.owners?.length ? t.owners : ['Ohne Besitzer'], c: t => !t.owners ? null : t.owners.length ? [raw('span', null, t.owners.slice(0, 2).join(', ')), t.owners.length > 2 ? el('small', 'muted', ` +${t.owners.length - 2}`) : null] : tag('Ohne Besitzer', 'warn') }, count('Mitglieder', 'members', t => t.members), count('Gäste', 'guests', t => t.guests), { t: 'Sichtbar', k: 'visibility', v: t => t.visibility, c: t => ({ Public: 'Öffentlich', Private: 'Privat', HiddenMembership: 'Verborgen' })[t.visibility] ?? null }, date('Angelegt', 'created', t => t.created)] },
        ],
        devices: d => [
            { key: 'devices', title: 'Geräte', rows: d.devices.toSorted((a, b) => (b.lacks ? 1 : 0) - (a.lacks ? 1 : 0) || by(x => x.name)(a, b)), one: 'Gerät', many: 'Geräte', name: x => x.name, find: x => [x.name, x.user, x.serial, x.maker, x.model, x.agent?.name], none: 'Dieses Verzeichnis kennt keine Geräte.', open: device,
                top: () => start.devices && sums([['PCs ohne Agent', num(d.devices.filter(x => x.lacks).length), d.devices.some(x => x.lacks) ? 'warn' : ''], ['Mit Agent', num(d.devices.filter(x => x.agent).length)], d.intune && ['Gegen die Richtlinien', num(d.devices.filter(x => x.compliance === 'noncompliant').length), d.devices.some(x => x.compliance === 'noncompliant') ? 'warn' : '']]),
                cols: [text('Name', 'name', x => x.name), start.devices && { t: 'Bastion', k: 'agent', v: x => x.agent ? 1 : x.lacks ? 0 : 2, kind: 'rank', f: x => x.agent ? 'Mit Agent' : x.lacks ? 'Agent fehlt' : '–', c: x => { if (!x.agent) return x.lacks ? tag('Agent fehlt', 'warn') : null; const a = raw('a', 'plain', x.agent.name); a.href = '/devices/' + x.agent.id; return el('span', null, el('i', 'al-dot' + (x.agent.online ? ' on' : '')), ' ', a); } },
                    { t: 'System', k: 'os', v: x => x.os, f: x => [x.os], c: x => raw('span', null, [x.os, x.version].filter(Boolean).join(' ')) }, mark('Verbunden mit', 'join', Joins, x => x.join), d.intune && mark('Richtlinien', 'compliance', Fits, x => x.compliance), text('Benutzer', 'user', x => x.user), date('Zuletzt gesehen', 'seen', x => x.seen), { t: 'Konto', k: 'state', v: x => x.enabled ? 0 : 1, kind: 'rank', c: x => x.enabled ? 'Aktiv' : 'Gesperrt', hide: true }, text('Seriennummer', 'serial', x => x.serial, { hide: true }), text('Modell', 'model', x => [x.maker, x.model].filter(Boolean).join(' '), { hide: true })].filter(Boolean) },
        ],
        apps: d => [
            { key: 'apps', title: 'Apps', rows: d.apps.toSorted((a, b) => (time(ends(a)) ?? Infinity) - (time(ends(b)) ?? Infinity) || b.strong - a.strong || by(x => x.name)(a, b)), one: 'App', many: 'Apps', name: a => a.name, find: a => [a.name, a.publisher, ...a.access, ...a.delegated], none: 'Hier hat keine fremde App Zugriff.', open: app,
                cols: [text('Name', 'name', a => a.name), text('Herausgeber', 'publisher', a => a.publisher), { t: 'Rechte', k: 'strong', v: a => a.strong ? 0 : 1, kind: 'rank', c: a => a.strong ? tag('Weitreichend', 'warn') : a.access.length + a.delegated.length ? tag('Normal', 'outline') : tag('Keine', 'outline') }, list('Ohne Benutzer', 'access', a => a.access), list('Für Benutzer', 'delegated', a => a.delegated, { hide: true }), { t: 'Schlüssel gültig', k: 'end', v: a => time(ends(a)), kind: 'date', f: a => ends(a) ? days(ends(a)) < 0 ? 'Abgelaufen' : days(ends(a)) <= 30 ? 'Läuft bald ab' : 'Gültig' : '–', c: a => until(ends(a)) },
                    { t: 'Eigene', k: 'own', v: a => a.own ? 0 : 1, kind: 'rank', c: a => yes(a.own) }, { t: 'Anmeldung', k: 'state', v: a => a.enabled ? 0 : 1, kind: 'rank', c: a => a.enabled ? 'An' : 'Aus', hide: true }, date('Angelegt', 'created', a => a.created)] },
        ],
        health: d => [
            { key: 'issues', title: 'Störungen', off: shut(d, d.issues, 'ServiceHealth.Read.All'), rows: d.issues.toSorted((a, b) => b.incident - a.incident || time(b.start) - time(a.start)), one: 'Meldung', many: 'Meldungen', name: i => i.title, find: i => [i.id, i.title, i.service, i.feature], none: 'Microsoft meldet gerade keine Störung.', open: issue,
                cols: [{ ...text('Meldung', 'title', i => i.title), cls: 'm3-wide' }, text('Dienst', 'service', i => i.service), { t: 'Art', k: 'kind', v: i => i.incident ? 0 : 1, kind: 'rank', c: i => i.incident ? tag('Störung', 'warn') : tag('Hinweis', 'outline') }, mark('Stand', 'state', Health, i => i.status), { t: 'Beginn', k: 'start', v: i => time(i.start), kind: 'date', c: i => i.start ? when(i.start) : null }, { t: 'Geändert', k: 'changed', v: i => time(i.changed), kind: 'date', c: i => i.changed ? when(i.changed) : null }, text('Nummer', 'id', i => i.id, { hide: true })] },
            { key: 'services', title: 'Dienste', off: shut(d, d.services, 'ServiceHealth.Read.All'), rows: d.services.toSorted((a, b) => a.ok - b.ok || by(s => s.name)(a, b)), one: 'Dienst', many: 'Dienste', name: s => s.name, find: s => [s.name], cols: [text('Dienst', 'name', s => s.name), mark('Stand', 'state', Health, s => s.status)] },
            { key: 'messages', title: 'Geplante Änderungen', off: shut(d, d.messages, 'ServiceMessage.Read.All'), rows: d.messages.toSorted((a, b) => (time(a.act) ?? Infinity) - (time(b.act) ?? Infinity) || time(b.changed) - time(a.changed)), one: 'Meldung', many: 'Meldungen', name: x => x.title, find: x => [x.id, x.title, ...x.services], none: 'Microsoft hat gerade nichts angekündigt.', open: message,
                cols: [{ ...text('Meldung', 'title', x => x.title), cls: 'm3-wide' }, mark('Art', 'category', Plans, x => x.category), list('Dienste', 'services', x => x.services), { t: 'Handeln bis', k: 'act', v: x => time(x.act), kind: 'date', c: x => !x.act ? null : days(x.act) >= 0 && days(x.act) <= 30 ? tag(day(x.act), 'warn') : day(x.act) }, { t: 'Große Änderung', k: 'major', v: x => x.major ? 0 : 1, kind: 'rank', c: x => yes(x.major) }, date('Geändert', 'changed', x => x.changed), text('Nummer', 'id', x => x.id, { hide: true })] },
        ],
        domains: d => [
            { key: 'domains', title: 'Domains', rows: d.domains.toSorted((a, b) => b.mail - a.mail || by(x => x.name)(a, b)), one: 'Domain', many: 'Domains', name: x => x.name, find: x => [x.name], open: domain, hint: 'SPF, DKIM und DMARC zählen nur bei Domains mit Postfächern.',
                cols: [{ t: 'Domain', k: 'name', v: x => x.name, f: x => [x.name], c: x => [raw('strong', null, x.name), x.default && ' ', x.default && tag('Standard', 'brand')] }, { t: 'Bestätigt', k: 'verified', v: x => x.verified ? 1 : 0, kind: 'rank', c: x => x.verified ? tag('Ja', 'ok') : tag('Nein', 'warn') }, { t: 'E-Mail', k: 'mail', v: x => x.mail ? 0 : 1, kind: 'rank', c: x => yes(x.mail) }, ...['spf', 'dkim', 'dmarc'].map(k => mark(k.toUpperCase(), k, Dns, x => x[k]?.state)), { t: 'Anmeldung', k: 'federated', v: x => x.federated ? 0 : 1, kind: 'rank', c: x => x.federated ? 'Fremder Anbieter' : 'Microsoft', hide: true }] },
        ],
    };

    // ---- Einzelheiten ----
    const names = all => (all ?? []).join('\n');
    function user(u) {
        show(u.name, [['Konto', fact('Anmeldename', u.upn), fact('E-Mail', u.mail), fact('Konto', bastionSay(u.enabled ? 'Aktiv' : 'Gesperrt')), fact('Gast', bastionSay(yes(u.guest))), fact('Abteilung', u.department), fact('Position', u.title), fact('Quelle', bastionSay(u.synced ? 'Active Directory' : 'Cloud')), fact('Angelegt', day(u.created)), data.signIns && fact('Letzte Anmeldung', u.lastSignIn ? when(u.lastSignIn) : bastionSay('Noch nie'))],
            ['Rechte und Lizenzen', fact('Admin-Rollen', names(u.roles)), fact('Lizenzen', names(u.skus)), fact('Gruppen', names(u.groups.map(g => data.groups[g]?.name).filter(Boolean)))]]);
    }
    const group = g => show(g.name, [['', fact('Art', word(Groups, g.kind)), fact('E-Mail', g.mail), fact('Team', bastionSay(yes(g.team))), fact('Mitglieder', num(g.members)), fact('Gäste', num(g.guests)), fact('Besitzer', names(g.owners)), fact('Quelle', bastionSay(g.synced ? 'Active Directory' : 'Cloud')), fact('Angelegt', day(g.created))]]);
    const tip = t => show(t.title, [['', fact('Dienst', t.service), fact('Punkte', `${num(t.points)} / ${num(t.max)}`), fact('So geht es', t.fix)]], { actions: t.url && /^https:\/\//.test(t.url) ? [{ label: 'In Microsoft öffnen', run: () => window.open(t.url, '_blank', 'noopener') }] : [] });
    const device = x => show(x.name, [['Gerät', fact('System', [x.os, x.version].filter(Boolean).join(' ')), fact('Hersteller', x.maker), fact('Modell', x.model), fact('Seriennummer', x.serial), fact('Benutzer', x.user), fact('Privates Gerät', bastionSay(yes(x.private))), fact('Verschlüsselt', bastionSay(yes(x.encrypted)))],
        ['Entra und Intune', fact('Verbunden mit', word(Joins, x.join)), fact('Konto', bastionSay(x.enabled ? 'Aktiv' : 'Gesperrt')), data.intune && fact('Richtlinien', word(Fits, x.compliance)), fact('Zuletzt gesehen', x.seen && when(x.seen)), fact('Hinzugefügt', day(x.added))], start.devices ? ['Bastion', fact('Agent', x.agent ? x.agent.name : bastionSay('Kein Agent'))] : ['']],
        { actions: x.agent ? [{ label: 'Gerät öffnen', run: () => { location.href = '/devices/' + x.agent.id; } }] : [] });
    const app = a => show(a.name, [['', fact('Herausgeber', a.publisher), fact('Von Microsoft geprüft', bastionSay(yes(a.verified))), fact('Hier selbst angelegt', bastionSay(yes(a.own))), fact('Anmeldung', bastionSay(a.enabled ? 'An' : 'Aus')), fact('Für alle zugestimmt', bastionSay(yes(a.everyone))), fact('Angelegt', day(a.created))],
        ['Rechte', fact('Ohne Benutzer', names(a.access)), fact('Im Namen von Benutzern', names(a.delegated))],
        ['Schlüssel', ...a.keys.map(k => fact(k.secret ? 'Geheimnis' : 'Zertifikat', [k.name, k.end ? day(k.end) : bastionSay('Ohne Ende')].filter(Boolean).join(' · ')))]]);
    const issue = i => show(i.title, [['', fact('Dienst', [i.service, i.feature].filter(Boolean).join(' · ')), fact('Stand', word(Health, i.status)), fact('Beginn', i.start && when(i.start)), fact('Geändert', i.changed && when(i.changed)), fact('Nummer', i.id), fact('Auswirkung', i.impact, { long: true })]]);
    const message = x => show(x.title, [['', fact('Art', word(Plans, x.category)), fact('Dienste', names(x.services)), fact('Handeln bis', day(x.act)), fact('Beginn', day(x.start)), fact('Geändert', day(x.changed)), fact('Nummer', x.id)]], { under: 'Den ganzen Text zeigt das Microsoft 365 Admin Center unter „Nachrichtencenter“.' });
    const domain = x => show(x.name, [['', fact('Bestätigt', bastionSay(yes(x.verified))), fact('E-Mail', bastionSay(yes(x.mail))), fact('Anmeldung', bastionSay(x.federated ? 'Fremder Anbieter' : 'Microsoft'))],
        ...['spf', 'dkim', 'dmarc'].map(k => [k.toUpperCase(), x[k] && fact('Stand', word(Dns, x[k].state)), x[k] && fact('Bedeutet', x[k].text), x[k] && fact('Eintrag im DNS', x[k].record)])]);

    // ---- Zeichnen ----
    function sums(all) { return el('div', 'm3-sums', ...all.filter(Boolean).map(([name, value, tone]) => el('div', 'card ' + (tone ?? ''), el('span', 'muted', name), el('strong', null, value)))); }
    function menuOf(v) {
        return (rows, x, y) => {
            const r = rows[0], one = rows.length === 1, link = one && v.link?.(r);
            window.bastionMenu(x, y, one ? v.name(r) : `${rows.length} ausgewählt`, [one && v.open ? item('open', I.eye, 'Einzelheiten') : '', item('name', I.copy, 'Name kopieren') + (v.mail && rows.some(q => v.mail(q)) ? item('mail', I.copy, 'Adresse kopieren') : '') + (link ? item('link', I.tab, 'In Microsoft öffnen') : ''), one && r.agent ? item('agent', I.pc, 'Gerät öffnen') : ''].filter(Boolean),
                what => ({ open: () => v.open(r), name: () => copy(rows.map(v.name).join('\n')), mail: () => copy(rows.map(v.mail).filter(Boolean).join('\n')), link: () => window.open(link, '_blank', 'noopener'), agent: () => { location.href = '/devices/' + r.agent.id; } })[what]());
        };
    }
    const wanted = () => new URLSearchParams(location.search).get('view');
    const hrefOf = view => `${Page}?tab=${area}&view=${view}`;
    let grids = {}, asked = {}, shown = null;
    /** Eine Ansicht: Suche, Tabelle, Klick und Rechtsklick. Die Tabelle bleibt beim Aktualisieren dieselbe, damit Filter und Seite stehen bleiben. */
    function table(v) {
        const g = grids[v.key] ??= kit.grid(`m365-${area}-${v.key}`, { cols: v.cols.filter(Boolean), id: r => r.id ?? v.name(r), title: v.name, open: v.open && (r => views().find(x => x.key === v.key).open(r)), menu: menuOf(v), one: v.one, many: v.many, none: v.none });
        g.set(v.rows);
        const search = finderFor(v, g);
        return el('section', 'card ad-card', el('header', null, el('div', null, el('h2', null, v.title, ' ', el('span', 'muted', num(v.rows.length))), v.hint && el('p', 'muted', v.hint)), el('span', 'remote-spacer'), search), g.box);
    }
    function finderFor(v, g) { return asked[v.key] ??= kit.finder('Suchen …', q => g.where(q.trim() ? r => finds(v.find(r).filter(Boolean).join(' '), q) : null)); }
    const views = () => Areas[area](data);
    function draw(answer) {
        const notes = el('div', 'm3-notes', answer.problem && el('p', 'notice error-box', el('strong', null, answer.at ? 'Das letzte Lesen hat nicht geklappt.' : 'Bastion konnte das noch nicht lesen.'), ' ', el('span', null, answer.problem), answer.at ? el('span', 'muted', ` Zu sehen ist der Stand vom ${when(answer.at)}.`) : ''), ...(answer.notes ?? []).map(n => el('p', 'notice info-box', n)));
        if (!answer.at) { main.replaceChildren(notes, blank(answer.problem ? 'warn' : 'cloud', answer.problem ? 'Noch nichts zu sehen' : 'Noch nicht gelesen', answer.problem ? 'Sobald das Lesen klappt, steht hier alles.' : 'Bastion liest gerade zum ersten Mal. Das dauert ein paar Minuten, die Seite aktualisiert sich von selbst.')); return; }
        const all = views(); if (!shown || !all.some(v => v.key === shown)) shown = all.find(v => v.key === wanted())?.key ?? all[0].key;
        const v = all.find(x => x.key === shown), nav = el('nav', 'tabs sub', ...all.length > 1 ? all.map(x => { const a = el('a', x.key === shown ? 'active' : null, x.title, x.off ? '' : ` (${num(x.rows.length)})`); a.href = hrefOf(x.key); a.addEventListener('click', e => { if (e.ctrlKey || e.metaKey || e.shiftKey || e.button) return; e.preventDefault(); shown = x.key; history.replaceState(null, '', a.href); draw(answer); }); return a; }) : []);
        const typing = document.activeElement, sum = v.off ? null : v.top?.();
        main.replaceChildren(...[notes.childNodes.length ? notes : null, all.length > 1 ? nav : null, sum, v.off ? blank('lock', 'Hier nicht verfügbar', v.off) : table(v)].filter(Boolean));
        if (typing?.isConnected && typing !== document.activeElement) typing.focus({ preventScroll: true });
    }
    function overview() {
        const t = head.tenant;
        main.replaceChildren(el('div', 'm3-tiles', ...head.tiles.map(k => tile(k, `${Page}?tab=${k.key}`))), card('Verbindung', 'Bastion liest nur. Inhalte von E-Mails und Dateien liest es nicht.', el('div', 'm3-facts', facts([
            ['Firma', raw('span', null, t.organization)], ['Domain', raw('span', null, t.domain)], ['Verzeichnis-ID', raw('span', 'mono', t.directory)], ['Verbunden am', when(t.connected)], t.connectedAs && ['Angemeldet war', raw('span', null, t.connectedAs)], ['Art', t.byHand ? 'Von Hand, mit Geheimnis' : 'Mit eigenem Zertifikat'],
            t.until && [t.byHand ? 'Geheimnis gültig bis' : 'Zertifikat gültig bis', day(t.until)], ['Neu lesen', t.intervalHours === 1 ? 'Jede Stunde' : `Alle ${t.intervalHours} Stunden`], ['Zuletzt gelesen', t.read ? when(t.read) : 'Noch nicht'], ['Weiterleitungen aus Exchange', t.exchange ? 'Werden gelesen' : 'Werden nicht gelesen']]))));
    }

    // ---- Laden ----
    let seen = null, turn = 0;
    const stamp = () => { const k = head.tiles.find(x => x.key === area); return k ? `${k.at}|${k.problem}` : ''; };
    async function load(silent) {
        const mine = ++turn, r = await kit.ask('Area', { area }); if (mine !== turn) return;
        if (!r.ok) { if (!silent) main.replaceChildren(blank('warn', 'Das ließ sich nicht laden', r.message)); return; }
        seen = stamp(); if (window.bastionFresh.same('m365' + area, r) && data) return;
        data = r.at ? r.data : data; draw(r);
    }
    async function state() {
        const r = await kit.ask('State'); if (!r.ok) return;
        const same = window.bastionFresh.same('m365state', r); head = r;
        if (!same) { top(); if (area === 'overview') overview(); }
        if (Areas[area] && stamp() !== seen) await load(true);
    }
    top();
    if (area === 'overview') overview(); else if (Areas[area]) load();
    window.bastionFresh.every(state, { seconds: () => head.tenant.reading ? 6 : 30 });
})();
