// Markdown aus dem KI-Chat (ab 0.113.0): bastionAiText(text, knöpfe) liefert ein fertiges Element, bastionAiLinks(element, namen) macht bekannte Geräte und Kunden darin anklickbar.
// Was die KI schreibt, kommt nie als HTML auf die Seite, sondern Stück für Stück als Text.
(() => {
    'use strict';
    const { el } = window.bastionDom;
    function inline(line) {
        const out = [];
        const pattern = /`([^`]+)`|\*\*(.+?)\*\*|(?<![\w*])\*([^*\s][^*]*)\*(?![\w*])|\[([^\]]+)\]\(([^)\s]+)\)/g;
        let at = 0;
        for (const m of line.matchAll(pattern)) {
            if (m.index > at) out.push(line.slice(at, m.index));
            if (m[1] !== undefined) out.push(el('code', '', m[1]));
            else if (m[2] !== undefined) out.push(el('strong', '', ...inline(m[2])));
            else if (m[3] !== undefined) out.push(el('em', '', ...inline(m[3])));
            else out.push(link(m[4], m[5]));
            at = m.index + m[0].length;
        }
        if (at < line.length) out.push(line.slice(at));
        return out;
    }
    /** Ein Link nach draußen könnte Daten mitnehmen, wenn ein Gerät der KI etwas untergeschoben hat. Deshalb sieht man die Adresse, bevor man klickt. */
    function link(label, address) {
        if (/^\/(?![/\\])/.test(address)) { const a = el('a', '', label); a.href = address; return a; }
        return el('span', '', label === address ? '' : label + ' ', el('code', '', address));
    }
    const cells = row => row.trim().replace(/^\||\|$/g, '').split('|').map(c => c.trim());
    /** tools(code, sprache) liefert die Knöpfe zu einem Codeblock. */
    function markdown(source, tools) {
        const box = el('div', 'ai-text'), lines = source.replace(/\r/g, '').split('\n');
        for (let i = 0; i < lines.length;) {
            const line = lines[i];
            let m;
            if (!line.trim()) { i++; continue; }
            if (/^\s*```/.test(line)) {
                const code = [], spoken = line.replace(/^\s*```\s*/, '').trim().toLowerCase();
                for (i++; i < lines.length && !/^\s*```/.test(lines[i]); i++) code.push(lines[i]);
                i++;
                const whole = code.join('\n');
                box.append(el('div', 'ai-code', el('div', 'ai-code-do', ...tools(whole, spoken)), el('pre', '', whole)));
            } else if ((m = /^(#{1,6})\s+(.*)$/.exec(line))) { box.append(el('h' + Math.min(6, m[1].length + 2), '', ...inline(m[2]))); i++; }
            else if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) { box.append(el('hr')); i++; }
            else if (line.includes('|') && /^\s*\|?\s*:?-{2,}/.test(lines[i + 1] || '')) {
                const head = el('tr', '', ...cells(line).map(c => el('th', '', ...inline(c)))), body = el('tbody');
                for (i += 2; i < lines.length && lines[i].includes('|'); i++) body.append(el('tr', '', ...cells(lines[i]).map(c => el('td', '', ...inline(c)))));
                box.append(el('div', 'ai-table', el('table', 'ai-grid', el('thead', '', head), body)));
            } else if (/^\s*([-*+]|\d+[.)])\s+/.test(line)) {
                const items = [];
                for (; i < lines.length && lines[i].trim(); i++) {
                    if ((m = /^(\s*)([-*+]|\d+[.)])\s+(.*)$/.exec(lines[i]))) items.push([m[1].length > 1, m[3], /\d/.test(m[2])]);
                    else if (items.length) items[items.length - 1][1] += ' ' + lines[i].trim();
                }
                const outer = el(items[0][2] ? 'ol' : 'ul');
                for (const [deep, words, number] of items) {
                    if (!deep || !outer.lastElementChild) { outer.append(el('li', '', ...inline(words))); continue; }
                    const parent = outer.lastElementChild;
                    if (!/^[OU]L$/.test(parent.lastElementChild?.tagName || '')) parent.append(el(number ? 'ol' : 'ul'));
                    parent.lastElementChild.append(el('li', '', ...inline(words)));
                }
                box.append(outer);
            } else {
                const part = [];
                for (; i < lines.length && lines[i].trim() && !/^\s*(```|#{1,6}\s|[-*+]\s|\d+[.)]\s)/.test(lines[i]); i++) part.push(lines[i]);
                if (part.length === 0) part.push(lines[i++]);
                const p = el('p');
                part.forEach((l, n) => { if (n) p.append(el('br')); p.append(...inline(l)); });
                box.append(p);
            }
        }
        return box;
    }

    let known = null, pattern = null;
    /** names = { Name: Seite }. Ganze Wörter, und nichts in Links oder Code. */
    function links(box, names) {
        const all = Object.keys(names);
        if (!all.length) return box;
        const key = all.length + all[all.length - 1];
        if (key !== known) {
            known = key;
            pattern = new RegExp('(?<![\\p{L}\\p{N}_./-])(?:' + all.sort((a, b) => b.length - a.length).map(n => n.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|') + ')(?![\\p{L}\\p{N}_/-])', 'gu');
        }
        const walk = document.createTreeWalker(box, NodeFilter.SHOW_TEXT, { acceptNode: n => n.parentElement.closest('a, pre, button') ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT }), texts = [];
        while (walk.nextNode()) texts.push(walk.currentNode);
        for (const node of texts) {
            const parts = []; let at = 0;
            for (const m of node.data.matchAll(pattern)) {
                if (m.index > at) parts.push(node.data.slice(at, m.index));
                const a = el('a', '', m[0]); a.href = names[m[0]]; parts.push(a);
                at = m.index + m[0].length;
            }
            if (parts.length) node.replaceWith(...parts, node.data.slice(at));
        }
        return box;
    }
    window.bastionAiText = markdown;
    window.bastionAiLinks = links;
})();
