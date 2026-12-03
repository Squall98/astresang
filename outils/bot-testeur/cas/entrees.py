"""Comment un vrai joueur entre dans la partie d'une carte où se trouve une porte (D1b-82, repris de D1b-52).

Une carte est souvent faite de plusieurs parties marchables séparées (murs, étages, décor). `.teleport` pose le
personnage dans une seule d'entre elles ; une porte posée dans une autre partie n'est atteignable qu'en entrant sur la
carte par le bon chemin. Ce module rejoue les règles du serveur, lu dans l'atelier (lecture seule) :

- arrivée par une porte (D1b-82, TeleportHandler.RouteLanding) : case d'arrivée si elle est dans la liste complète
  hors combat (map_marche_cells.json), sinon la plus proche de cette liste en rangée/colonne brutes ;
- arrivée par un bord (V151) : case d'en face (-13/+13/+532/-532), gardée si elle est dans la liste complète hors combat
  (map_marche_cells.json), sinon la plus proche de cette liste ; la voisine est celle que demande le jeu
  (map_neighbours.json du client), sinon MapScrolls (même ordre que le geste `bord` du bot) ;
- `.teleport` : case 280 (TeleportHandler.MapCentre), ramenée à la plus proche de map_walkable_cells.json.

Utilisé par `fabriquer.py portes`. Les réglages (profondeur, case du .teleport, noms de fichiers) sont dans
reglages.json, clé `fabrique.portes`.
"""
import collections
import json
import sqlite3
import sys
from pathlib import Path

ICI = Path(__file__).resolve().parent
sys.path.insert(0, str(ICI.parent))
import carte  # noqa: E402
import config  # noqa: E402

R = config.R
COTES = {"Right": "droite", "Left": "gauche", "Up": "haut", "Down": "bas"}


def _bord_de(c):
    """WorldMoveHandler.FromEdge : côté (colonnes 0 et 13) d'abord, puis haut/bas (2 rangées)."""
    r, col = c // carte.LARGEUR, c % carte.LARGEUR
    if col == carte.LARGEUR - 1:
        return "Right"
    if col == 0:
        return "Left"
    if r <= 1:
        return "Up"
    if r >= 38:
        return "Down"
    return None


def _plus_proche_brut(cases, cible):
    """MapManager.GetNearestWalkableCell / NearestOf : distance en (rangée, colonne) brutes, première trouvée."""
    if not cases or cible in cases:
        return cible
    tr, tc = cible // carte.LARGEUR, cible % carte.LARGEUR
    meilleure, dmin = None, None
    for c in cases:
        d = (c // carte.LARGEUR - tr) ** 2 + (c % carte.LARGEUR - tc) ** 2
        if dmin is None or d < dmin:
            dmin, meilleure = d, c
    return meilleure


class Entrees:
    def __init__(self, atelier):
        a = Path(atelier)
        d = a / "datos"
        f = R("fabrique.portes.fichiers", {})
        self.marche = {}
        for k, v in json.loads((d / f.get("marche", "map_marche_cells.json")).read_text("utf-8")).items():
            o = bytes.fromhex(v)
            self.marche[int(k)] = {c for c in range(len(o) * 8) if o[c >> 3] >> (c & 7) & 1}
        # ordre du fichier gardé : c'est l'ordre de la liste du serveur (la première à distance égale gagne)
        self.walk = {int(k): list(v) for k, v in
                     json.loads((d / f.get("pisables", "map_walkable_cells.json")).read_text("utf-8")).items()}
        nb = json.loads((d / f.get("voisines", "map_neighbours.json")).read_text("utf-8"))
        db = sqlite3.connect(f"file:{(a / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True)
        scroll = {r[0]: r[1:] for r in db.execute("select MapId,RightMapId,BottomMapId,LeftMapId,TopMapId from MapScrolls")}
        self.portes = db.execute("select SourceMapId,ElementId,SourceCellId,SkillId,DestinationMapId,DestinationCellId "
                                 "from InteractiveTeleports where Enabled=1").fetchall()
        db.close()
        # les passages posés à la main remplacent la ligne de leur élément (TeleportManager.AplicarLosNuestros)
        main = [tuple(p) for p in passages_a_la_main(atelier)]
        cles = {(p[0], p[1]) for p in main}
        self.portes = [p for p in self.portes if (p[0], p[1]) not in cles] + main
        self.centre = R("fabrique.portes.case_teleport", 280)
        self.profondeur = R("fabrique.portes.profondeur", 5)
        # sortie : (carte v, sens) -> carte d'arrivée, comme WorldMoveHandler.Neighbour : la voisine que demande le jeu
        # (map_neighbours.json) si elle existe et touche la carte de ce côté, sinon MapScrolls, sinon les coordonnées
        db = sqlite3.connect(f"file:{(a / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True)
        self.pos = {r[0]: r[1:] for r in db.execute("select MapId,PosX,PosY,SubAreaId,Outdoor from MapPositions")}
        db.close()
        par_case = collections.defaultdict(list)
        for m, (x, y, _, _) in self.pos.items():
            par_case[(x, y)].append(m)
        pas = {"Right": (1, 0), "Left": (-1, 0), "Up": (0, -1), "Down": (0, 1)}
        self.sortie = {}
        cles = (("right", "Right"), ("bottom", "Down"), ("left", "Left"), ("top", "Up"))
        for v in self.pos:
            n = nb.get(str(v), {})
            sc = dict(zip(("Right", "Down", "Left", "Up"), scroll.get(v, (0, 0, 0, 0))))
            x, y, sa, dehors = self.pos[v]
            for cle, sens in cles:
                dx, dy = pas[sens]
                demande = n.get(cle)
                if demande in self.pos and self.pos[demande][:2] == (x + dx, y + dy):
                    cible = demande
                elif sc.get(sens):
                    cible = sc[sens]
                else:
                    cands = par_case.get((x + dx, y + dy), [])
                    cible = min(cands, key=lambda c: (not self.pos[c][3], self.pos[c][2] != sa, abs(c - v))) if cands else 0
                if cible and cible != v:
                    self.sortie[(v, sens)] = cible
        # D1b-152 : bords détournés par le graphe du client (BordsDeCarte.Exception, D1b-132) : d'abord la ligne qui
        # nomme la case, puis celle qui vaut pour tout le côté. Sans le fichier, rien ne change.
        self.exceptions = collections.defaultdict(list)
        fx = d / f.get("exceptions", "map_scroll_exceptions_3.6.10.11.json")
        if fx.exists():
            sens_de = {"right": "Right", "left": "Left", "top": "Up", "bottom": "Down"}
            for x in json.loads(fx.read_text("utf-8")).get("exceptions", []):
                s = sens_de.get(str(x.get("side", "")).lower())
                if s and x.get("map") and x.get("to"):
                    self.exceptions[(int(x["map"]), s)].append((set(x["cells"]) if x.get("cells") else None, int(x["to"])))
        self.entrees_bord = collections.defaultdict(list)
        for (v, sens), m in self.sortie.items():
            self.entrees_bord[m].append((v, sens))
        for (v, sens), lignes in self.exceptions.items():
            for _, m in lignes:
                if (v, sens) not in self.entrees_bord[m]:
                    self.entrees_bord[m].append((v, sens))
        self.arrivees_porte = collections.defaultdict(list)
        for s, e, c, hab, dm, dc in self.portes:
            self.arrivees_porte[dm].append((s, e, c, hab, self.arrivee_porte(dm, dc)))
        self._parties = {}

    # ─── règles du serveur ─────────────────────────────────────────────────────────────
    def arrivee_porte(self, m, case):
        """TeleportHandler.RouteLanding (D1b-82) : liste complète hors combat si la carte l'a, sinon la liste rognée."""
        if self.marche.get(m):
            return _plus_proche_brut(sorted(self.marche[m]), case)
        return _plus_proche_brut(self.walk.get(m, []), case)

    def arrivee_teleport(self, m):
        """.teleport : TeleportHandler.ToMapAsync -> GetNearestWalkableCell (liste rognée), inchangé."""
        return _plus_proche_brut(self.walk.get(m, []), self.centre)

    def vers(self, v, sens, case):
        """La carte où mène la sortie de v par ce côté depuis cette case (D1b-152 : exception du client d'abord)."""
        tout = 0
        for cases, m in self.exceptions.get((v, sens), ()):
            if cases is None:
                tout = m
            elif case in cases:
                return m
        return tout or self.sortie.get((v, sens), 0)

    def arrivee_bord(self, m, depuis, sens):
        a = {"Right": depuis - 13, "Left": depuis + 13, "Up": depuis + 532, "Down": depuis - 532}[sens]
        if a < 0 or a >= carte.CASES:
            a = depuis
        return _plus_proche_brut(sorted(self.marche.get(m, ())), a) if self.marche.get(m) else a

    # ─── parties d'une carte ───────────────────────────────────────────────────────────
    def parties(self, m):
        if m not in self._parties:
            pis = self.marche.get(m, set())
            reste, out, n = set(pis), {}, 0
            while reste:
                s = reste.pop(); pile = [s]; n += 1; out[s] = n
                while pile:
                    c = pile.pop()
                    for v, _ in carte.voisins(c):
                        if v in pis and v not in out:
                            out[v] = n; reste.discard(v); pile.append(v)
            self._parties[m] = out
        return self._parties[m]

    def autour(self, m, case):
        """Les parties qui touchent une case (celle d'une porte : on l'utilise depuis une case collée)."""
        z = self.parties(m)
        return {z[v] for v, _ in carte.voisins(case) if v in z} | ({z[case]} if case in z else set())

    def sans_case_collee(self, m, case):
        return not self.autour(m, case)

    def partie_la_plus_proche(self, m, case):
        """Porte sans case collée : la partie de la case marchable la plus proche (là où le bot ira, de_loin=ok)."""
        z = self.parties(m)
        if not z:
            return set()
        c = min(sorted(z), key=lambda x: carte.distance(x, case))
        return {z[c]}

    def parties_a_portee_de_recolte(self, m, case, portee=1, marge=1):
        """D1a-73 : les parties d'où le serveur accepte la récolte d'une ressource (ControleRecolte / ControleInteractifs
        .APortee) : une case à au plus max(portée, case marchable la plus proche + marge) de la ressource ; la case de la
        ressource elle-même ne compte pas pour « la plus proche »."""
        z = self.parties(m)
        if not z:
            return set()
        loin = {c: carte.distance(c, case) for c in z if c != case}
        if not loin:
            return set()
        seuil = max(portee, min(loin.values()) + max(0, marge))
        return {z[c] for c, d in loin.items() if d <= seuil}

    # ─── recherche de l'entrée ─────────────────────────────────────────────────────────
    def entree(self, m, case, cibles=None):
        """Gestes pour atteindre la partie de la porte (m, case) depuis la case du .teleport d'une carte.
        Rend (carte de départ, [gestes]) ; ([] si .teleport y pose déjà) ; None si aucun chemin trouvé.
        cibles (D1a-73, récolte) : les parties visées, données par l'appelant."""
        z = self.parties(m)
        cibles = cibles or self.autour(m, case) or self.partie_la_plus_proche(m, case)
        if not cibles:
            return None
        self.partie_atteinte = z.get(self.arrivee_teleport(m))   # D1a-73 : la partie où le cas finit
        if z.get(self.arrivee_teleport(m)) in cibles:
            return m, []
        file = collections.deque((m, p, []) for p in sorted(cibles))
        vus = {(m, p) for p in cibles}
        self._depart_de = {(m, p): p for p in cibles}   # (carte, partie) -> partie visée d'où vient la recherche
        while file:
            mm, p, gestes = file.popleft()
            if gestes and self.parties(mm).get(self.arrivee_teleport(mm)) == p:
                self.partie_atteinte = self._depart_de[(mm, p)]
                return mm, gestes
            if len(gestes) >= self.profondeur:
                continue
            for s, e, c, hab, arrivee in self.arrivees_porte.get(mm, ()):
                if self.parties(mm).get(arrivee) != p:
                    continue
                for k in sorted(self.autour(s, c)):
                    if (s, k) not in vus:
                        self._depart_de[(s, k)] = self._depart_de[(mm, p)]
                        vus.add((s, k)); file.append((s, k, [f"porte element={e} habilite={hab} case={c}"] + gestes))
            for v, sens in self.entrees_bord.get(mm, ()):
                zv = self.parties(v)
                deja = set()
                for x in sorted(self.marche.get(v, ())):
                    if _bord_de(x) != sens or zv[x] in deja or self.vers(v, sens, x) != mm:
                        continue
                    if self.parties(mm).get(self.arrivee_bord(mm, x, sens)) == p and (v, zv[x]) not in vus:
                        deja.add(zv[x]); vus.add((v, zv[x])); self._depart_de[(v, zv[x])] = self._depart_de[(mm, p)]
                        file.append((v, zv[x], [f"bord cote={COTES[sens]} case={x}"] + gestes))
        return None


def passages_a_la_main(atelier):
    """content/interactives/teleports.json : passages posés à la main au démarrage du serveur (TeleportManager)."""
    f = Path(atelier) / R("fabrique.portes.passages_a_la_main", "content/interactives/teleports.json")
    if not f.exists():
        return []
    out = []
    for p in json.loads(f.read_text("utf-8")).get("passages", []):
        if p.get("remove"):
            continue
        out.append((p["map"], p["element"], p["cell"], p.get("skill", 114), p["toMap"], p["toCell"]))
    return out
