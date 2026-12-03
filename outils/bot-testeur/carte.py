"""Les cartes : géométrie des cases, chemins, et données du monde lues dans la copie.

Une carte fait 14 cases de large et 40 rangées (560 cases), en losanges décalés. Les
coordonnées (x, y) sont celles de MapPoint dans Dofus : la case +1 est à l'est (+1, +1),
+14 au sud-est (+1, 0), +28 au sud (+1, -1). L'orientation va de 0 (est) à 7 (nord-est),
comme le serveur l'attend dans le jrw (WorldMoveHandler.cs : bord droit = 0, bas = 2).
"""
import heapq
import json
import re
import sqlite3
from collections.abc import Mapping
from pathlib import Path

from config import R

LARGEUR, CASES = 14, 560

_POS = {}
_CASE = {}


def _init():
    x = y = c = 0
    for _ in range(20):
        for b in range(LARGEUR):
            _POS[c] = (x + b, y + b)
            c += 1
        x += 1
        for b in range(LARGEUR):
            _POS[c] = (x + b, y + b)
            c += 1
        y -= 1
    for c, p in _POS.items():
        _CASE[p] = c


_init()

# (dx, dy) -> orientation
_DIRS = {(1, 1): 0, (1, 0): 1, (1, -1): 2, (0, -1): 3, (-1, -1): 4, (-1, 0): 5, (-1, 1): 6, (0, 1): 7}


def voisins(case):
    x, y = _POS[case]
    for (dx, dy), o in _DIRS.items():
        v = _CASE.get((x + dx, y + dy))
        if v is not None:
            yield v, o


def distance(a, b):
    (ax, ay), (bx, by) = _POS[a], _POS[b]
    return max(abs(ax - bx), abs(ay - by))


def chemin(depart, arrivee, pisables):
    """Liste des cases de depart à arrivee (comprises), en A*, ou None. L'arrivée peut
    ne pas être pisable (porte au sol au bord)."""
    if depart == arrivee:
        return [depart]
    ouverts = [(0, 0, depart)]
    venu = {depart: None}
    cout = {depart: 0}
    while ouverts:
        _, g, c = heapq.heappop(ouverts)
        if c == arrivee:
            out = [c]
            while venu[out[-1]] is not None:
                out.append(venu[out[-1]])
            return out[::-1]
        if g > cout.get(c, 1e9):
            continue
        for v, o in voisins(c):
            if v != arrivee and v not in pisables:
                continue
            # en ligne droite sur l'écran (est, sud, ouest, nord) on traverse deux demi-cases
            ng = g + (15 if o % 2 == 0 else 10)
            if ng < cout.get(v, 1e9):
                cout[v] = ng
                venu[v] = c
                heapq.heappush(ouverts, (ng + 10 * distance(v, arrivee), ng, v))
    return None


def pas_du_chemin(cases):
    """Le chemin comme le jrw l'emballe : orientation << 12 | case, à chaque pas."""
    out = []
    for i, c in enumerate(cases):
        if i == 0:
            o = _orientation(c, cases[1]) if len(cases) > 1 else 1
        else:
            o = _orientation(cases[i - 1], c)
        out.append(o << 12 | c)
    return out


def _orientation(a, b):
    (ax, ay), (bx, by) = _POS[a], _POS[b]
    return _DIRS.get((max(-1, min(1, bx - ax)), max(-1, min(1, by - ay))), 1)


_BLANCS = re.compile(r"[ \t\r\n]*")


def entrees_json(fichier):
    """D1a-89 : les (clé, valeur) d'un gros objet JSON, une à une : jamais tout le fichier en objets Python à la fois
    (map_fight_cells.json, 20 Mo de texte, en faisait plusieurs centaines)."""
    texte = fichier.read_text("utf-8-sig")
    lire = json.JSONDecoder().raw_decode
    saute = lambda i: _BLANCS.match(texte, i).end()
    i = saute(0)
    if texte[i:i + 1] != "{":
        raise ValueError(f"{fichier} : objet JSON attendu")
    i = saute(i + 1)
    if texte[i:i + 1] == "}":
        return
    while True:
        cle, i = lire(texte, i)
        i = saute(i)
        if texte[i:i + 1] != ":":
            raise ValueError(f"{fichier} : « : » attendu au caractère {i}")
        valeur, i = lire(texte, saute(i + 1))
        yield cle, valeur
        i = saute(i)
        if texte[i:i + 1] == "}":
            if saute(i + 1) != len(texte):
                raise ValueError(f"{fichier} : texte après la fin de l'objet")
            return
        if texte[i:i + 1] != ",":
            raise ValueError(f"{fichier} : « , » attendue au caractère {i}")
        i = saute(i + 1)


def en_bits(cases):
    """Des n° de cases en bits (la forme de map_marche_cells.json : case c = octet c >> 3, bit c & 7)."""
    if not cases:
        return b""
    bits = bytearray((max(cases) >> 3) + 1)
    for c in cases:
        if c < 0:
            raise ValueError(f"case {c} négative")
        bits[c >> 3] |= 1 << (c & 7)
    return bytes(bits)


def des_bits(bits):
    return [c for c in range(len(bits) * 8) if bits[c >> 3] >> (c & 7) & 1]


class CasesParCarte(Mapping):
    """D1a-89 : carte -> ensemble de cases, gardé en bits (70 octets par carte au lieu d'environ 20 Ko par ensemble) et
    décodé à la demande ; les dernières cartes lues restent décodées (reglages : monde.cartes_en_memoire). `ajouts` :
    des cases unies à celles de la carte. L'ensemble rendu est partagé : le lire, ne pas le changer en place."""

    def __init__(self, bits, ajouts=None):
        self._bits, self._ajouts = bits, ajouts or {}
        self._lus = {}
        self._garde = max(1, int(R("monde.cartes_en_memoire", 64)))

    def __getitem__(self, carte):
        cases = self._lus.get(carte)
        if cases is None:
            cases = set(des_bits(self._bits[carte]))        # KeyError : pas de cases connues pour cette carte
            if carte in self._ajouts:
                cases.update(des_bits(self._ajouts[carte]))
            if len(self._lus) >= self._garde:
                del self._lus[next(iter(self._lus))]
            self._lus[carte] = cases
        return cases

    def __contains__(self, carte):
        return carte in self._bits

    def __iter__(self):
        return iter(self._bits)

    def __len__(self):
        return len(self._bits)


class Monde:
    """Ce que le bot sait du monde, lu dans les fichiers de la copie de l'émulateur."""

    def __init__(self, racine):
        racine = Path(racine)
        self.racine = racine
        d = racine / "datos"
        pisables = {int(k): en_bits(v) for k, v in entrees_json(d / "map_walkable_cells.json")}
        arene, obstacles, ajouts = {}, {}, {}
        for k, v in entrees_json(d / "map_fight_cells.json"):
            m = int(k)
            arene[m] = en_bits(v.get("f", []))          # cases de l'arène (MapManager)
            obstacles[m] = en_bits(v.get("b", []))      # cases qui cachent la vue
            pisables.setdefault(m, b"")
            ajouts[m] = arene[m]                        # hors combat, l'arène est marchable aussi
        # Liste complète des cases hors combat (D1a-34) : celle que le serveur applique, quand l'atelier l'a.
        marche = d / "map_marche_cells.json"
        if marche.exists():
            for k, v in entrees_json(marche):
                pisables[int(k)] = bytes.fromhex(v)     # déjà en bits, et la liste complète : rien à y ajouter
                ajouts.pop(int(k), None)
        self.pisables = CasesParCarte(pisables, ajouts)
        self.cases_combat, self.obstacles_combat = CasesParCarte(arene), CasesParCarte(obstacles)
        racine_rec = json.loads((d / "recursos_3.6.10.10.json").read_text("utf-8"))
        rec = racine_rec["recursos"]
        self.types_recolte = {v["tipo"]: {"gfx": int(g), **v} for g, v in rec.items()}
        # Poissons : l'espèce dépend de l'élément, son type suffit à dire l'objet attendu (D1a-34).
        for v in racine_rec.get("habilidades", {}).values():
            self.types_recolte.setdefault(v["tipo"], {"gfx": 0, **v})
        self.base = racine / "bases" / "world.db"
        gfx = {int(g) for g in rec}
        elements = json.loads((d / "interactive_elements.json").read_text("utf-8"))
        self._attendues = {int(m): [e["e"] for e in l if e["g"] in gfx and e["c"]] for m, l in elements.items()}
        self._cases_elements = {(int(m), e["e"]): e["c"] for m, l in elements.items() for e in l}

    def case_element(self, carte, element):
        """La case d'un élément interactif d'après les données (interactive_elements.json), ou -1."""
        return self._cases_elements.get((carte, element), -1)

    def ressources_attendues(self, carte):
        """Les ressources que les données du serveur placent sur cette carte (Resources.cs)."""
        return self._attendues.get(carte, [])

    def voisines_client(self, nom_fichier="map_neighbours.json"):
        """D1b-82 : les voisines de chaque carte d'après les données du client (datos/map_neighbours.json :
        right, bottom, left, top). C'est la carte que le vrai jeu demande en sortant par un bord ; MapScrolls n'en
        connaît qu'une petite partie. Lu une fois, à la demande ; {} si le fichier manque."""
        if getattr(self, "_voisines", None) is None:
            f = self.racine / "datos" / nom_fichier
            self._voisines = {int(k): v for k, v in json.loads(f.read_text("utf-8")).items()} if f.exists() else {}
        return self._voisines

    def _db(self):
        return sqlite3.connect(f"file:{self.base.as_posix()}?mode=ro", uri=True)

    def position(self, carte):
        with self._db() as c:
            r = c.execute("select PosX, PosY, SubAreaId from MapPositions where MapId=?", (carte,)).fetchone()
        return r

    def cartes_de_sous_zone(self, sous_zone):
        with self._db() as c:
            return [r[0] for r in c.execute(
                "select MapId from MapPositions where SubAreaId=? order by PosY, PosX, MapId", (sous_zone,))]

    def cases_de_passage(self, carte, a_la_main="content/interactives/teleports.json"):
        """D1a-73 : les cases de la carte où finir une marche fait changer de carte (TeleportManager._byCell : la case
        source de chaque passage chargé, porte comprise, + ceux posés à la main). Le jeu ne s'y arrête pas sans le
        vouloir ; le bot non plus (recolte-03149, D1a-71). Lu une fois."""
        if getattr(self, "_cases_passage", None) is None:
            out = {}
            with self._db() as c:
                for m, cell in c.execute("select SourceMapId, SourceCellId from InteractiveTeleports where Enabled=1"):
                    out.setdefault(m, set()).add(cell)
            f = self.racine / a_la_main
            if f.exists():
                for q in json.loads(f.read_text("utf-8")).get("passages", []):
                    if not q.get("remove") and "map" in q and "cell" in q:
                        out.setdefault(q["map"], set()).add(q["cell"])
            # D1b-235 lot 6 (quête 426) : les passages « par case » du graphe du client (supplements, byCell), que le
            # serveur charge aussi (PassagesSupplementaires) : finir une marche dessus change de carte (176819459, 424).
            g = self.racine / "datos/interactive_teleports_worldgraph_3.6.10.11.json"
            if g.exists():
                try:
                    for q in json.loads(g.read_text("utf-8")).get("supplements", []):
                        if q.get("byCell") and q.get("enabled", True) and "sourceMapId" in q and "sourceCellId" in q:
                            out.setdefault(q["sourceMapId"], set()).add(q["sourceCellId"])
                except ValueError:
                    pass
            self._cases_passage = out
        return self._cases_passage.get(carte, set())

    def portes(self):
        """Les passages que le serveur a chargés à son démarrage (Enabled=1 dans la copie)."""
        with self._db() as c:
            return [dict(zip(("carte", "element", "case", "type", "habilite", "vers_carte", "vers_case"), r))
                    for r in c.execute(
                        "select SourceMapId, ElementId, SourceCellId, InteractiveType, SkillId, "
                        "DestinationMapId, DestinationCellId from InteractiveTeleports where Enabled=1 "
                        "order by SourceMapId, ElementId")]
