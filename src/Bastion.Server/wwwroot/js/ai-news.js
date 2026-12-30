// KI-Chat auf allen Seiten (ab 0.113.0): Zahl der ungelesenen Antworten in der Seitenleiste und eine Meldung, wenn eine Antwort fertig ist, während man woanders ist.
(() => {
    'use strict';
    /** Knopf „KI fragen“ zu einem Gerät (device), einem Check (check, „Gerät.Check“) oder einem Lauf (job). Ohne KI-Chat gibt es die Funktion nicht. */
    const Icon = 'M12 3l1.8 4.7L18.5 9.5 13.8 11.3 12 16l-1.8-4.7L5.5 9.5l4.7-1.8zM19 15l.8 2.2L22 18l-2.2.8L19 21l-.8-2.2L16 18l2.2-.8z';
    window.bastionAiAsk = (kind, id, cls = 'button secondary small') => { const a = window.bastionDom.el('a', cls, window.bastionDom.icon(Icon), ' KI fragen'); a.href = `/assistant#ask=${kind}:${id}`; return a; };
    window.bastionAiAsk.icon = Icon;
    const badge = () => document.querySelector('[data-ai-count]');
    if (!badge()) return;
    const Told = 'bastion.ai.told', Count = 'bastion.ai.count:' + (document.body.dataset.user || '');
    const Says = { done: 'Die Antwort der KI ist fertig.', plan: 'Die KI wartet auf deine Entscheidung.', error: 'Die KI konnte nicht antworten.' };
    const read = () => { try { return JSON.parse(localStorage.getItem(Told) || '[]'); } catch { return []; } };
    function show(n) {
        const b = badge();
        if (!b) return;
        b.hidden = !n; b.textContent = n > 99 ? '99+' : n;
        b.closest('a').setAttribute('aria-label', n ? `KI-Chat, ${n} ungelesen` : 'KI-Chat');
    }
    // Bis die Antwort da ist, gilt die Zahl der Seite davor.
    try { show(Number(sessionStorage.getItem(Count)) || 0); } catch { /* geht auch ohne */ }
    /** Steht dieser Chat gerade offen da, auch wenn er noch lädt? */
    const open = id => !!window.bastionAiOpen?.(id) || location.pathname === '/assistant' && location.hash.startsWith('#' + id);
    let busy = false, turn = 0, clock = null;
    // Ist etwas in Arbeit, fragt die Seite oft, sonst selten. Der Takt beginnt neu, sobald sich das ändert, sonst gälte noch die lange Pause.
    function pace(now) { busy = now; clock?.stop(); clock = window.bastionFresh.every(look, { seconds: () => busy ? 3 : 30, always: true }); }
    async function look() {
        const mine = ++turn;
        const r = await fetch('/api/ai/news', { cache: 'no-store' }).catch(() => null);
        if (!r?.ok || r.redirected) return;
        const d = await r.json();
        // Eine neuere Anfrage ist schon unterwegs, ihre Zahl gilt.
        if (mine !== turn) return;
        if (d.running !== busy) pace(d.running);
        show(d.unread);
        try { sessionStorage.setItem(Count, d.unread); } catch { /* geht auch ohne */ }
        // Mehrere offene Tabs: Es meldet nur der, der es zuerst sieht.
        const told = read(), news = d.news.filter(n => !told.includes(n.key));
        if (!news.length || document.hidden) return;
        try { localStorage.setItem(Told, JSON.stringify([...told, ...news.map(n => n.key)].slice(-60))); } catch { return; }
        for (const n of news) if (!open(n.chat)) window.bastionToast(Says[n.kind], n.kind === 'error' ? 'error' : n.kind === 'plan' ? 'warn' : 'ok', 12000, { title: n.title, link: { href: '/assistant#' + n.chat, text: 'Chat öffnen' } });
    }
    window.bastionAiNews = () => look();
    pace(false);
    document.addEventListener('visibilitychange', () => { if (!document.hidden) look(); });
    look();
})();
