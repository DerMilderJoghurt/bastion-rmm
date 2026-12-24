// Symbolkachel einer Gerätekategorie (ab 0.70.2): bastionKind({ label, icon, color }) baut sie, die Farbe kommt aus der Klasse „kc-…“.
window.bastionKind = look => {
    const tile = document.createElement('span');
    tile.className = 'kic kc-' + (look?.color ?? 'grau');
    tile.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path /></svg>';
    if (look) { tile.title = look.label; tile.querySelector('path').setAttribute('d', look.icon); }
    return tile;
};
