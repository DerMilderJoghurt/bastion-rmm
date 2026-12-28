// Übersetzt Texte, die erst im Browser ankommen, etwa Werte aus dem Inventar oder Meldungen direkt vom Agent (ab 0.73.0).
// In anderen Sprachen hängt der Server die Einträge der Sprachdatei an. Gleiche Regeln wie TextPatterns.cs: „Dienst Spooler beendet“ passt zu „Dienst {0} beendet“.
(() => {
    'use strict';
    const words = new Map(), patterns = new Map(), said = new Map();
    const sentence = /(?<![\p{L}\d])(?:der|die|das|den|dem|des|ein|eine|einen|einer|ist|sind|hat|wird|werden|nicht|für|mit|von|vom|auf|im|am|zum|zur|zu|bei|aus|nach|und|oder|noch|nur|es|ich|sich|kein|keine|alle|alles|diese|diesem|diesen|dieser|dieses|als|bis|wenn|über|unter|vor|seit|ohne|durch|kann|wurde|worden|du|dein|deine)(?![\p{L}\d])/u;
    const slot = /\{(\d+)\}/g, word = /\p{L}{2,}/gu;
    // Leerraum und Trennzeichen am Rand gehören nicht zum Text.
    const edge = /^([\s·:,;|/–).]*)([\s\S]*?)([\s·:,;|/–(]*)$/;

    window.bastionWords = entries => {
        for (const [key, text] of Object.entries(entries)) {
            words.set(key, text);
            if (!/\{\d+\}/.test(key)) continue;
            const found = key.replace(slot, ' ').match(word);
            if (!found) continue;
            const anchor = found.reduce((a, b) => b.length > a.length ? b : a), list = patterns.get(anchor) ?? [];
            list.push({ key, text, letters: found.join('').length });
            patterns.set(anchor, list);
        }
        for (const list of patterns.values()) list.sort((a, b) => b.letters - a.letters || b.key.length - a.key.length);
    };
    /** Reicht ein eingesetzter Wert über das Ende eines Satzes? Gilt für den letzten Aufruf von match. */
    let across = false;
    function match(text, depth) {
        let best = null, hit = null, wide = false;
        for (const w of new Set(text.match(word) ?? [])) {
            for (const p of patterns.get(w) ?? []) {
                if (best && p.letters <= best.letters) break;
                p.match ??= new RegExp('^' + p.key.split(/\{\d+\}/).map(s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('([^]+?)') + '$', 'd');
                const m = p.match.exec(text);
                if (m) { best = p; hit = m; break; }
            }
        }
        if (!best) { across = false; return null; }
        const order = [...best.key.matchAll(slot)].map(m => m[1]);
        // „{0} und {1}“ passt auf fast alles: Da muss mindestens ein Wert eine Zahl oder ein bekannter Text sein.
        let half = false, sure = best.letters >= 5;
        const result = best.text.replace(slot, (all, n) => {
            const i = order.indexOf(n) + 1;
            if (!i) return all;
            const before = text[hit.indices[i][0] - 1];
            if (depth > 3 || '„"\\/'.includes(before || ' ')) { sure ||= depth <= 3; return hit[i]; }
            const other = swap(hit[i], depth + 1);
            sure ||= other !== hit[i] || /\d/.test(other) || words.has(other) || /^\S+\/\S+$/.test(other); // Zeitzone
            half ||= best.letters < 12 && other === hit[i] && hit[i].includes(' ') && sentence.test(hit[i]);
            half ||= best.letters < 12 && hit[i].includes(' · ');
            wide ||= joints.test(hit[i]);
            return other;
        });
        // Lieber ganz deutsch als halb übersetzt.
        across = wide;
        return half || !sure ? null : result;
    }
    // Zeilen, Angaben und Sätze hintereinander, jede für sich übersetzt.
    const joints = /(\n+| · |(?<=[.!?]) (?=[\p{Lu}„\d]))/u;
    function find(text, depth) {
        const fixed = words.get(text);
        if (fixed != null) return fixed;
        // Gleiche Regel wie TextPatterns.Find: Reicht ein Wert über mehrere Sätze, zuerst jeden Satz für sich versuchen.
        const whole = match(text, depth);
        if (whole != null && !across || depth > 3) return whole;
        const parts = text.split(joints);
        if (parts.length > 1) {
            let changed = false;
            for (let i = 0; i < parts.length; i += 2) {
                const other = swap(parts[i], depth + 1);
                if (other === parts[i] && other.includes(' ') && sentence.test(other)) return whole;
                changed ||= other !== parts[i];
                parts[i] = other;
            }
            return changed ? parts.join('') : whole;
        }
        if (whole != null) return whole;
        const list = text.split(', ');
        return list.length > 1 && list.every(t => words.has(t)) ? list.map(t => words.get(t)).join(', ') : null;
    }
    function swap(text, depth) {
        const [, before, core, after] = edge.exec(text);
        if (!/\p{L}/u.test(core)) return text;
        const other = find(core.replace(/[^\S\n]+/g, ' '), depth);
        return other == null ? text : before + other + after;
    }
    // Zahlen, die der Server oder ein Agent deutsch geschrieben hat. Gleiche Regeln wie Texts.Numbers.
    const thousands = /(?<![\p{L}\d.,/:\-])\d{1,3}(?:\.\d{3}){1,2}(?=,\d+ ?(?:[KMGT]?B\b|%)|\s\p{L}|\s?%)/gu;
    const decimals = /(?<![\p{L}\d,/:\-])(\d{1,3}(?:\u0001\d{3})+|\d+),(\d{1,3})(?=\s?(?:[KMGT]?i?B|Bytes?|%|[KMG]?Hz|[KMG]bit|[KMG]bit\/s|ms|s|V|W|Wh|mWh|°C|h|min|Zoll|inch|inches|dBm)(?![\p{L}\d]))|^(\d{1,3}),(\d)$/gu;
    let group = null;
    function numbers(text) {
        if (window.bastionLang.comma !== '.' || !/\d/.test(text)) return text;
        group ??= new Intl.NumberFormat(window.bastionLang.numbers).formatToParts(1000000).find(p => p.type === 'group')?.value ?? '';
        return text.replace(thousands, n => n.replaceAll('.', '\u0001')).replace(decimals, (all, a, b, c, d) => c ? `${c}.${d}` : `${a}.${b}`).replaceAll('\u0001', group);
    }
    // Zurück zum deutschen Text: Spalten und Filter merkt sich Bastion auf Deutsch, damit sie in jeder Sprache passen.
    // Heißen zwei Texte in der anderen Sprache gleich, zählt der von hier. Der andere steht im Tabellenkopf als data-col.
    const Heads = ['Typ', 'Verbindungen', 'Update', 'Slot', 'Schweregrad', 'Zeitpunkt', 'Port', 'Ebene', 'Wechsel', 'Arbeitsspeicher', 'Disk', 'Erstellt am', 'Erstellt', 'Image', 'Leistung'];
    let back = null;
    window.bastionGerman = text => {
        if (!words.size) return text;
        if (!back) { back = new Map(); for (const [key, other] of words) { const old = back.get(other); if (!old || key.length < old.length) back.set(other, key); } for (const head of Heads) back.set(words.get(head) ?? head, head); }
        return back.get(text) ?? text;
    };
    window.bastionSay = text => {
        if (typeof text !== 'string' || !words.size || !text || text.length > 4000) return text;
        let result = said.get(text);
        if (result === undefined) { result = numbers(swap(text, 0)); if (said.size < 20000) said.set(text, result); }
        return result;
    };
})();
