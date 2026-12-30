// Erfindet ein Kennwort, das sich am Telefon durchsagen lässt (ab 0.116.0, vorher in ad-objects.js).
//   bastionInvent(16)   mindestens so viele Zeichen, z. B. Adler-Birke-47-Wolke
(() => {
    'use strict';
    // Kurze, bekannte Wörter ohne Umlaute, damit sich ein Kennwort am Telefon durchsagen lässt.
    const Words = ('Abend Acker Adler Ampel Anker Apfel Arena Asche Atlas Bach Balken Ballon Banane Becher Berg Besen Biber Biene Birke Birne Blatt Blume Boden Bogen Bohne Boje Boot Brett Brille Brot Bude Bus Dach Dampf Daumen Deckel Delfin Dose Drachen Echo Efeu Eiche Eimer Elch '
        + 'Engel Ente Erbse Esel Eule Fackel Faden Falke Farbe Farn Fass Feder Feld Fels Ferse Feuer Fink Fisch Flagge Flasche Floh Fluss Forelle Fuchs Funke Gabel Garten Geige Gepard Gipfel Giraffe Glas Glocke Gold Gras Grille Gurke Hafen Hagel Hahn Halle Hammer Hase Hecht Hecke '
        + 'Hafer Helm Herbst Hirsch Hobel Honig Horn Hose Hotel Hummel Hut Igel Insel Jacke Jaguar Kabel Kachel Kaktus Kamel Kamin Kanne Kante Karte Kasse Kegel Keks Kelle Kerze Kette Kiefer Kiesel Kirsche Kiste Klee Knopf Koala Koffer Kohle Komet Korb Kork Krabbe Kranich Kreide Krone '
        + 'Kugel Kupfer Lager Lampe Laterne Laub Leiter Lerche Licht Linde Linse Luchs Lupe Magnet Mandel Mantel Marder Markt Mast Mauer Meise Melone Messing Minze Mitte Mohn Mond Moos Motor Muschel Nadel Nagel Nebel Nest Nuss Ofen Olive Orgel Otter Palme Panda Papier Paprika Pfanne Pfau '
        + 'Pfeffer Pilz Pinsel Planet Pudding Quelle Rabe Radar Rampe Regal Regen Reh Reis Ring Robbe Rose Rubin Ruder Sack Saft Salat Salz Sand Sattel Schaf Schal Schiff Schilf Schlitten Schnee Schule Segel Seife Seil Sieb Silber Sofa Sonne Spaten Specht Spiegel Stein Stern Stift Storch '
        + 'Strand Stuhl Sturm Tafel Tasse Taube Teller Tiger Tinte Tisch Tomate Topf Torte Traube Trommel Tulpe Turm Ufer Vase Vogel Waage Wabe Wagen Wal Wald Wanne Weide Welle Wiese Winter Wolf Wolke Wurzel Zange Zebra Zelt Ziege Zimt Zucker Zweig Zwiebel').split(' ');
    const under = n => { const limit = 2 ** 32 - 2 ** 32 % n, b = new Uint32Array(1); do crypto.getRandomValues(b); while (b[0] >= limit); return b[0] % n; };
    /** Vier Teile, mindestens so lang wie verlangt, mit großen und kleinen Buchstaben, Zahl und Sonderzeichen. */
    function invent(length) {
        const parts = [Words[under(Words.length)], Words[under(Words.length)], Words[under(Words.length)]], n = String(10 + under(90));
        while ([...parts, n].join('-').length < Math.max(length, 16)) parts.push(Words[under(Words.length)]);
        parts.splice(1 + under(parts.length), 0, n);
        return parts.join('-');
    }
    window.bastionInvent = invent;
})();
