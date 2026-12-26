// Swagger-Seite der API (ab 0.93.0): eigene Suche über alle Funktionen, Hell/Dunkel und das Formular-Token für Aufrufe ohne API-Key.
(() => {
    'use strict';
    const box = document.getElementById('api-docs'), search = document.querySelector('[data-docs-search]'), count = document.querySelector('[data-docs-count]');
    document.querySelector('[data-docs-theme]').addEventListener('click', () => {
        const next = document.documentElement.dataset.theme === 'light' ? 'dark' : 'light';
        document.documentElement.dataset.theme = next;
        try { localStorage.setItem('bastion-theme', next); } catch { }
    });

    // Swagger filtert von sich aus nur nach dem Bereich. Hier zählen auch Weg, Name und Beschreibung, jedes Wort für sich.
    const text = (op, tag) => [tag, op.get('method'), op.get('path'), op.getIn(['operation', 'operationId']), op.getIn(['operation', 'summary']), op.getIn(['operation', 'description'])].join(' ').toLowerCase();
    const filter = (tags, phrase) => {
        const words = phrase.toLowerCase().split(/\s+/).filter(Boolean);
        return tags.map((group, tag) => group.set('operations', group.get('operations').filter(op => { const t = text(op, tag); return words.every(w => t.includes(w)); }))).filter(group => group.get('operations').size > 0);
    };
    // Erst beim Senden, sonst stünde das Token im angezeigten curl-Befehl.
    const send = window.fetch.bind(window);
    window.fetch = (to, options = {}) => {
        const address = new URL(typeof to === 'string' ? to : to.url, location.href);
        if (address.origin !== location.origin || !address.pathname.startsWith('/api/v1/')) return send(to, options);
        const headers = new Headers(options.headers ?? (typeof to === 'string' ? undefined : to.headers));
        headers.set('RequestVerificationToken', box.dataset.token);
        return send(to, { ...options, headers });
    };
    const ui = window.SwaggerUIBundle({
        url: box.dataset.url, domNode: box, deepLinking: true, docExpansion: 'none', defaultModelsExpandDepth: -1, filter: true, validatorUrl: null, tryItOutEnabled: false, displayRequestDuration: true,
        plugins: [{ fn: { opsFilter: filter } }],
        onComplete: () => tally(),
    });
    function tally() {
        const spec = ui.specSelectors.taggedOperations(), n = (search.value.trim() ? filter(spec, search.value) : spec).reduce((sum, g) => sum + g.get('operations').size, 0);
        count.textContent = n === 1 ? count.dataset.one : count.dataset.many.replace('{0}', n);
        return n;
    }
    let timer = 0;
    search.addEventListener('input', () => {
        clearTimeout(timer);
        timer = setTimeout(() => {
            ui.layoutActions.updateFilter(search.value.trim() || true);
            const n = tally();
            // Wenige Treffer stehen gleich offen da.
            const open = search.value.trim() && n <= 60;
            filter(ui.specSelectors.taggedOperations(), search.value).forEach((_, tag) => ui.layoutActions.show(['operations-tag', tag], !!open));
        }, 200);
    });
})();
