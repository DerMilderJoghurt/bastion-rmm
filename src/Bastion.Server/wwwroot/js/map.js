// Karte ohne fremde Server (ab 0.70.4): Leaflet mit Umrissen aus Natural Earth, für die Weltkarte und „Ort festlegen“.
//   const m = await bastionMap(element, { streets, avoid })
//   m.map        die Leaflet-Karte
//   m.countryAt(lat, lon)  Kürzel des Landes an dieser Stelle, '' = Meer
//   m.redraw()   Ortsnamen neu setzen, avoid() liefert Rechtecke { x, y, w, h } in Bildpunkten, die frei bleiben
(() => {
    'use strict';
    const Base = '/lib/naturalearth/';
    const StreetZoom = 8;
    let data;
    /** TopoJSON → Linienzüge. Jede Grenze steht nur einmal in der Datei. */
    function decode(topo) {
        const { scale: [sx, sy], translate: [tx, ty] } = topo.transform;
        const arcs = topo.arcs.map(a => { let x = 0, y = 0; return a.map(p => [(x += p[0]) * sx + tx, (y += p[1]) * sy + ty]); });
        const arc = i => i >= 0 ? arcs[i] : arcs[~i].slice().reverse();
        const line = ids => ids.reduce((all, i) => all.concat(all.length ? arc(i).slice(1) : arc(i)), []);
        const deep = (ids, n) => n ? ids.map(x => deep(x, n - 1)) : line(ids);
        const depth = { LineString: 0, MultiLineString: 1, Polygon: 1, MultiPolygon: 2 };
        return Object.values(topo.objects)[0].geometries.filter(g => g.type in depth).map(g => ({ type: 'Feature', properties: g.properties || {}, geometry: { type: g.type, coordinates: deep(g.arcs, depth[g.type]) } }));
    }
    const load = () => data ??= Promise.all(['countries', 'states', 'lakes', 'rivers', 'places'].map(async n => {
        const r = await fetch(`${Base}${n}.json`);
        if (!r.ok) throw new Error('Kartendaten fehlen');
        return r.json();
    })).then(([countries, ...rest]) => ({ countries: decode(countries).map(box), states: decode(rest[0]), lakes: decode(rest[1]), rivers: decode(rest[2]), places: rest[3] })).catch(e => { data = null; throw e; });

    function box(f) {
        const polygons = f.geometry.type === 'Polygon' ? [f.geometry.coordinates] : f.geometry.coordinates;
        f.parts = polygons.map(rings => { let a = 180, b = 90, c = -180, d = -90; for (const [x, y] of rings[0]) { a = Math.min(a, x); b = Math.min(b, y); c = Math.max(c, x); d = Math.max(d, y); } return { rings, a, b, c, d }; });
        return f;
    }
    const inside = (ring, x, y) => { let hit = false; for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) { const [xi, yi] = ring[i], [xj, yj] = ring[j]; if ((yi > y) !== (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) hit = !hit; } return hit; };

    window.bastionMap = async (el, { streets = false, avoid = () => [] } = {}) => {
        const geo = await load();
        const css = name => getComputedStyle(el).getPropertyValue(name).trim();
        const map = L.map(el, { zoomControl: false, attributionControl: false, scrollWheelZoom: false, preferCanvas: true, minZoom: 1.5, maxZoom: streets ? 17 : 11, zoomSnap: .25, zoomDelta: 1, worldCopyJump: true, maxBounds: [[-85, -400], [85, 400]], maxBoundsViscosity: 1 });
        map.setView([51.1, 10.4], 5.75);
        const layers = [];
        const style = {
            countries: () => ({ fill: true, fillColor: css('--map-land'), fillOpacity: 1, color: css('--map-border'), weight: 1 }),
            states: () => ({ fill: false, color: css('--map-state'), weight: 1, dashArray: '4 4' }),
            lakes: () => ({ fill: true, fillColor: css('--map-sea'), fillOpacity: 1, color: css('--map-border'), weight: .5 }),
            rivers: () => ({ fill: false, color: css('--map-sea'), weight: 1.2 }),
        };
        for (const [i, name] of ['countries', 'states', 'rivers', 'lakes'].entries()) {
            const pane = map.createPane('geo-' + name);
            pane.style.zIndex = 210 + i; pane.style.pointerEvents = 'none';
            const layer = L.geoJSON({ type: 'FeatureCollection', features: geo[name] }, { interactive: false, renderer: L.canvas({ pane: 'geo-' + name, padding: .3 }), smoothFactor: 1.2, style: style[name] });
            layers.push({ name, layer });
        }
        const labels = map.createPane('geo-labels');
        labels.style.zIndex = 450; labels.style.pointerEvents = 'none'; labels.className += ' map-labels';
        const tiles = streets && L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', { maxNativeZoom: 19, maxZoom: 19, minZoom: StreetZoom, className: 'map-tiles', referrerPolicy: 'strict-origin-when-cross-origin' });

        /** Ab hier zeigt OpenStreetMap die Straßen, die eigenen Umrisse wären dann zu grob. */
        const onStreets = () => !!tiles && map.getZoom() >= StreetZoom;
        function visible() {
            const z = map.getZoom(), s = onStreets();
            for (const { name, layer } of layers) {
                const on = !s && (name === 'countries' || name === 'lakes' && z >= 3 || z >= (name === 'states' ? 5 : 4.5));
                if (on !== map.hasLayer(layer)) on ? map.addLayer(layer) : map.removeLayer(layer);
            }
            if (tiles && s !== map.hasLayer(tiles)) s ? map.addLayer(tiles) : map.removeLayer(tiles);
            el.classList.toggle('streets', s);
        }
        function redraw() {
            labels.replaceChildren();
            if (onStreets()) return;
            const z = map.getZoom(), size = map.getSize(), taken = [...avoid()], bounds = map.getBounds().pad(.02);
            let left = 60;
            for (const [name, , , lat, lon, from] of geo.places) {
                if (from > z + .9 || !left) break;
                if (lat < bounds.getSouth() || lat > bounds.getNorth() || lon < bounds.getWest() || lon > bounds.getEast()) continue;
                const p = map.latLngToContainerPoint([lat, lon]), w = name.length * 7 + 14, area = { x: p.x - 5, y: p.y - 9, w: w + 8, h: 18 };
                if (area.x < 0 || area.x + area.w > size.x || taken.some(t => t.x < area.x + area.w && t.x + t.w > area.x && t.y < area.y + area.h && t.y + t.h > area.y)) continue;
                taken.push(area); left--;
                const at = map.containerPointToLayerPoint(p), e = document.createElement('span');
                e.textContent = name; e.style.transform = `translate(${Math.round(at.x)}px, ${Math.round(at.y)}px)`;
                labels.append(e);
            }
        }
        map.on('zoomstart', () => labels.replaceChildren());
        map.on('zoomend', visible);
        map.on('moveend', redraw);
        visible(); redraw();
        // Mausrad: weich und um den Zeiger herum, ohne die Seite mitzuscrollen.
        let turn = 0, wait = 0;
        window.bastionWheel(el, (e, unit) => {
            turn -= e.deltaY * unit;
            const at = map.mouseEventToContainerPoint(e);
            clearTimeout(wait);
            wait = setTimeout(() => {
                const step = Math.max(-2, Math.min(2, Math.round(turn / 100 * 2) / 2 || Math.sign(turn) * .25)), next = Math.max(map.getMinZoom(), Math.min(map.getMaxZoom(), map.getZoom() + step));
                turn = 0;
                if (next !== map.getZoom()) map.setZoomAround(at, next);
            }, 30);
        });
        new MutationObserver(() => { for (const { name, layer } of layers) layer.setStyle(style[name]()); }).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
        new ResizeObserver(() => { map.invalidateSize({ pan: false }); redraw(); }).observe(el);
        return {
            map, redraw, streets: onStreets,
            countryAt(lat, lon) {
                for (const f of geo.countries) for (const p of f.parts) if (lon >= p.a && lon <= p.c && lat >= p.b && lat <= p.d && inside(p.rings[0], lon, lat) && !p.rings.slice(1).some(r => inside(r, lon, lat))) return f.properties.c || f.properties.n;
                return '';
            },
        };
    };
    /** Knöpfe +, − und „Alles zeigen“. */
    window.bastionMapZoom = (host, map, all) => {
        const box = document.createElement('div');
        box.className = 'map-zoom'; box.setAttribute('role', 'group'); box.setAttribute('aria-label', 'Karte vergrößern');
        for (const [label, path, run] of [['Vergrößern', 'M12 5v14M5 12h14', () => map.zoomIn()], ['Verkleinern', 'M5 12h14', () => map.zoomOut()], ['Alles zeigen', 'M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5', all]]) {
            const b = document.createElement('button');
            b.type = 'button'; b.dataset.tip = label; b.setAttribute('aria-label', label);
            b.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}" /></svg>`;
            b.addEventListener('click', run); box.append(b);
        }
        host.append(box);
    };
})();
