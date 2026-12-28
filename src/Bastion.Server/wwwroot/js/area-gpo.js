// „Gruppenrichtlinien“ im Reiter „System“ (ab 0.103.0): was an diesem Gerät wirklich ankommt, was nicht und warum. Ältere Agents melden nur, was angewendet wurde, dort bleibt die alte Liste.
(() => {
    'use strict';
    const root = document.querySelector('[data-system][data-gpo]');
    if (!root) return;
    const { el } = window.bastionDom, Page = root.dataset.base, kit = window.bastionAdKit(Page), { I, raw, badge, name, link, when, item, notice } = kit, refresh = root.dataset.gpo === 'refresh';
    const policy = r => data.directory && r.item ? `/devices/${data.directory}?tab=ad&ad=pol&policy=${r.id}` : null;
    let data = null;
    const table = kit.grid('device-gpo', {
        id: r => `${r.id}|${r.user ?? ''}`, title: r => r.name, one: 'Richtlinie', many: 'Richtlinien', none: 'Für dieses Gerät gibt es keine Gruppenrichtlinien.', open: r => details(r),
        menu: ([r], x, y) => window.bastionMenu(x, y, r.name, [item('show', I.info, 'Einzelheiten') + (data.directory && r.item ? item('why', I.info, 'Warum? …') : ''), policy(r) ? item('open', I.doc, 'Richtlinie öffnen') + item('tab', I.tab, 'In neuem Tab öffnen') : '', item('name', I.copy, 'Namen kopieren') + item('id', I.copy, 'GUID kopieren')], a => a === 'show' ? details(r) : a === 'why' ? why(r) : a === 'open' ? location.assign(policy(r)) : a === 'tab' ? open(policy(r), '_blank', 'noopener') : window.bastionDom.copy(a === 'id' ? `{${r.id.toUpperCase()}}` : r.name)),
        cols: [{ t: 'Richtlinie', k: 'name', v: r => r.name, c: r => name('doc', r.name) }, { t: 'Gilt für', k: 'user', v: r => r.user ?? '', f: r => r.user ?? bastionSay('Computer'), c: r => r.user ? raw('span', null, r.user) : 'Computer' }, { t: 'Stand', k: 'state', f: r => r.text, c: r => badge(r) }, { t: 'Warum', k: 'why', v: r => r.why, c: r => r.why }, { t: 'Verknüpft mit', k: 'path', v: r => r.path, c: r => r.path && raw('span', null, r.path) }, { t: 'Reihenfolge', k: 'order', v: r => r.order, kind: 'num', c: r => r.order ? String(r.order) : null, hide: true },
            { act: true, c: r => data.directory && r.item ? kit.iconButton(I.info, 'Warum?', () => why(r)) : null }],
    });
    const why = r => kit.why(`/devices/${data.directory}`, r.id, r.item);
    const details = r => window.bastionDetails(r.name, [{ title: '', facts: [['Richtlinie', r.name], ['Gilt für', r.user ?? 'Computer'], ['Stand', r.text, 0, r.tone], ['Warum', r.why], ['Verknüpft mit', r.full, 1], ['GUID', `{${r.id.toUpperCase()}}`, 1]].filter(f => f[1]).map(([n, value, mono, b]) => ({ name: n, value, mono: !!mono, badge: b || '' })) }]);
    const hold = el('div', 'ad ad-device');
    async function load() {
        const r = await kit.ask('Gpo');
        if (!r.ok) { if (!data) hold.replaceChildren(el('p', 'muted', r.message)); return; }
        data = r.data;
        const run = when(data.run);
        root.querySelector('[data-sys-text]').textContent = `Was auf diesem Gerät wirklich ankommt und was nicht.${!run ? '' : data.server ? ` Zuletzt verarbeitet am ${run}, geholt von ${data.server}.` : ` Zuletzt verarbeitet am ${run}.`}`;
        hold.replaceChildren(...data.problem ? [notice('warn', 'Nicht alles ließ sich lesen.', data.problem)] : [], table.box);
        table.set(data.rows);
    }
    window.bastionAreas.add('sys.policies', {
        view: () => ({ box: hold, set: () => { load(); } }),
        extra: ctx => refresh && ctx.online ? [{ label: 'Richtlinien neu laden', run: async () => { await kit.run('GpoRefresh', {}); load(); } }] : [],
        /** „Live abfragen“ holt den genauen Stand gleich mit. */
        live: async () => { const r = await kit.post('AdLive', { kind: 'gpo.result' }); if (!r.ok) window.bastionToast(r.message, 'error', 9000); },
    });
})();
