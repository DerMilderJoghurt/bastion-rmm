// Bastion RMM – Reiter „Firewall“ auf der Geräteseite (ab 0.68.0).
(() => {
    'use strict';
    const root = document.querySelector('[data-firewall]');
    if (!root) return;
    const base = root.dataset.base, canAct = root.dataset.canAct === '1';
    const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const $ = name => root.querySelector(`[data-fw-${name}]`);
    const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };
    const icon = (...d) => `<svg viewBox="0 0 24 24" aria-hidden="true">${d.map(p => `<path d="${p}"/>`).join('')}</svg>`;
    const Shield = 'M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z', Lock = 'M6 11h12v9H6zM8.5 11V8a3.5 3.5 0 0 1 7 0v3', Warn = 'M12 4l9 16H3zM12 10v4M12 17h.01';
    const ScopeName = { domain: 'Domäne', private: 'Privat', public: 'Öffentlich' };
    const scopeName = s => ScopeName[s] || s;
    const PolicyText = { gpo: 'Gruppenrichtlinie', mdm: 'Geräteverwaltung (MDM)' };
    // Was die jeweilige Firewall kann.
    const Kinds = {
        windows: { edit: true, toggle: true, program: true, protocols: ['', 'TCP', 'UDP', 'ICMPv4', 'ICMPv6'], fields: ['name', 'dir', 'action', 'scopes', 'protocol', 'port', 'program', 'remote'] },
        ufw: { protocols: ['TCP', 'UDP', ''], fields: ['name', 'dir', 'action', 'protocol', 'port', 'remote'] },
        firewalld: { protocols: ['TCP', 'UDP'], scopes: 'Zonen', fields: ['action', 'scopes', 'protocol', 'port', 'remote'] },
        mac: { fields: ['action', 'program'] },
    };
    let state = null, stand, kind = null, dir = 'in', sort = { key: 'name', dir: 1 }, working = false;
    const setState = (text, cls) => { $('state').textContent = text; $('state').className = 'status' + (cls ? ' ' + cls : ''); };

    async function load(refresh = false) {
        try {
            const res = await fetch(`${base}?handler=Firewall${refresh ? '&refresh=1' : ''}`, { headers: { Accept: 'application/json' } });
            if (!res.ok) throw new Error(res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}`);
            const r = await res.json();
            if (!stand.show(r)) return;
            state = r.data;
            kind = Kinds[state.kind] || { fields: [] };
            for (const rule of state.rules) {
                rule.in = !!rule.in; rule.allow = !!rule.allow; rule.enabled = !!rule.enabled;
                rule.scopeText = rule.scopes ? rule.scopes.map(scopeName).join(', ') : 'Alle';
                rule.port = rule.in ? rule.localPort : rule.remotePort;
                rule.origin = PolicyText[rule.policy] || 'Lokal';
            }
            render();
        } catch (e) { setState(e.message, ''); }
    }
    async function change(params) {
        working = true; render();
        setState('Wird geändert, danach prüft der Agent die Verbindung …', 'maint');
        let r;
        try {
            const res = await fetch(`${base}?handler=Firewall`, { method: 'POST', headers: { Accept: 'application/json', RequestVerificationToken: token }, body: new URLSearchParams(params) });
            r = res.ok ? await res.json() : { ok: false, message: res.status === 403 ? 'Keine Berechtigung.' : `Fehler ${res.status}` };
        } catch { r = { ok: false, message: 'Bastion ist gerade nicht erreichbar.' }; }
        working = false;
        await load(!r.ok && !stand.offline);
        return r;
    }
    const toast = r => window.bastionToast(r.message, r.ok ? 'ok' : 'error', r.ok ? 5000 : 12000);
    const usable = () => canAct && !working;

    // ---- Profile ----
    function toggle(on, enabled, label, fn) {
        const box = el('label', 'asg-switch');
        const input = Object.assign(el('input'), { type: 'checkbox', checked: on, disabled: !enabled });
        input.setAttribute('aria-label', label);
        // Der Schalter springt erst um, wenn das Gerät die Änderung bestätigt hat.
        input.addEventListener('click', ev => { ev.preventDefault(); fn(!on); });
        box.append(input, el('span', 'asg-switch-track'));
        return box;
    }
    const Default = { block: 'blockieren', allow: 'zulassen', all: 'alles blockieren' };
    function profileCard(p) {
        const on = !!p.enabled, title = p.key === 'all' ? 'Firewall' : scopeName(p.key);
        const card = el('section', 'card fw-profile' + (on ? '' : ' off'));
        const head = el('header');
        head.innerHTML = icon(Shield, on ? 'M8.5 12l2.5 2.5 4.5-5' : 'M9.5 9.5l5 5M14.5 9.5l-5 5');
        head.append(el('h3', '', title));
        if (p.active && p.key !== 'all') head.append(el('span', 'badge ok', 'Gerade aktiv'));
        head.append(toggle(on, usable() && !stand.offline && !p.policy, `${title} ein- oder ausschalten`, v => switchProfile(p, title, v)));
        const text = el('p');
        text.append('Eingehend ', el('b', '', on ? Default[p.inbound] || '–' : 'alles offen'), ' · Ausgehend ', el('b', '', on ? Default[p.outbound] || '–' : 'zulassen'));
        card.append(head, text);
        const note = (path, value, cls = '') => { const n = el('span', 'fw-hint ' + cls); n.innerHTML = icon(path); n.append(value); card.append(n); };
        if (p.policy) note(Lock, p.policy === 'gpo' ? 'Von einer Gruppenrichtlinie vorgegeben' : 'Von der Geräteverwaltung (MDM) vorgegeben');
        if (p.onlyPolicyRules) note(Warn, 'Es gelten nur Regeln aus der Richtlinie, lokale wirken nicht');
        if (!on) note(Warn, p.key === 'public' ? 'Ausgeschaltet: In fremden Netzen ist das Gerät offen' : 'Ausgeschaltet: Regeln wirken hier nicht', 'bad');
        return card;
    }
    async function switchProfile(p, title, on) {
        const name = p.key === 'all' ? 'Firewall' : `Firewall für „${title}“`;
        const text = !on ? 'Danach ist das Gerät für andere im Netz offen, soweit dort Dienste laufen.'
            : state.kind === 'ufw' || state.kind === 'firewalld' ? 'Was keine Regel erlaubt, ist danach von außen gesperrt, zum Beispiel SSH oder eine Weboberfläche. Bastion prüft nur, ob der Agent verbunden bleibt.'
                : 'Was keine Regel erlaubt, ist danach von außen gesperrt.';
        if (!await window.bastionConfirm(text, { title: `${name} ${on ? 'einschalten' : 'ausschalten'}?`, ok: on ? 'Einschalten' : 'Ausschalten', danger: !on })) return;
        toast(await change({ op: 'profile', profile: p.key, on: on ? '1' : '0' }));
    }

    // ---- Regeln ----
    const bulk = canAct && window.bastionBulk($('rows').closest('table'), {
        one: 'Regel', many: 'Regeln', text: 'Die Regeln gibt es danach am Gerät nicht mehr.', remove: r => change({ op: 'delete', rule: r.id }),
    });
    function visible() {
        const q = $('filter').value.trim().toLowerCase(), scope = $('scope').value, enabled = $('enabled').value;
        return state.rules.filter(r => r.in === (dir === 'in')
            && (!r.scopes || window.bastionPick.has(scope, r.scopes))
            && window.bastionPick.has(enabled, r.enabled ? '1' : '0')
            && (!q || [r.name, r.program, r.port, r.remote, r.extra].some(v => v?.toLowerCase().includes(q))));
    }
    function render() {
        if (!state) return;
        $('note').hidden = !state.note; $('note').textContent = state.note || '';
        $('profiles').replaceChildren(...state.profiles.map(profileCard));
        $('profiles').classList.toggle('single', state.profiles.length === 1);
        fillScopes();
        const inbound = state.rules.filter(r => r.in).length, outbound = state.rules.length - inbound;
        root.querySelectorAll('[data-dir]').forEach(b => {
            if (!b.closest('[data-fw-dir]')) return;
            b.setAttribute('aria-pressed', String(b.dataset.dir === dir));
            b.textContent = b.dataset.dir === 'in' ? `Eingehend ${inbound}` : `Ausgehend ${outbound}`;
        });
        $('dir').hidden = ['firewalld', 'mac'].includes(state.kind);
        const list = visible(), all = dir === 'in' ? inbound : outbound;
        $('title').textContent = `Regeln (${list.length === all ? all : `${list.length} von ${all}`})`;
        root.querySelectorAll('th[data-sort]').forEach(th => { th.dataset.dir = th.dataset.sort === sort.key ? (sort.dir > 0 ? 'asc' : 'desc') : ''; });
        const text = v => v === true ? '0' : v === false ? '1' : String(v ?? '');
        const compare = new Intl.Collator(bastionLang.numbers, { numeric: true, sensitivity: 'base' }).compare;
        list.sort((a, b) => compare(text(a[sort.key]), text(b[sort.key])) * sort.dir || compare(a.name, b.name));
        $('rows').replaceChildren(...list.map(ruleRow));
        if (!list.length) {
            const td = el('td', 'muted', state.rules.length ? 'Keine passende Regel.' : 'Keine Regeln.');
            td.colSpan = bulk ? 10 : 9;
            const tr = el('tr'); tr.append(td); $('rows').append(tr);
        }
        if (state.more) {
            const td = el('td', 'muted', `${state.more} weitere Regeln passen nicht in die Übersicht.`);
            td.colSpan = bulk ? 10 : 9;
            const tr = el('tr'); tr.append(td); $('rows').append(tr);
        }
        if ($('add')) $('add').disabled = !usable() || !kind.fields.length;
    }
    function fillScopes() {
        const select = $('scope'), scopes = state.scopes || [];
        select.hidden = !scopes.length;
        if (select.options.length === scopes.length + 1) return;
        select.replaceChildren(new Option(state.kind === 'firewalld' ? 'Alle Zonen' : 'Alle Profile', ''), ...scopes.map(s => new Option(scopeName(s), s)));
    }
    function ruleRow(r) {
        const tr = el('tr', r.enabled ? '' : 'fw-off');
        const why = r.policy ? `Kommt aus: ${PolicyText[r.policy]}` : r.locked ? (state.kind === 'windows' || state.kind === 'mac' ? 'Regel des Bastion-Agents, sie ist geschützt' : 'Lässt sich hier nicht ändern') : '';
        const on = el('td');
        on.append(toggle(r.enabled, usable() && kind.toggle && !why, `Regel ${r.name} ein- oder ausschalten`, async v => toast(await change({ op: 'rule', rule: r.id, on: v ? '1' : '0' }))));
        const name = el('td');
        const title = el('span', 'sw-name', r.name);
        if (r.description) title.title = r.description;
        const sub = [r.program || (state.kind === 'windows' ? 'Jedes Programm' : ''), r.extra].filter(Boolean).join(' · ');
        name.append(title);
        if (sub) { const s = el('span', 'muted fine sw-path', sub); s.title = sub; name.append(s); }
        const action = el('td'); action.append(el('span', 'badge ' + (r.allow ? 'ok' : 'bad'), r.allow ? 'Zulassen' : 'Blockieren'));
        const remote = el('td', 'fw-remote', (r.remote || 'Alle').replaceAll('LocalSubnet', 'Lokales Subnetz'));
        remote.title = r.remote || '';
        const other = r.in ? r.remotePort : r.localPort;
        const port = el('td', 'mono fw-port', r.port || (!r.protocol || ['TCP', 'UDP'].includes(r.protocol) ? 'Alle' : '–'));
        port.title = other ? `${r.in ? 'Port der Gegenstelle' : 'Port am Gerät'}: ${other}` : r.port || '';
        const act = el('td', 'live-actions');
        if (why) { const lock = el('span', 'fw-lock'); lock.dataset.tip = why; lock.innerHTML = icon(Lock); act.append(lock); }
        else if (canAct) {
            const b = el('button', 'icon-button' + (kind.edit ? '' : ' danger'));
            b.type = 'button'; b.disabled = !usable();
            b.dataset.tip = kind.edit ? 'Bearbeiten' : 'Löschen'; b.setAttribute('aria-label', `${b.dataset.tip}: ${r.name}`);
            b.innerHTML = icon(kind.edit ? 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4' : 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13');
            b.addEventListener('click', () => kind.edit ? openDialog(r) : remove(r));
            act.append(b);
        }
        if (bulk) tr.append(why || working ? bulk.cell() : bulk.cell(r.id, r.name, r));
        tr.append(on, name, action, el('td', '', r.scopeText), el('td', '', r.protocol || 'Alle'), port, remote, el('td', 'muted', r.origin), act);
        return tr;
    }
    async function remove(r) {
        if (!await window.bastionConfirm(`„${r.name}“ gibt es danach am Gerät nicht mehr.`, { title: 'Regel löschen?', ok: 'Löschen', danger: true })) return false;
        const result = await change({ op: 'delete', rule: r.id });
        toast(result);
        return result.ok;
    }

    // ---- Dialog ----
    const dialog = $('dialog'), form = $('form');
    let editing = null;
    function openDialog(rule) {
        editing = rule;
        form.reset();
        $('error').hidden = true;
        const f = form.elements;
        dialog.querySelector('h2').textContent = rule ? 'Regel bearbeiten' : 'Regel anlegen';
        $('save').textContent = rule ? 'Speichern' : 'Regel anlegen';
        $('delete').hidden = !rule || !!rule.builtin;
        for (const field of dialog.querySelectorAll('[data-fw-field]')) field.hidden = !kind.fields.includes(field.dataset.fwField);
        $('scopes-label').textContent = kind.scopes || 'Profile';
        $('scopes').replaceChildren(...(state.scopes || []).map(s => {
            const label = el('label');
            const box = Object.assign(el('input'), { type: 'checkbox', name: 'scope', value: s });
            box.checked = rule ? !rule.scopes || rule.scopes.includes(s) : state.kind === 'windows' ? s !== 'public' : s === state.scopes[0];
            label.append(box, ` ${scopeName(s)}`);
            return label;
        }));
        const protocols = [...(kind.protocols || [])];
        if (rule?.protocol && !protocols.includes(rule.protocol)) protocols.push(rule.protocol);
        f.protocol.replaceChildren(...protocols.map(p => new Option(p || 'Alle', p)));
        f.protocol.value = rule ? rule.protocol || '' : protocols.includes('TCP') ? 'TCP' : protocols[0] ?? '';
        f.name.value = rule?.name || ''; f.port.value = rule?.port || ''; f.program.value = rule?.program || ''; f.remote.value = rule?.remote || '';
        f.dir.value = rule ? (rule.in ? 'in' : 'out') : dir;
        f.action.value = rule && !rule.allow ? 'block' : 'allow';
        $('program-label').textContent = state.kind === 'mac' ? 'Programm' : 'Programm (leer = jedes)';
        f.program.placeholder = state.kind === 'mac' ? '/Applications/Beispiel.app' : 'C:\\Programme\\Beispiel\\server.exe';
        // Die Richtung einer Regel steht in Windows fest, bei mitgelieferten auch alles, was sie ausmacht.
        f.dir.forEach(r => { r.disabled = !!rule; });
        for (const n of ['name', 'protocol', 'port', 'program']) f[n].disabled = !!rule?.builtin;
        const hints = [];
        if (rule?.builtin) hints.push('Diese Regel gehört zu Windows oder einem Programm. Ändern lassen sich Aktion, Profile und Gegenstelle.');
        if (rule?.extra) hints.push(`Weitere Bedingungen bleiben erhalten: ${rule.extra}.`);
        $('hint').textContent = hints.join(' '); $('hint').hidden = !hints.length;
        sync();
        dialog.showModal();
        (kind.fields.includes('name') && !rule?.builtin ? f.name : form.querySelector('[data-fw-field]:not([hidden]) input:not(:disabled)'))?.focus();
    }
    function sync() {
        const f = form.elements;
        $('port-label').textContent = f.dir.value === 'out' ? 'Port der Gegenstelle' : 'Port am Gerät';
        f.port.disabled = !!editing?.builtin || !['TCP', 'UDP'].includes(f.protocol.value) && !(state.kind === 'ufw');
        if (f.port.disabled && !editing?.builtin) f.port.value = '';
    }
    form?.addEventListener('change', sync);
    form?.addEventListener('submit', async ev => {
        ev.preventDefault();
        const f = form.elements, error = text => { $('error').textContent = text; $('error').hidden = false; };
        const scopes = [...form.querySelectorAll('[name="scope"]:checked')].map(b => b.value);
        if (kind.fields.includes('scopes') && !scopes.length) return error(`Bitte mindestens ${state.kind === 'firewalld' ? 'eine Zone' : 'ein Profil'} wählen.`);
        if (state.kind === 'windows' && !f.name.value.trim()) return error('Bitte einen Namen eingeben.');
        const params = { op: editing ? 'edit' : 'add', name: f.name.value, dir: f.dir.value, action: f.action.value, scopes: scopes.join(','),
            protocol: f.protocol.value, port: f.port.value, program: f.program.value, remote: f.remote.value };
        if (editing) params.rule = editing.id;
        const wide = !editing && params.action === 'allow' && params.dir === 'in' && state.kind === 'windows' && !params.port.trim() && !params.program.trim() && !params.remote.trim();
        if (wide && !await window.bastionConfirm('Ohne Port, Programm und Gegenstelle lässt die Regel alles von überall herein.', { title: 'Wirklich alles zulassen?', ok: 'Trotzdem anlegen', danger: true })) return;
        $('error').hidden = true;
        const label = $('save').textContent;
        $('save').disabled = true; $('save').textContent = 'Wird geprüft …';
        const r = await change(params);
        $('save').disabled = false; $('save').textContent = label;
        if (!r.ok) return error(r.message);
        dialog.close();
        toast(r);
    });
    $('delete')?.addEventListener('click', async () => { if (await remove(editing)) dialog.close(); });
    $('add')?.addEventListener('click', () => openDialog(null));

    // ---- Bedienung ----
    root.querySelectorAll('[data-fw-dir] button').forEach(b => b.addEventListener('click', () => { dir = b.dataset.dir; render(); }));
    root.querySelectorAll('th[data-sort]').forEach(th => th.addEventListener('click', () => {
        sort = sort.key === th.dataset.sort ? { key: sort.key, dir: -sort.dir } : { key: th.dataset.sort, dir: 1 };
        render();
    }));
    $('filter').addEventListener('input', render);
    $('scope').addEventListener('change', render);
    $('enabled').addEventListener('change', render);
    stand = window.bastionStand({ root, setState, load });
    load();
})();
