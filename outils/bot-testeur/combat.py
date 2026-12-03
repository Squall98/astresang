"""Le combat du bot : ce que le serveur en dit, et un joueur simple qui le joue.

Les messages sont ceux que Astresang écrit (Astresang.Server/Network/FightProtocol.cs et
Handlers/FightHandler.cs). Le jeu, derrière le proxy, continue d'accuser lui-même ce que le
serveur attend de lui (jwz, jti) : le bot ne glisse que ce qu'un joueur ferait à la souris.

    client  hqa { f1: groupe }              attaquer un groupe de monstres
    serveur kba { f1 { f1: cases équipe 0, f2: cases équipe 1 } }   placement
            jzu { f2 (une par équipe) { f3 { f2: combattant } } }
            jxg { f2: bloc d'un combattant }  kmk { f2 { f1 case, f3 qui } }
    client  jzy { f1: moi, f2: case }        se placer        kaq { f1: 1 }   prêt
    serveur kai                              le combat commence
            jxb { f1 (répété): bloc d'un combattant }   tous, fiches pleines
            jyy { f3: qui, f6 { f1: grade, f3: sort } }  barre de sorts
            jzc { f1: qui }  jyj : « à toi »  jyt { f2: qui }  fin de son tour
            jsj { f1: cases, f5: qui }       quelqu'un marche
            jwe { f3: auteur, f14: type, … } 103 mort (f4.f1), 300/303 lancer, 1/4/5…
            kuf  fin du combat               jyg  les résultats (gagné, XP, butin)
    client  jrw { f1: carte, f2: pas }       marcher (cases du combat, 4 directions)
            jwh { f1: case, f4: sort }       lancer          jxy   passer son tour

Bloc d'un combattant (FighterBlock) : f1 { f1: case }, f2 { f2: { f1, f2: fiche { f5 (répété)
{ f1: caractéristique, f5 { f1: base, f5: équipement } (PA = 1, PM = 23) } }, f3 = monstre,
f6 = joueur }, f3: id. Les monstres ont un id négatif.
"""
import asyncio
import importlib
import json
import sqlite3
import time
from collections import deque

import carte
import proto
import tactique
from config import R, T

importlib.reload(tactique)      # D1a-89 : un « recharger » du bot relit aussi le joueur tactique

# Effets de dommages et de vol de vie (EffectsJson de SpellLevels).
EFFETS_DOMMAGES = set(range(91, 101))
DIRECTIONS_COMBAT = ((1, 0), (-1, 0), (0, 1), (0, -1))


def pos(c):
    return carte._POS[c]


def case_de(x, y):
    return carte._CASE.get((x, y))


def dist(a, b):
    (ax, ay), (bx, by) = pos(a), pos(b)
    return abs(ax - bx) + abs(ay - by)


def voisins4(c):
    x, y = pos(c)
    for dx, dy in DIRECTIONS_COMBAT:
        v = case_de(x + dx, y + dy)
        if v is not None:
            yield v


def en_ligne(a, b):
    (ax, ay), (bx, by) = pos(a), pos(b)
    return ax == bx or ay == by


def en_diagonale(a, b):
    (ax, ay), (bx, by) = pos(a), pos(b)
    return abs(ax - bx) == abs(ay - by)


def alignee(s, depuis, vers):
    """D1b-233 : ControleSorts du serveur : en ligne, en diagonale, ou l'une ou l'autre si le sort a les deux."""
    lig, diag = s["ligne"], s.get("diagonale", False)
    if lig and diag:
        return en_ligne(depuis, vers) or en_diagonale(depuis, vers)
    if lig:
        return en_ligne(depuis, vers)
    if diag:
        return en_diagonale(depuis, vers)
    return True


def portee_de(s, depuis, vers):
    """D1b-248 / PorteeEnDiagonale : un sort en diagonale compte ses pas de diagonale."""
    if s.get("diagonale") and en_diagonale(depuis, vers):
        return abs(pos(depuis)[0] - pos(vers)[0])
    return dist(depuis, vers)


def ligne_de_vue(a, b, obstacles):
    """MapGeometry.HasLineOfSight du serveur, recopié : mêmes règles que l'arbitre."""
    if not obstacles or a == b:
        return True
    (x0, y0), (x1, y1) = pos(a), pos(b)
    dx, dy = x1 - x0, y1 - y0
    pas = abs(dx) + abs(dy)
    if pas <= 1:
        return True
    import math
    for i in range(1, pas):
        px, py = x0 + dx * i / pas, y0 + dy * i / pas
        fx, cx, fy, cy = math.floor(px), math.ceil(px), math.floor(py), math.ceil(py)
        une, libre = False, False
        for gx in ({fx} if fx == cx else {fx, cx}):
            for gy in ({fy} if fy == cy else {fy, cy}):
                c = case_de(gx, gy)
                if c is None or c in (a, b):
                    continue
                une = True
                if c not in obstacles:
                    libre = True
        if une and not libre:
            return False
    return True


ETAT_INVULNERABLE = 56
CAR_PORTEE = 19     # la caractéristique « portée » : les monstres la retirent aussi (Ring, D1a-51)

class Sorts:
    """Les sorts de la copie (SpellLevels), lus une fois."""

    def __init__(self, base):
        self.base = base
        self._cache = {}

    def niveau(self, sort, grade):
        cle = (sort, grade)
        if cle not in self._cache:
            with sqlite3.connect(f"file:{self.base.as_posix()}?mode=ro", uri=True) as c:
                r = c.execute(
                    "select Id, APCost, MinRange, MaxRange, CastInLine, CastTestLos, MaxCastPerTurn, "
                    "MaxCastPerTarget, NeedFreeCell, NeedTakenCell, EffectsJson, Flags, InitialCooldown, CastInDiagonal from SpellLevels "
                    "where SpellId=? and Grade<=? order by Grade desc limit 1", (sort, max(grade, 1))).fetchone()
            if not r:
                self._cache[cle] = None
            else:
                try:
                    effets = json.loads(r[10] or "[]")
                except ValueError:
                    effets = []
                degats = any(e.get("effectId") in EFFETS_DOMMAGES and "A" in str(e.get("targetMask", "")).upper()
                             for e in effets)
                # D1a-57 : soins et invocations (effets de reglages.json, combat.effets_soin / combat.effets_invocation)
                soin = any(e.get("effectId") in set(R("combat.effets_soin", [108, 1109, 81, 143])) for e in effets)
                invocation = any(e.get("effectId") in set(R("combat.effets_invocation", [181, 180, 1008, 1011])) for e in effets)
                self._cache[cle] = {"sort": sort, "grade": grade, "id": r[0], "pa": r[1], "pmin": r[2],
                                    "pmax": r[3], "ligne": bool(r[4]), "vue": bool(r[5]), "diagonale": bool(r[13]),
                                    "par_tour": r[6] or 99, "par_cible": r[7] or 99,
                                    "case_libre": bool(r[8]), "degats": degats, "soin": soin, "invocation": invocation,
                                    # D1b-45 : bit 64 de Flags = portée modifiable (rangeCanBeBoosted) ;
                                    # sans lui, ni bonus ni retrait de portée (officiel, et serveur depuis D1b-45)
                                    "modifiable": bool((r[11] or 0) & 64),
                                    # D1b-233 : relance initiale (InitialCooldown) : tours du joueur à passer avant le
                                    # premier lancer ; le serveur refuse avant (« a encore N ronde(s) d'attente »)
                                    "attente": r[12] or 0}
        return self._cache[cle]


class Combat:
    """L'état d'un combat, tenu à jour par les messages du serveur."""

    def __init__(self, bot):
        self.bot = bot
        self.sorts = Sorts(bot.atelier / "bases" / "world.db")
        self.remettre()

    def remettre(self):
        self.actif = False
        self.carte = 0
        self.debut = 0.0
        self.placement = {0: [], 1: []}
        self.equipes = []           # [[ids de l'équipe 0], [équipe 1]]
        self.combattants = {}       # id -> {case, vivant, monstre, pa, pm, equipe}
        self.barre = []             # [(sort, grade)]
        self.barres = {}            # D1b-290 : combattant piloté (compagnon) -> sa barre [(sort, grade)] (jyy)
        self.tour_de = 0
        self.tours = 0
        self.jyj_tour = None        # 1/12 (tours_stricts=1) : le n° de son tour pour lequel « à toi » est arrivé
        self.tour_joue = None       # 1/12 (tours_stricts=1) : le n° de son dernier tour joué
        self.tour_commence = None
        self.mon_tour = asyncio.Event()
        self.fini = asyncio.Event()
        self.resultat = None
        self.journal = []           # ce que le bot a fait, pour le rapport
        self.lances = 0
        self.degats_faits = 0
        self.morts = []
        self.refus = 0
        self.tours_prives = 0       # tours sans rien pouvoir faire à cause des retraits (D1a-51)
        self.sorts_refuses = {}     # sort -> n° du tour où le serveur l'a refusé (D1a-33)
        self.etats = {}             # (combattant, n° du buff) -> état, d'après jxm / jya (D1a-33)
        self.suspendus = {}         # D1a-89 : (combattant, n° du buff 952) -> l'état qu'il suspend
        self.buff_du_sort = {}      # D1a-89 : (combattant, n° du buff) -> le sort qui l'a posé
        self.interdites = set()     # cases où le serveur a refusé la marche pendant ce tour (D1a-33)
        self.bloquees = {}          # D1a-82 tour 4 : case où une marche s'est arrêtée en chemin -> n° du tour (invisible, piège)
        self.jxy_du_jeu = 0         # « fin de tour » envoyés par le jeu lui-même, retenus par le bot
        self.pilote = False         # le bot joue ce combat (jouer() en cours)
        self.pvp = False            # D1b-45 : que des joueurs au placement (duel) : camps lus au placement
        self.glyphes = {}           # D1b-45 : n° -> {cases, a (qui l'a posé), sort (qui l'a posé), declenche}
        self.pris_glyphe = 0        # fois où un glyphe ennemi s'est déclenché sur le bot
        self.essai_ligne = getattr(self, "essai_ligne", False)   # tricher une fois : sort « en ligne » hors ligne
        self.resultat_essai = None
        self.soins = 0              # D1a-57 : sorts de soin lancés par le joueur
        self.allies_de_depart = set()   # D1a-57 : monstres alliés présents au début (quêtes) : pas ses invocations
        self.invocations = 0        # D1a-57 : invocations posées par le joueur
        self.actions_finies = 0     # D1a-89 : les fins de MES actions (jwi f2 qui, f3 = 3)
        self.tours_de_morts = {}    # D1a-89 : combattant annoncé mort -> tours que le serveur lui donne ensuite
        self.fantome = None         # D1a-89 : celui qui en a eu combat.fantome_tours : le combat ne peut plus finir
        self.marches_vues = 0       # D1a-89 : les marches que le serveur a dites pour moi
        self.degats_sur = {}        # D1a-89 : cible -> ce que MES coups lui ont retiré
        self.cerveau = None         # D1a-89 : le joueur tactique de ce combat (tactique.Joueur)
        self.invocations_refusees = {}  # sort -> refus du serveur dans ce combat (au-delà de combat.invocation_refus_max : plus essayé)

    # ─── lecture ────────────────────────────────────────────────────────────────────

    def moi(self):
        return self.bot.perso

    def ennemis(self):
        mien = self.equipe_de(self.moi())
        return [i for i, f in self.combattants.items()
                if f["vivant"] and i != self.moi() and self.equipe_de(i) != mien]

    def invulnerable(self, ident):
        """Le serveur a annoncé l'état Invulnérable (56) sur ce combattant (D1a-33)."""
        return ETAT_INVULNERABLE in self.etats_actifs(ident)

    def etats_actifs(self, ident):
        """D1a-89 : les états qu'il porte, moins ceux qu'un 952 tient suspendus."""
        portes = {etat for (q, _), etat in self.etats.items() if q == ident}
        return portes - {etat for (q, _), etat in self.suspendus.items() if q == ident}

    def buff_tombe(self, qui, numero):
        for table in (self.etats, self.suspendus, self.buff_du_sort):
            table.pop((qui, numero), None)

    def equipe_de(self, ident):
        f = self.combattants.get(ident)
        if f and "equipe" in f:
            return f["equipe"]         # le camp annoncé : un monstre peut être un allié (quêtes, D1a-35b)
        # D1b-45 : un duel oppose deux joueurs (ids positifs tous les deux) : leur camp, lu dans leur bloc
        # (« equipe », voir bloc()) ou, à défaut, la case de placement où le serveur les a mis (kba).
        if self.pvp:
            if f and f.get("camp_placement") is not None:
                return f["camp_placement"]
            if f and f.get("invoque_par") in self.combattants:      # une invocation : le camp de son maître
                return self.equipe_de(f["invoque_par"])
        return 1 if ident < 0 else 0   # combat contre des monstres : eux en négatif

    def peut_passer(self):
        """D1a-82 tour 4 : le bot peut envoyer « fin de tour » (jxy) : c'est son tour, celui d'une de ses invocations, ou le
        serveur lui a dit « à toi » (jyj) pour le combattant qui joue (monstre contrôlé) ; tour inconnu (0) : oui."""
        q = self.tour_de
        return q in (0, self.moi()) or q in self.mes_invocations() or q == getattr(self, "jyj_pour", None)

    def occupees(self, sauf=None):
        return {f["case"] for i, f in self.combattants.items() if f["vivant"] and i != sauf and f["case"] >= 0}

    def bloc(self, b):
        """Un bloc de combattant (jxg.f2, jxb.f1) : id, case, fiche."""
        ident = proto.signe(proto.premier(b, 3, 0, 0))
        case = proto.premier(proto.premier(b, 1, 2, b""), 1, 0, -1)
        corps = proto.premier(b, 2, 2, b"")
        lutteur = proto.premier(corps, 2, 2, b"")
        f = self.combattants.setdefault(ident, {"case": case, "vivant": True, "pa": 6, "pm": 3})
        f["case"] = case
        self.noter_camp(ident)
        f["monstre"] = proto.premier(lutteur, 3, 2) is not None
        if f["monstre"]:               # f7.f2 du bloc : son camp (absent = 0, allié d'une quête)
            f["equipe"] = proto.premier(proto.premier(lutteur, 7, 2, b""), 2, 0, 0)
            # D1b-45 : quel monstre (MonsterIdentity : f3 { f2 { f1 grade, f2 modèle, f3 niveau } })
            f["modele"] = proto.premier(proto.premier(proto.premier(lutteur, 3, 2, b""), 2, 2, b""), 2, 0, 0)
            f["grade"] = proto.premier(proto.premier(proto.premier(lutteur, 3, 2, b""), 2, 2, b""), 1, 0, 1)
        compagnon = proto.premier(lutteur, 8, 2)
        if compagnon is not None:      # D1b-290 : un compagnon (f8 = ljr { f1 maître, f2 son nom, f3 compagnon, f4 niveau })
            f["compagnon"] = proto.premier(compagnon, 3, 0, 0)
            f["maitre"] = proto.signe(proto.premier(compagnon, 1, 0, 0))
            f["equipe"] = proto.premier(proto.premier(lutteur, 7, 2, b""), 2, 0, 0)
        fiche = proto.premier(lutteur, 2, 2, b"")
        self.lire_caracteristiques(f, fiche)
        for e in proto.tous(fiche, 5, 2):
            car = proto.premier(e, 1, 0, 0)
            pts = proto.premier(e, 5, 2)
            if pts is not None and car in (1, 23):
                val = proto.premier(pts, 1, 0, 0) + proto.premier(pts, 5, 0, 0)
                f["pa" if car == 1 else "pm"] = val
                f["pa_max" if car == 1 else "pm_max"] = val
            elif car == CAR_PORTEE:
                f["portee"] = self.valeur_detaillee(e)
        return ident

    def noter_camp(self, ident):
        """D1b-45 : le camp d'un combattant d'après sa case de placement (kba : f1 cases du camp 0, f2 du
        camp 1), noté une fois, avant que le combat ne commence (ensuite les cases changent)."""
        f = self.combattants.get(ident)
        if not f or f.get("camp_placement") is not None or self.tours:
            return
        for camp in (0, 1):
            if f.get("case", -1) in self.placement.get(camp, []):
                f["camp_placement"] = camp

    @staticmethod
    def valeur_detaillee(e):
        """Une caractéristique au « molde » détaillé : f4 { f2 base, f7 équipement, f8 embrujo }."""
        v = proto.premier(e, 4, 2, b"")
        return sum(proto.signe(proto.premier(v, n, 0, 0)) for n in (2, 7, 8))

    @staticmethod
    def lire_caracteristiques(f, fiche):
        """D1a-89 : toutes les caractéristiques d'une fiche (FightProtocol.SheetEntry : monstre f2 { f2 total }, joueur
        f4 { f2 base, f7 équipement, f8 envoûtement }). La 0 est la vie max, la 97 ce qui manque."""
        cars = f.setdefault("cars", {})
        for e in proto.tous(fiche, 5, 2):
            car = proto.premier(e, 1, 0, 0)
            monstre, joueur = proto.premier(e, 2, 2), proto.premier(e, 4, 2)
            if monstre is not None:
                base = total = proto.signe(proto.premier(monstre, 2, 0, 0))
            elif joueur is not None:
                base = proto.signe(proto.premier(joueur, 2, 0, 0))
                total = base + sum(proto.signe(proto.premier(joueur, n, 0, 0)) for n in (7, 8))
            else:
                continue
            if car == 0:
                if base > 0:
                    f["vie_max"] = base
            elif car == 97:
                f["perdu"] = max(0, -base)
            else:
                cars[car] = total

    def lire_ma_fiche(self, c):
        """D1a-51 : la fiche que le serveur envoie au personnage (jxw) remplace ce qu'on croyait.
        PA et PM : valeur absolue, celle du tour en cours ou, hors de son tour, celle du prochain
        (FightHandler.HuecosDeFicha) ; f5 vide = 0. Portée : base + équipement + embrujo."""
        moi = self.combattants.get(self.moi())
        if moi is None:
            return
        for e in proto.tous(proto.premier(c, 3, 2, b""), 5, 2):
            car = proto.premier(e, 1, 0, 0)
            pts = proto.premier(e, 5, 2)
            if car in (1, 23) and pts is not None:
                moi["pa" if car == 1 else "pm"] = proto.premier(pts, 1, 0, 0) + proto.premier(pts, 5, 0, 0)
            elif car == CAR_PORTEE:
                moi["portee"] = self.valeur_detaillee(e)

    def recevoir(self, op, c):
        """Appelé pour chaque message du serveur (bot.du_serveur)."""
        if op == "kwx":        # D1a-57 : la liste des défis proposés (kwx { f1 secondes, f2 ldd { f2 défi } })
            self.defis_offerts = [proto.premier(l, 2, 0, 0) for l in proto.tous(c, 2, 2)]
            self.bot.evenements.put_nowait(("defis", list(self.defis_offerts)))
            return
        if op == "kuq":        # fin de la régénération, à l'entrée en combat : f1 vie, f4 vie max
            self.bot.vie, self.bot.vie_max = proto.premier(c, 1, 0, 0), proto.premier(c, 4, 0, 0)
            return
        if op == "jxw" and proto.signe(proto.premier(c, 1, 0, 0)) == self.moi() and self.bot.vie_max:
            # la fiche du personnage : la 97 (« malus de vie temporaire ») = vie - vie max d'entrée
            for e in proto.tous(proto.premier(c, 3, 2, b""), 5, 2):
                if proto.premier(e, 1, 0, 0) == 97:
                    v = proto.premier(e, 4, 2)
                    if v is not None:
                        self.bot.vie = self.bot.vie_max + proto.signe(proto.premier(v, 2, 0, 0))
            self.lire_ma_fiche(c)
        if op == "jxw" and self.actif:
            f = self.combattants.get(proto.signe(proto.premier(c, 1, 0, 0)))
            if f is not None:
                self.lire_caracteristiques(f, proto.premier(c, 3, 2, b""))
        if op == "jyj":
            self.jyj_pour = self.tour_de       # D1a-82 tour 4 : « à toi » reçu pour ce tour-là (peut_passer)
        if (op == "kmp" and proto.premier(c, 1, 0, 0) == 1) or (op == "kmu" and not self.actif):
            # « la carte qui vient est une carte de combat » : un combat commence
            self.remettre()
            self.actif = True
            self.debut = time.monotonic()
            self.carte = self.bot.carte
        elif not self.actif and op not in ("jyg", "kuf", "kba"):
            return
        elif op == "kba":
            if not self.actif:
                self.remettre()
                self.actif = True
                self.debut = time.monotonic()
            p = proto.premier(c, 1, 2, b"")
            self.carte = self.bot.carte or self.carte
            self.placement = {0: proto.empaquetes(proto.premier(p, 1, 2, b"")),
                              1: proto.empaquetes(proto.premier(p, 2, 2, b""))}
            for i in list(self.combattants):
                self.noter_camp(i)
            self.bot.evenements.put_nowait(("combat", "placement"))
        elif op == "jzu":
            self.equipes = [[proto.signe(proto.premier(m, 2, 0, 0)) for m in proto.tous(e, 3, 2)]
                            for e in proto.tous(c, 2, 2)]
        elif op == "jrk":
            self.carte = proto.premier(c, 4, 0, self.carte)
        elif op == "jxg":
            self.bloc(proto.premier(c, 2, 2, b""))
        elif op == "kmk":
            for e in proto.tous(c, 2, 2):
                qui = proto.signe(proto.premier(e, 3, 0, 0))
                if qui in self.combattants:
                    self.combattants[qui]["case"] = proto.premier(e, 1, 0, -1)
                elif qui != -1:
                    self.combattants[qui] = {"case": proto.premier(e, 1, 0, -1), "vivant": True, "pa": 6, "pm": 3}
                self.noter_camp(qui)
        elif op == "kai":
            mien = self.equipe_de(self.moi())
            self.allies_de_depart = {i for i, f in self.combattants.items() if f.get("monstre") and self.equipe_de(i) == mien}
            self.bot.evenements.put_nowait(("combat", "debut"))
        elif op == "jxb":
            for b in proto.tous(c, 1, 2):
                self.bloc(b)
        elif op == "jyy":
            qui = proto.signe(proto.premier(c, 3, 0, 0))
            barre = [(proto.premier(s, 3, 0, 0), proto.premier(s, 1, 0, 1)) for s in proto.tous(c, 6, 2)]
            if qui == self.moi():
                self.barre = barre
            else:
                self.barres[qui] = barre       # D1b-290 : la barre d'un combattant qu'on pilote (compagnon)
        elif op == "jxm":
            # f1 { f1 { f2 qui le porte, f3 n° du buff, f10 l'état }, f3 l'effet } ; 950 pose un état
            b = proto.premier(c, 1, 2, b"")
            effet = proto.premier(b, 3, 0, 0)
            if effet in (950, 952):
                d = proto.premier(b, 1, 2, b"")
                cle = (proto.signe(proto.premier(d, 2, 0, 0)), proto.premier(d, 3, 0, 0))
                self.buff_du_sort[cle] = proto.premier(d, 14, 0, 0)
                if proto.premier(d, 15, 0, 0) != int(R("combat.famille_en_attente", 7)):
                    (self.etats if effet == 950 else self.suspendus)[cle] = proto.premier(d, 10, 0, 0)
        elif op == "jya":
            self.buff_tombe(proto.signe(proto.premier(c, 1, 0, 0)), proto.premier(c, 2, 0, 0))
        elif op == "jzc":
            self.tour_de = proto.signe(proto.premier(c, 1, 0, 0))
            if self.tour_de == self.moi():
                self.tours += 1
            elif self.tour_de in self.morts and not self.combattants.get(self.tour_de, {}).get("vivant", True):
                n = self.tours_de_morts[self.tour_de] = self.tours_de_morts.get(self.tour_de, 0) + 1
                if n == int(R("combat.fantome_tours", 3)):
                    self.fantome = self.tour_de
                    self.note(T("combat.fantome", "le serveur fait jouer {q}, qu'il a annoncé mort ({n} tours) : combat "
                                "impossible à finir pour un joueur", q=self.tour_de, n=n))
        elif op == "jyt":
            if proto.signe(proto.premier(c, 2, 0, 0)) == self.moi():
                self.mon_tour.clear()
        elif op == "jyj" and self.tour_de != self.moi() and self.est_mon_compagnon(self.tour_de) \
                and getattr(self, "pantin", "") != "main" and self.pilote:
            # D1b-290 : le tour de son compagnon : il lance un de ses sorts, puis passe
            self.note(f"tour de son compagnon {self.tour_de} : à nous de le jouer")
            asyncio.ensure_future(self.jouer_compagnon(self.tour_de))
        elif op == "jyj" and self.tour_de != self.moi() and self.tour_de in self.mes_invocations()                 and getattr(self, "pantin", "") != "main" and self.pilote and not getattr(self, "pantin_actif", False):
            # D1a-57 : son invocation contrôlable (Osamodas…) : le joueur simple passe son tour
            self.note(f"tour de son invocation {self.tour_de} : passé")
            asyncio.ensure_future(self.passer_invocation(self.tour_de))
        elif op == "jyj" and self.tour_de != self.moi() and self.combattants.get(self.tour_de, {}).get("monstre"):
            # D1a-38 : le tour d'un monstre qu'on contrôle (le Pantin) ; pantin=main : à la souris.
            self.note(f"contrôle de {self.tour_de} : à nous de le jouer")
            if getattr(self, "pantin", "") != "main":
                asyncio.ensure_future(self.jouer_controle(self.tour_de))
        elif op == "jyj":
            if self.tour_de == self.moi():
                self.jyj_tour = self.tours     # 1/12 (tours_stricts=1) : « à toi » de CE tour-ci
            self.jyj_t = time.monotonic()      # D1a-82 tour 4 : bot.py retient la « fin de tour » que le jeu envoie juste après
            self.mon_tour.set()
            self.bot.evenements.put_nowait(("combat", "mon_tour"))
        elif op == "jsj":
            qui = proto.signe(proto.premier(c, 5, 0, 0))
            if qui == self.moi():
                self.marches_vues += 1
            cases = proto.empaquetes(proto.premier(c, 1, 2, b""))
            if qui in self.combattants and cases:
                self.combattants[qui]["case"] = cases[-1] & 0xFFF
        elif op == "jwe":
            self.action(c)
        elif op == "jwi":
            if proto.signe(proto.premier(c, 2, 0, 0)) == self.moi() and proto.premier(c, 3, 0, 0) == 3:
                self.actions_finies += 1
        elif op == "kuf":
            self.bot.evenements.put_nowait(("combat", "fin"))
        elif op == "jyg":
            self.lire_resultats(c)

    def action(self, c):
        auteur = proto.signe(proto.premier(c, 3, 0, 0))
        genre = proto.premier(c, 14, 0, 0)
        if genre == 103:
            mort = proto.signe(proto.premier(proto.premier(c, 4, 2, b""), 1, 0, 0))
            if mort in self.combattants:
                self.combattants[mort]["vivant"] = False
            self.morts.append(mort)
        elif genre == 514:     # D1a-89 : un envoûtement arrive au bout de sa durée : f23 { f1 n°, f5 qui }
            d23 = proto.premier(c, 23, 2, b"")
            self.buff_tombe(proto.signe(proto.premier(d23, 5, 0, auteur)), proto.premier(d23, 1, 0, 0))
        elif genre == 406:     # D1a-89 : les effets d'un sort retirés : f33 { f2 sort, f4 à qui }
            d33 = proto.premier(c, 33, 2, b"")
            sort, qui = proto.premier(d33, 2, 0, 0), proto.signe(proto.premier(d33, 4, 0, 0))
            for cle in [k for k, v in self.buff_du_sort.items() if k[0] == qui and v == sort]:
                self.buff_tombe(*cle)
        elif genre in (300, 303):
            self.bot.evenements.put_nowait(("lance", auteur, genre))
        elif genre == 401:     # D1b-45 : un glyphe posé (FightProtocol.BuildSpellGlyph / BuildGlyph), f32 { f1 {…} }
            corps = proto.premier(proto.premier(c, 32, 2, b""), 1, 2, b"")
            n = proto.premier(corps, 4, 0, 0)
            cases = {proto.premier(x, 3, 0, -1) for x in proto.tous(corps, 1, 2)} - {-1}
            cases.add(proto.premier(corps, 10, 0, -1))
            cases.discard(-1)
            g = self.glyphes.setdefault(n, {"cases": set(), "a": proto.signe(proto.premier(corps, 12, 0, auteur)),
                                            "sort": proto.premier(corps, 9, 0, 0),
                                            "declenche": proto.premier(corps, 3, 0, 0)})
            g["cases"] |= cases
        elif genre == 310:     # glyphe retiré : f22 { f1 n° }
            self.glyphes.pop(proto.premier(proto.premier(c, 22, 2, b""), 1, 0, 0), None)
        elif genre in (306, 307):   # glyphe déclenché : f9 { f1 case, f2 sur qui, f4 n° }
            d9 = proto.premier(c, 9, 2, b"")
            if proto.signe(proto.premier(d9, 2, 0, 0)) == self.moi():
                g = self.glyphes.get(proto.premier(d9, 4, 0, 0), {})
                if g and self.equipe_de(g.get("a", 0)) != self.equipe_de(self.moi()):
                    self.pris_glyphe += 1
                    self.note(f"glyphe ennemi n° {proto.premier(d9, 4, 0, 0)} (sort {g.get('sort')}) déclenché sur moi, case "
                              f"{proto.premier(d9, 1, 0, 0)} ({'en y entrant' if genre == 306 else 'début de tour dessus'})")
        d = proto.premier(c, 35, 2)            # téléportation : f1 case, f2 qui
        if d is not None:
            qui = proto.signe(proto.premier(d, 2, 0, 0))
            if qui in self.combattants:
                self.combattants[qui]["case"] = proto.premier(d, 1, 0, -1)
        d = proto.premier(c, 38, 2)            # poussée, attirance : f2 qui, f3 arrivée
        if d is not None:
            qui = proto.signe(proto.premier(d, 2, 0, 0))
            if qui in self.combattants:
                self.combattants[qui]["case"] = proto.premier(d, 3, 0, -1)
        d = proto.premier(c, 2, 2) if genre == 8 else None
        # échange de places (jwe 8, BuildSwap) : f2 { f1: ancienne case du lanceur, f2: l'autre, f3: la sienne }.
        # Seulement pour le 8 : d'autres jwe ont aussi un f2, et le lire comme un échange perdait la
        # vraie case des monstres (salle 3 du donjon, 29/10 : le bot ne trouvait plus sa cible).
        if d is not None:
            autre = proto.signe(proto.premier(d, 2, 0, 0))
            if autre in self.combattants and auteur in self.combattants:
                self.combattants[auteur]["case"], self.combattants[autre]["case"] = \
                    proto.premier(d, 3, 0, -1), proto.premier(d, 1, 0, -1)
        d = proto.premier(c, 40, 2)            # dommages : f2 victime, f3 combien
        if d is not None:
            victime, combien = proto.signe(proto.premier(d, 2, 0, 0)), proto.premier(d, 3, 0, 0)
            f = self.combattants.get(victime)
            if f is not None:
                f["perdu"] = f.get("perdu", 0) + combien
            if auteur == self.moi():
                self.degats_faits += combien
                self.degats_sur[victime] = self.degats_sur.get(victime, 0) + combien
        d = proto.premier(c, 6, 2) if genre == 3001 else None       # D1a-89 : soin f6 { f1 combien, f4 qui }
        if d is not None:
            f = self.combattants.get(proto.signe(proto.premier(d, 4, 0, 0)))
            if f is not None:
                f["perdu"] = max(0, f.get("perdu", 0) - proto.premier(d, 1, 0, 0))
        d = proto.premier(c, 1, 2)             # invocation : f1 { f1 { f1 { f1 { f3: 1, f4 { f1 { f1 case }, f3 id } } } } }
        if d is not None and genre not in (8, 103, 300, 303):
            try:
                corps = proto.premier(proto.premier(d, 1, 2, b""), 1, 2, b"")
                tete = proto.premier(corps, 1, 2, b"")
                if proto.premier(tete, 3, 0, 0) != 1 or proto.premier(tete, 4, 2) is None:
                    return
                lieu = proto.premier(tete, 4, 2, b"")
                ident = proto.signe(proto.premier(lieu, 3, 0, 0))
                if ident:
                    case = proto.premier(proto.premier(lieu, 1, 2, b""), 1, 0, -1)
                    modele = proto.premier(proto.premier(proto.premier(corps, 5, 2, b""), 3, 2, b""), 2, 0, 0)
                    if ident in self.combattants:
                        # D1b-45 : le même message ramène un monstre mort (FightHandler, résurrection) :
                        # ce n'est pas une invocation, il reprend sa place et son camp.
                        self.combattants[ident].update({"case": case, "vivant": True})
                        self.note(f"{ident} (monstre {modele}) revient en jeu, case {case}")
                        return
                    # une vraie invocation vient d'un monstre (id négatif), ou de l'adversaire en duel ;
                    # les vagues (FightWaves) arrivent au nom du joueur : pas des invocations à viser d'abord
                    invocation = auteur != ident and (auteur < 0 or self.pvp)
                    self.combattants[ident] = {"case": case, "vivant": True, "pa": 0, "pm": 0, "monstre": True,
                                               "equipe": self.equipe_de(auteur), "invocation": invocation,
                                               "invoque_par": auteur, "modele": modele, "pose_t": time.monotonic()}
                    if invocation and self.equipe_de(auteur) != self.equipe_de(self.moi()):
                        self.note(f"invocation ennemie {ident} (monstre {modele}) case {case}")
            except ValueError:
                pass

    def vague_annoncee(self, texte):
        """D1b-233 : « Vague N sur M ! » (FightWaves) : les monstres posés dans les secondes d'avant arrivent au nom
        d'un monstre (id négatif) mais sont une vague, pas des invocations à viser d'abord (vu au combat des vagues)."""
        import re
        if not re.search(R("motifs.vague", r"Vague \d+ sur \d+"), texte):
            return
        maintenant = time.monotonic()
        vus = [i for i, f in self.combattants.items()
               if f.get("invocation") and maintenant - f.get("pose_t", 0) <= R("combat.vague_fenetre_s", 3)]
        for i in vus:
            self.combattants[i]["invocation"] = False
        if vus:
            self.note(f"vague annoncée : {len(vus)} monstre(s) posé(s) juste avant ne sont pas des invocations")

    def lire_resultats(self, c):
        res = {"gagne": False, "kamas": 0, "objets": [], "xp": 0, "duree_ms": proto.premier(c, 4, 0, 0)}
        for e in proto.tous(c, 2, 2):
            qui = proto.premier(e, 3, 2, b"")
            if proto.signe(proto.premier(qui, 1, 0, 0)) != self.moi():
                continue
            res["gagne"] = proto.premier(e, 4, 0, 0) == 2
            butin = proto.premier(e, 2, 2, b"")
            res["kamas"] = proto.premier(butin, 1, 0, 0)
            for o in proto.tous(proto.premier(butin, 2, 2, b""), 1, 2):
                res["objets"].append((proto.premier(o, 4, 0, 0), proto.premier(o, 2, 0, 0)))
            niv = proto.premier(qui, 2, 2, b"")
            xp = proto.premier(proto.premier(proto.premier(niv, 1, 2, b""), 2, 2, b""), 1, 0, 0)
            res["xp"], res["niveau"] = xp, proto.premier(niv, 2, 0, 0)
        self.resultat = res
        self.actif = False
        self.fini.set()
        self.bot.evenements.put_nowait(("combat", "resultats"))

    # ─── le joueur simple ───────────────────────────────────────────────────────────

    def note(self, texte):
        self.journal.append(texte)
        self.bot.log("  combat : " + texte)

    def ma_case(self):
        return self.combattants.get(self.moi(), {}).get("case", -1)

    # ─── D1b-45 : les cas difficiles (glyphes, cibles prioritaires, distance) ──────

    def option(self, nom, defaut=""):
        """Les options du scénario en cours (params de l'ordre : groupes … invocs=0 priorite=3827 …)."""
        return str((getattr(self.bot, "options_combat", None) or {}).get(nom, defaut))

    def modeles(self, nom):
        return {int(x) for x in self.option(nom).replace(":", ",").split(",") if x.strip().lstrip("-").isdigit()}

    def cases_dangereuses(self):
        """Les cases des glyphes posés par l'autre camp (le glyphe mortel de Merkator, D1a-39) :
        on n'y entre pas et on n'y finit pas son tour. glyphes=0 : ignorés ; bon_glyphe=<sorts> : ceux-là
        sont à rechercher, pas à fuir."""
        if self.option("glyphes", "1") == "0":
            return set()
        bons = self.modeles("bon_glyphe")
        mien = self.equipe_de(self.moi())
        out = set()
        for g in self.glyphes.values():
            if g["sort"] in bons or g["declenche"] in bons:
                continue
            if self.equipe_de(g["a"]) != mien:
                out |= g["cases"]
        return out

    def bonnes_cases(self):
        """bon_glyphe=<sorts> : les cases des glyphes à rejoindre (le glyphe bleu de Torkélonia, D1a-40)."""
        bons = self.modeles("bon_glyphe")
        out = set()
        for g in self.glyphes.values():
            if bons and (g["sort"] in bons or g["declenche"] in bons):
                out |= g["cases"]
        return out

    def prioritaire(self, ident):
        """À abattre d'abord : une invocation ennemie (la Malamibe de la Baleine, D1a-39 ; invocs=0 pour
        ne pas le faire) ou un monstre de priorite=<modèles>."""
        f = self.combattants.get(ident, {})
        if f.get("modele") and f["modele"] in self.modeles("priorite"):
            return True
        return bool(f.get("invocation")) and self.option("invocs", "1") != "0"

    def distance_voulue(self, ident):
        """distance=<modèle>:cac,<modèle>:loin : ce monstre ne se frappe qu'au contact, ou que de loin
        (les diablotins de l'Aurore Pourpre, D1a-40). Rend 'cac', 'loin' ou ''."""
        f = self.combattants.get(ident, {})
        for morceau in self.option("distance").split(","):
            m, _, quoi = morceau.partition(":")
            if m.strip().isdigit() and f.get("modele") == int(m):
                return quoi.strip()
        return ""

    def obstacles(self):
        return self.bot.monde.obstacles_combat.get(self.carte, set())

    def pisables(self):
        return self.bot.monde.cases_combat.get(self.carte) or self.bot.monde.pisables.get(self.carte, set())

    def peut_lancer(self, s, depuis, vers, lances_ce_tour, pa, cible=None):
        if not s or not s["degats"] or s["pa"] > pa:
            return False
        if self.sorts_refuses.get(s["sort"]) == self.tours:     # refusé ce tour-ci : un autre (D1a-33)
            return False
        if lances_ce_tour.get(s["sort"], 0) >= s["par_tour"]:
            return False
        if cible is not None and lances_ce_tour.get((s["sort"], cible), 0) >= s["par_cible"]:
            return False
        d = portee_de(s, depuis, vers)
        if d < s["pmin"] or d > self.portee_max(s):
            return False
        if cible is not None:      # D1b-45 : un monstre qui ne se frappe qu'au contact, ou que de loin
            voulu = self.distance_voulue(cible)
            if (voulu == "cac" and d > 1) or (voulu == "loin" and d <= 1):
                return False
        if not alignee(s, depuis, vers):
            return False
        if s["vue"] and dist(depuis, vers) > 1 and not ligne_de_vue(depuis, vers, self.obstacles()):
            return False
        return True

    def portee_max(self, s):
        """Comme CastAsync : sans portée maximale dans la base, le serveur ne vérifie rien ; sinon
        base + portée du personnage, qui peut passer sous la portée minimale : le sort n'est alors
        plus lançable (D1a-51 ; même chose sur l'officiel d'après un rapport de son forum)."""
        if s["pmax"] <= 0 or not s.get("modifiable", True):
            return s["pmax"]
        return s["pmax"] + self.combattants.get(self.moi(), {}).get("portee", 0)

    def choisir_sort(self, depuis, vers, lances, pa, cible=None):
        bons = [s for s in (self.sorts.niveau(sp, g) for sp, g in self.barre)
                if s["sort"] not in getattr(self, "sans_sorts", ()) and self.peut_lancer(s, depuis, vers, lances, pa, cible)]
        # les sorts de la classe avant le coup de poing (sort 0), le plus cher d'abord
        bons.sort(key=lambda s: (s["sort"] == 0, -s["pa"]))
        return bons[0] if bons else None

    def atteignables(self, pm, traverser=False):
        """Cases atteignables avec pm pas (4 directions, cases du combat, sans traverser personne).
        D1b-298c : traverser=True laisse passer sur les glyphes ennemis (pas finir dessus : à l'appelant)."""
        dep = self.ma_case()
        pis, occ = self.pisables(), self.occupees(sauf=self.moi())
        if not traverser:
            occ = occ | self.cases_dangereuses() - {dep}    # D1b-45 : ni traverser ni finir dans un glyphe ennemi
        vus = {dep: None}
        file = deque([(dep, 0)])
        while file:
            c, n = file.popleft()
            if n == pm:
                continue
            for v in voisins4(c):
                if v in vus or v not in pis or v in occ or v in self.interdites or self.bloquee(v):
                    continue
                vus[v] = c
                file.append((v, n + 1))
        return vus

    def chemin_vers(self, vus, but):
        out = [but]
        while vus[out[-1]] is not None:
            out.append(vus[out[-1]])
        return out[::-1]

    async def marcher(self, chemin):
        if len(chemin) < 2:
            return True
        if self.hors_de_mon_tour():
            return False
        if self.option("immobile") in ("1", "oui", "true"):
            # D1a-76 : option immobile=1 (défi Statue, Zombie raté…) : le joueur ne marche jamais, il frappe d'où il est
            self.note(f"immobile : pas de marche vers {chemin[-1]}")
            return False
        self.bot.vider_evenements()
        vues = self.marches_vues
        await self.bot.envoyer("jrw", proto.Pb().var(1, self.carte).paquet(2, carte.pas_du_chemin(chemin)).fin())
        fin = time.monotonic() + 5
        while time.monotonic() < fin:
            # D1a-89 : le serveur dit où la marche s'arrête : inutile d'attendre 5 s une case où l'on n'ira pas
            if self.ma_case() == chemin[-1] or self.marches_vues != vues:
                break
            await asyncio.sleep(R("pauses.combat.marcher_2", 0.1))
        await asyncio.sleep(R("pauses.combat.marcher_1", 0.25) * len(chemin))
        ok = self.ma_case() == chemin[-1]
        self.note(f"marche {chemin[0]} → {chemin[-1]} ({len(chemin) - 1} PM)" + ("" if ok else " : REFUSÉE"))
        if not ok:
            self.refus += 1
            # D1a-82 tour 4 : le serveur arrête la marche en chemin (monstre invisible, piège : Obsidiantre, Chêne Mou) ;
            # la case d'après celle où le joueur s'est arrêté est évitée quelques tours (combat.case_bloquee_tours)
            ici = self.ma_case()
            if ici in chemin[:-1]:
                suivante = chemin[chemin.index(ici) + 1]
                self.bloquees[suivante] = self.tours
                self.note(f"case {suivante} évitée (marche arrêtée en {ici})")
        return ok

    def bloquee(self, case):
        t = self.bloquees.get(case)
        return t is not None and self.tours - t < R("combat.case_bloquee_tours", 2)

    async def lancer(self, s, cible, case, quoi=""):
        if self.hors_de_mon_tour():
            return False
        self.bot.vider_evenements()
        finies = self.actions_finies
        await self.bot.envoyer("jwh", proto.Pb().var(1, case).var(4, s["sort"]).fin())
        ev = await self.bot.attendre(lambda e: e[0] == "lance" and e[1] == self.moi(), R("combat.lancer_reponse_s", 3))
        if ev is not None:
            fin = time.monotonic() + R("combat.action_finie_s", 4)
            while self.actions_finies == finies and time.monotonic() < fin and not self.fini.is_set():
                await asyncio.sleep(R("pauses.combat.lancer_1", 0.05))      # les dommages arrivent avec la fin de l'action
        await asyncio.sleep(self.bot.delai("apres_sort_s", R("combat.apres_sort_s", 0.6)))
        if ev is None:
            self.refus += 1
            self.note(f"sort {s['sort']}{' (' + quoi + ')' if quoi else ''} sur {cible} (case {case}) : REFUSÉ")
            return False
        self.lances += 1
        self.note(f"sort {s['sort']} ({s['pa']} PA){' (' + quoi + ')' if quoi else ''} sur {cible} (case {case})")
        return True

    async def placer(self):
        """Se met sur la case de départ la plus proche des ennemis, puis « prêt »."""
        moi = self.moi()
        # D1b-45 : sans monstre au placement, c'est un combat entre joueurs (duel) : les camps se lisent
        # sur les cases de placement, pas sur le signe de l'identifiant.
        self.pvp = len(self.combattants) >= 2 and not any(i < 0 for i in self.combattants)
        if self.pvp:
            self.note("combat entre joueurs : camps " + ", ".join(
                f"{i}={f.get('camp_placement')}" for i, f in self.combattants.items()))
        mien = self.equipe_de(moi)
        cases = self.placement.get(mien) or []
        adverses = self.placement.get(1 - mien) or []
        # D1a-57 : les ennemis sont sur leurs cases (kmk / jxg) : on se place par rapport à eux, sinon à leurs cases de départ
        ennemis = [f["case"] for i, f in self.combattants.items() if f["vivant"] and f.get("case", -1) >= 0
                   and i != moi and self.equipe_de(i) != mien] or adverses
        if cases and ennemis:
            occ = self.occupees(sauf=moi)
            libre = [c for c in cases if c not in occ]
            if libre:
                meilleure = self.case_de_placement(libre, ennemis)
                if meilleure != self.ma_case():
                    await self.bot.envoyer("jzy", proto.Pb().var(1, moi).var(2, meilleure).fin())
                    self.note(f"placement case {meilleure}")
                    await asyncio.sleep(R("pauses.combat.placer_1", 0.6))
        attente = float(self.option("pret_apres", "0") or 0)
        if attente:
            # D1a-57 : rester en placement avant « prêt » (le temps de choix des défis, par exemple)
            self.note(f"placement : {attente:g} s avant « prêt »")
            await asyncio.sleep(attente)
        await self.bot.envoyer("kaq", proto.Pb().var(1, 1).fin())
        self.note("prêt")

    def portee_du_joueur(self):
        """D1a-57 : la plus grande portée de ses sorts de dommages (1 : pas de sort de dommages connu)."""
        portees = [self.portee_max(s) for s in (self.sorts.niveau(sp, g) for sp, g in self.barre)
                   if s and s["degats"] and s["sort"] != 0]
        return max(portees) if portees else 1

    def case_de_placement(self, libres, ennemis):
        """D1a-57 : « se placer ». combat.placement = « auto » (défaut) : un joueur à distance (portée de ses sorts de
        dommages >= combat.portee_distance) prend la case la plus loin des ennemis d'où il en touche un ; un joueur au
        contact, la plus proche. « pres » / « loin » (ou l'option placement= de l'ordre) forcent l'un ou l'autre."""
        mode = self.option("placement", "") or R("combat.placement", "auto")
        portee = self.portee_du_joueur()
        if mode == "auto":
            mode = "loin" if portee >= int(R("combat.portee_distance", 4)) else "pres"
        d_min = {c: min(dist(c, a) for a in ennemis) for c in libres}
        if mode == "loin":
            touche = [c for c in libres if d_min[c] <= portee and any(ligne_de_vue(c, a, self.obstacles()) for a in ennemis)]
            if touche:
                c = max(touche, key=lambda c: d_min[c])
                self.note(f"placement à distance (portée {portee}) : case {c}, ennemi à {d_min[c]}")
                return c
        return min(libres, key=lambda c: d_min[c])

    def peut_viser(self, s, depuis, vers):
        """D1a-57 : portée, ligne et ligne de vue d'un sort, quel qu'il soit (soin, invocation, sort d'une fiche)."""
        d = portee_de(s, depuis, vers)
        if d < s["pmin"] or d > max(self.portee_max(s), s["pmin"]):
            return False
        if d > 0 and not alignee(s, depuis, vers):
            return False
        if s["vue"] and dist(depuis, vers) > 1 and not ligne_de_vue(depuis, vers, self.obstacles()):
            return False
        return True

    def mes_invocations(self):
        """Ses invocations vivantes : posées par lui (jwe), ou, contre des monstres, tout monstre de son camp (le bloc
        jxg d'une invocation ne dit pas qui l'a posée)."""
        moi, mien = self.moi(), self.equipe_de(self.moi())
        return [i for i, f in self.combattants.items() if f["vivant"] and i != moi and
                (f.get("invoque_par") == moi or (not self.pvp and f.get("monstre") and i not in self.allies_de_depart
                                                 and self.equipe_de(i) == mien))]

    async def soigner(self, pa, lances):
        """D1a-57 : sous combat.soin_sous (part de sa vie), un sort de soin sur soi s'il y en a un de lançable."""
        bot = self.bot
        if not bot.vie_max or bot.vie >= bot.vie_max * float(self.option("soin_sous", "") or R("combat.soin_sous", 0.5)) or self.option("soins", "1") == "0":
            return pa
        ici = self.ma_case()
        for sp, g in self.barre:
            s = self.sorts.niveau(sp, g)
            if not s or not s["soin"] or s["pa"] > pa or lances.get(s["sort"], 0) >= s["par_tour"] \
                    or self.sorts_refuses.get(s["sort"]) == self.tours or not self.peut_viser(s, ici, ici):
                continue
            if await self.lancer(s, self.moi(), ici, quoi="soin"):
                self.soins += 1
                lances[s["sort"]] = lances.get(s["sort"], 0) + 1
                return pa - s["pa"]
            self.sorts_refuses[s["sort"]] = self.tours
        return pa

    async def invoquer(self, pa, lances):
        """D1a-57 : une invocation (combat.invocations_max vivantes au plus) sur une case libre, la plus proche de
        l'ennemi le plus proche, si un sort d'invocation est lançable."""
        if len(self.mes_invocations()) >= int(R("combat.invocations_max", 1)) or self.option("invoquer", "1") == "0":
            return pa
        ici = self.ma_case()
        ennemis = self.ennemis()
        if not ennemis:
            return pa
        proche = min((self.combattants[e]["case"] for e in ennemis), key=lambda c: dist(ici, c))
        libres = [c for c in self.pisables() if c not in self.occupees()]
        for sp, g in self.barre:
            s = self.sorts.niveau(sp, g)
            if not s or not s["invocation"] or s["pa"] > pa or lances.get(s["sort"], 0) >= s["par_tour"] \
                    or self.sorts_refuses.get(s["sort"]) == self.tours:
                continue
            cases = [c for c in libres if self.peut_viser(s, ici, c)]
            if not cases:
                continue
            case = min(cases, key=lambda c: (dist(c, proche), dist(ici, c)))
            if self.invocations_refusees.get(s["sort"], 0) >= int(R("combat.invocation_refus_max", 2)):
                continue
            if await self.lancer(s, 0, case, quoi="invocation"):
                self.invocations += 1
                lances[s["sort"]] = lances.get(s["sort"], 0) + 1
                return pa - s["pa"]
            self.sorts_refuses[s["sort"]] = self.tours
            self.invocations_refusees[s["sort"]] = self.invocations_refusees.get(s["sort"], 0) + 1
        return pa

    async def reculer(self, moi):
        """D1a-57 : un joueur à distance qui finit au contact d'un ennemi s'en éloigne avec ses PM restants."""
        pm = moi.get("pm", 0)
        if pm <= 0 or not R("combat.reculer", True) or self.portee_du_joueur() < int(R("combat.portee_distance", 4)):
            return False
        ici = self.ma_case()
        ennemis = [self.combattants[e]["case"] for e in self.ennemis()]
        if not ennemis or min(dist(ici, c) for c in ennemis) > 1:
            return False
        vus = self.atteignables(pm)
        but = max(vus, key=lambda c: (min(dist(c, e) for e in ennemis), -len(self.chemin_vers(vus, c))))
        if but == ici:
            return False
        self.note(f"recul : case {ici} → {but}")
        return await self.marcher(self.chemin_vers(vus, but))

    async def tricher_en_ligne(self, pa):
        """Lance UNE fois un sort « en ligne » sur un ennemi à portée mais pas en ligne : ce qu'un
        jeu modifié pourrait envoyer. Le serveur doit le refuser (ControleSorts, étape D1a-43)."""
        ici = self.ma_case()
        for sp, g in self.barre:
            s = self.sorts.niveau(sp, g)
            if not s or not s["ligne"] or not s["degats"] or s["pa"] > pa:
                continue
            for e in self.ennemis():
                c = self.combattants[e]["case"]
                if s["pmin"] <= dist(ici, c) <= s["pmax"] and not en_ligne(ici, c)                         and (not s["vue"] or ligne_de_vue(ici, c, self.obstacles())):
                    self.bot.vider_evenements()
                    await self.bot.envoyer("jwh", proto.Pb().var(1, c).var(4, s["sort"]).fin())
                    ev = await self.bot.attendre(lambda x: x[0] == "lance" and x[1] == self.moi(), 3)
                    self.resultat_essai = {"sort": s["sort"], "de": ici, "vers": c, "accepte": ev is not None}
                    self.note(f"ESSAI sort « en ligne » {s['sort']} de {ici} vers {c} (pas en ligne) : "
                              + ("ACCEPTÉ (anormal)" if ev else "refusé, comme attendu"))
                    self.essai_ligne = False
                    return ev is not None
        return False

    async def passer_invocation(self, qui):
        await asyncio.sleep(self.bot.delai("avant_geste_s", R("combat.avant_geste_s", 0.8)))
        sort = getattr(self, "invoc_sort", None)
        if sort and self.tour_de == qui and getattr(self, "invoc_marche", False):
            # D1b-235 (épreuve des Invocations) : invocation-sort ... marche=1 : elle s'approche (ses PM) d'une case d'où
            # le sort touche la cible (cible=<modèle> ou, à défaut, une invocation ennemie, sinon l'ennemi le plus proche),
            # le lance autant de fois que le sort le permet, puis passe
            try:
                await self.invocation_marche_et_frappe(qui, sort)
            except Exception as e:
                self.note(f"invocation interrompue : {type(e).__name__}: {e}")
        elif sort and self.tour_de == qui:
            # D1b-233 : geste invocation-sort : l'invocation lance son sort sur l'ennemi le plus proche, puis passe
            ici = self.combattants.get(qui, {}).get("case", -1)
            proches = sorted(self.ennemis(), key=lambda i: dist(ici, self.combattants[i]["case"]))
            if proches:
                await self.sort_autre(qui, sort, self.combattants[proches[0]]["case"])
        if self.tour_de == qui:
            await self.bot.envoyer("jxy")

    async def invocation_marche_et_frappe(self, qui, sort):
        """D1b-235 : le tour d'une invocation contrôlée (geste invocation-sort marche=1)."""
        f = self.combattants.get(qui, {})
        ici = f.get("case", -1)
        s = self.sorts.niveau(sort, 1)
        ennemis = self.ennemis()
        modele = getattr(self, "invoc_cible", None)
        if modele:
            vises = [i for i in ennemis if self.combattants[i].get("modele") == modele]
        else:
            vises = [i for i in ennemis if self.combattants[i].get("invoque_par")] or ennemis
        if not s or not vises or ici < 0:
            self.note(f"invocation {qui} : rien à viser (sort {sort}, ennemis {ennemis})")
            return
        cible_id = min(vises, key=lambda i: dist(ici, self.combattants[i]["case"]))
        cible = self.combattants[cible_id]["case"]
        # le bloc d'une invocation ne dit pas toujours ses PM et PA (0) : repli, le serveur tranche
        pm = f.get("pm") or int(R("combat.invocation_pm_repli", 3))
        pis, occ = self.pisables(), self.occupees(sauf=qui)
        vus, file = {ici: None}, deque([(ici, 0)])
        while file:
            c, n = file.popleft()
            if n == pm:
                continue
            for v in voisins4(c):
                if v not in vus and v in pis and v not in occ:
                    vus[v] = c
                    file.append((v, n + 1))

        def pas(c):
            n = 0
            while vus[c] is not None:
                c, n = vus[c], n + 1
            return n
        bons = [c for c in vus if self.peut_viser(s, c, cible)]
        self.note(f"invocation {qui} : case {ici}, {pm} PM, {f.get('pa')} PA, {len(vus)} case(s) atteignable(s), "
                  f"{len(bons)} d'où le sort {sort} porte sur {cible}")
        but = min(bons, key=pas) if bons else min(vus, key=lambda c: (dist(c, cible), pas(c)))
        if but != ici:
            ch = [but]
            while vus[ch[-1]] is not None:
                ch.append(vus[ch[-1]])
            await self.marcher_autre(qui, ch[::-1])
        if not bons:
            self.note(f"invocation {qui} : cible {cible_id} (case {cible}) hors de portée, approche seulement")
            return
        pa = f.get("pa") or int(R("combat.invocation_pa_repli", 6))
        for _ in range(min(s["par_tour"], max(1, pa // max(1, s["pa"])))):
            if self.tour_de != qui or self.fini.is_set() or not self.combattants.get(cible_id, {}).get("vivant"):
                break
            await self.sort_autre(qui, sort, self.combattants[cible_id]["case"])
            self.lances_invocation = getattr(self, "lances_invocation", 0) + 1

    def est_mon_compagnon(self, qui):
        """D1b-290 : ce combattant est le compagnon du bot (bloc f8, son maître = le bot)."""
        f = self.combattants.get(qui, {})
        return bool(f.get("compagnon")) and f.get("maitre") == self.moi()

    async def jouer_compagnon(self, qui):
        """D1b-290 : le tour de son compagnon. Ses sorts sont ceux de sa barre (jyy pour lui) : il s'approche (ses PM)
        d'une case d'où un sort de dommages touche l'ennemi le plus proche, le lance (sort_autre), puis passe.
        Rien de lançable : il s'approche et passe. Le serveur tranche (portée, PA, ligne de vue)."""
        await asyncio.sleep(self.bot.delai("avant_geste_s", R("combat.avant_geste_s", 0.8)))
        try:
            f = self.combattants.get(qui, {})
            ici = f.get("case", -1)
            barre = [s for s in (self.sorts.niveau(sp, g) for sp, g in self.barres.get(qui, [])) if s and s["degats"]]
            ennemis = sorted(self.ennemis(), key=lambda i: dist(ici, self.combattants[i]["case"]))
            if ennemis and ici >= 0:
                cible = self.combattants[ennemis[0]]["case"]
                pm, pa = f.get("pm", 3), f.get("pa", 6)
                pis, occ = self.pisables(), self.occupees(sauf=qui)
                vus, file = {ici: None}, deque([(ici, 0)])
                while file:
                    c, n = file.popleft()
                    if n == pm:
                        continue
                    for v in voisins4(c):
                        if v not in vus and v in pis and v not in occ:
                            vus[v] = c
                            file.append((v, n + 1))

                def pas(c):
                    n = 0
                    while vus[c] is not None:
                        c, n = vus[c], n + 1
                    return n
                choix = [(pas(c), -s["pa"], c, s) for c in vus for s in barre
                         if s["pa"] <= pa and self.peut_viser(s, c, cible)]
                if choix:
                    _, _, but, sort = min(choix, key=lambda x: (x[0], x[1]))
                else:
                    but, sort = min(vus, key=lambda c: (dist(c, cible), pas(c))), None
                if but != ici:
                    ch = [but]
                    while vus[ch[-1]] is not None:
                        ch.append(vus[ch[-1]])
                    await self.marcher_autre(qui, ch[::-1])
                if sort is not None and self.tour_de == qui:
                    await self.sort_autre(qui, sort["sort"], cible)
                    self.lances_compagnon = getattr(self, "lances_compagnon", 0) + 1
                else:
                    self.note(f"compagnon {qui} : aucun sort de dommages à portée de {cible}")
        except Exception as e:
            self.note(f"compagnon interrompu : {type(e).__name__}: {e}")
        if self.tour_de == qui:
            await self.bot.envoyer("jxy")
            self.note(f"compagnon {qui} : fin du tour")

    async def marcher_autre(self, qui, chemin):
        """D1a-89 : la marche d'un combattant qu'on contrôle (attend où le serveur l'a mis)."""
        depart = self.combattants[qui]["case"]
        await self.bot.envoyer("jrw", proto.Pb().var(1, self.carte).paquet(2, carte.pas_du_chemin(chemin)).fin())
        fin = time.monotonic() + R("pauses.combat.marcher_autre_2", 3)
        while time.monotonic() < fin and self.combattants.get(qui, {}).get("case") == depart:
            await asyncio.sleep(R("pauses.combat.marcher_2", 0.1))
        await asyncio.sleep(R("pauses.combat.marcher_1", 0.25) * len(chemin))
        self.note(f"contrôle : marche {depart} → {self.combattants.get(qui, {}).get('case')} (voulu {chemin[-1]})")

    async def sort_autre(self, qui, sort, case):
        """D1a-89 : le sort d'un combattant qu'on contrôle."""
        self.bot.vider_evenements()
        await self.bot.envoyer("jwh", proto.Pb().var(1, case).var(4, sort).fin())
        ev = await self.bot.attendre(lambda e: e[0] == "lance" and e[1] == qui, R("combat.lancer_reponse_s", 3))
        await asyncio.sleep(R("pauses.combat.jouer_controle_2", 1))
        self.note(f"contrôle : sort {sort} de {qui} sur la case {case}" + ("" if ev else " : REFUSÉ"))

    async def jouer_controle(self, qui):
        """Marche vers le chef du groupe (id -1), lui lance le sort du monstre contrôlé, passe le tour."""
        await asyncio.sleep(R("pauses.combat.jouer_controle_1", 0.5))
        if self.joueur() == "tactique":
            if self.cerveau is None:
                self.cerveau = tactique.Joueur(self, ligne_de_vue)
            try:
                await self.cerveau.jouer_controle(qui, R("ids.sort_controle_denouement", 30669))
            except Exception as e:
                self.note(f"contrôle interrompu : {type(e).__name__}: {e}")
            if self.tour_de == qui:
                await self.bot.envoyer("jxy")
            return
        cible = self.combattants.get(-1, {}).get("case", -1)
        ici = self.combattants[qui]["case"]
        pis, occ = self.pisables(), self.occupees(sauf=qui)
        vus, file = {ici: None}, deque([(ici, 0)])
        while file:
            c, n = file.popleft()
            if n == 4:
                continue
            for v in voisins4(c):
                if v not in vus and v in pis and v not in occ:
                    vus[v] = c
                    file.append((v, n + 1))
        but = min(vus, key=lambda c: (abs(dist(c, cible) - 2), dist(c, cible)))
        if but != ici:
            ch = [but]
            while vus[ch[-1]] is not None:
                ch.append(vus[ch[-1]])
            ch.reverse()
            await self.bot.envoyer("jrw", proto.Pb().var(1, self.carte).paquet(2, carte.pas_du_chemin(ch)).fin())
            await asyncio.sleep(R("pauses.combat.jouer_controle_3", 0.4) * len(ch))
            self.note(f"contrôle : marche {ici} → {but}, chef en {cible}")
        await self.bot.envoyer("jwh", proto.Pb().var(1, self.combattants.get(-1, {}).get("case", cible))
                               .var(4, R("ids.sort_controle_denouement", 30669)).fin())
        self.note("contrôle : Dénouement lancé sur le chef")
        await asyncio.sleep(R("pauses.combat.jouer_controle_2", 1))
        if self.tour_de == qui:
            await self.bot.envoyer("jxy")
            self.note("contrôle : fin du tour")

    async def jouer_ouverture(self, pa):
        """Le prochain sort de l'ouverture : « 13774:pres », « 13774:loin », « 13774:egal » (une
        invocation à placer par rapport à l'ennemi le plus proche), « 13803:moi », « 13803:invoc »."""
        ouverture = getattr(self, "ouverture", None)
        if not ouverture:
            return pa
        sort, quoi = ouverture.pop(0)
        if sort == 0:   # « 0:rien » : ce tour-ci, on attend
            return pa
        ici = self.ma_case()
        ennemis = sorted(self.ennemis(), key=lambda i: dist(ici, self.combattants[i]["case"]))
        if not ennemis:
            return pa
        loin = self.combattants[ennemis[0]]["case"]
        d = dist(ici, loin)
        if quoi == "moi":
            case = ici
        elif quoi == "invoc":
            miens = [c for i, c in self.combattants.items() if i != self.moi() and i not in self.ennemis() and c["vivant"]]
            case = miens[0]["case"] if miens else ici
        else:
            libres = [c for c in self.pisables() if c not in self.occupees() and 1 <= dist(ici, c) <= 3]
            if quoi == "pres":
                case = min(libres, key=lambda c: dist(c, loin))
            elif quoi == "loin":
                case = max(libres, key=lambda c: dist(c, loin))
            else:
                case = min(libres, key=lambda c: (abs(dist(c, loin) - d), dist(ici, c)))
        self.note(f"ouverture : sort {sort} ({quoi}) case {case} ; moi case {ici}, ennemi {ennemis[0]} case {loin}")
        self.bot.vider_evenements()
        await self.bot.envoyer("jwh", proto.Pb().var(1, case).var(4, sort).fin())
        await asyncio.sleep(R("pauses.combat.jouer_ouverture_1", 1.0))
        return pa

    def joueur(self):
        """D1a-89 : qui joue ce combat : « tactique » ou « simple » (option joueur= de l'ordre ou du geste, sinon
        réglage combat.joueur). Un duel garde le joueur simple, sauf option."""
        voulu = self.option("joueur", "")
        if voulu in ("simple", "tactique"):
            return voulu
        return "simple" if self.pvp else R("combat.joueur", "simple")

    def strict(self):
        """1/12 (Kelba, D1b-298c) : tours_stricts=1 : un tour ne se joue que sur le « à toi » de CE tour (jzc pour moi
        puis jyj), une seule fois ; la fin de tour (jxy) n'est envoyée que si c'est toujours ce tour-là. Éteint par défaut."""
        return self.option("tours_stricts", "0") in ("1", "oui", "true")

    async def a_toi_de_ce_tour(self):
        """tours_stricts=1 : attend (5 s au plus) le « à toi » de son tour en cours ; faux si ce n'est qu'un « à toi »
        resté d'avant (reçu pendant son tour d'avant ou celui d'un compagnon) ou si ce tour a déjà été joué."""
        t = time.monotonic() + float(R("combat.tours_stricts_attente_s", 5))
        while self.jyj_tour != self.tours and time.monotonic() < t and not self.fini.is_set():
            await asyncio.sleep(R("pauses.combat.jouer_3", 0.1))
        if self.jyj_tour != self.tours or self.tour_joue == self.tours:
            self.note(f"« à toi » d'un autre tour (tour {self.tours}) : ignoré (tours_stricts)")
            return False
        self.tour_joue = self.tours
        return True

    def toujours_mon_tour(self):
        """tours_stricts=1 : vrai tant que le tour commencé par jouer_tour est le tour en cours (sinon : rien à envoyer)."""
        if not self.strict():
            return True
        return self.tour_de == self.moi() and self.tours == self.tour_commence

    def hors_de_mon_tour(self):
        """tours_stricts=1 : une marche ou un sort pendant le tour d'un autre n'est pas envoyé (le serveur l'ignorerait et
        le bot attendrait sa réponse jusque dans son vrai tour : Kelba, D1b-298c)."""
        if self.actif and self.tour_commence is not None and not self.toujours_mon_tour():
            self.note(f"pas mon tour (tour de {self.tour_de}) : geste pas envoyé (tours_stricts)")
            return True
        return False

    async def jouer_tour(self):
        self.tour_commence = self.tours
        moi = self.combattants.get(self.moi(), {})
        pa, pm = moi.get("pa", 6), moi.get("pm", 3)
        portee = moi.get("portee", 0)
        # D1a-51 : ce que le serveur annonce pour ce tour. Sans rien à faire parce que les monstres ont
        # retiré PA, PM ou portée, ce n'est pas un blocage : le tour d'après peut être meilleur.
        retire = pa < moi.get("pa_max", pa) or pm < moi.get("pm_max", pm) or portee < 0
        self.note(f"tour {self.tours} : {pa} PA, {pm} PM, portée {portee:+d}")
        lances = {}
        agi = False
        # D1a-33 : une marche refusée ne vaut que pour ce tour (le tacle change d'un tour à l'autre) ;
        # gardées tout le combat, ces cases finissaient par immobiliser le bot.
        self.interdites.clear()
        # D1a-29 : l'ouverture écrite par l'étape (sort:quoi), une par tour ; passif = ne fait rien d'autre.
        pa = await self.jouer_ouverture(pa)
        if getattr(self, "passif", False):
            regle = (getattr(self.bot, "options_combat", None) or {}).get("fin")
            if regle:
                # D1a-82 tour 2 : un second passif qui doit quand même tenir la règle d'un défi (Collant :
                # fin=contact:joueur-allie) : il marche jusqu'à une case qui la tient avant de finir son tour
                try:
                    import gestes_combat as gc
                    vus, but = gc.choisir_case(self, None, regle)
                    if but is not None:
                        await gc.marcher_vers(self, vus, but)
                        self.note(f"tour {self.tours} : passif, marche case {but} ({regle})")
                except Exception as e:
                    self.note(f"tour {self.tours} : passif, règle {regle} pas tenue ({type(e).__name__}: {e})")
            await asyncio.sleep(R("pauses.combat.jouer_tour_2", 0.3))
            await self.bot.envoyer("jxy")
            self.note(f"fin du tour {self.tours} (passif, {pa} PA)")
            return True
        if self.essai_ligne and await self.tricher_en_ligne(pa):
            pa -= 3
        if self.joueur() == "tactique":
            if self.cerveau is None:
                self.cerveau = tactique.Joueur(self, ligne_de_vue)
            agi = await self.cerveau.jouer(pa, pm)
            if await self.finir_hors_glyphe(moi):
                agi = True
            return await self.finir_le_tour(moi, pa, agi, retire)
        # D1a-57 : se soigner s'il le faut, puis invoquer, avant de frapper
        avant = pa
        pa = await self.soigner(pa, lances)
        pa = await self.invoquer(pa, lances)
        if pa != avant:
            agi = True
        for _ in range(8):
            pa, pm = moi.get("pa", pa), moi.get("pm", pm)   # D1a-51 : la fiche du serveur fait foi
            ennemis = self.ennemis()
            if not ennemis:
                break
            ici = self.ma_case()
            # D1a-38 : option chef=1 : un coup par tour sur le chef du groupe (id -1), même annoncé invulnérable.
            if getattr(self, "frapper_chef", False) and -1 in ennemis and not lances.get("chef"):
                lances["chef"] = 1
                s = self.choisir_sort(ici, self.combattants[-1]["case"], lances, pa, -1)
                if s and await self.lancer(s, -1, self.combattants[-1]["case"]):
                    agi = True
                    lances[s["sort"]] = lances.get(s["sort"], 0) + 1
                    lances[(s["sort"], -1)] = lances.get((s["sort"], -1), 0) + 1
                    continue
            # D1a-33 : frapper un invulnérable ne sert à rien ; s'il ne reste qu'eux, on attend qu'ils
            # ne le soient plus, et ce tour compte comme joué (ce n'est pas un blocage).
            ennemis = [i for i in ennemis if not self.invulnerable(i)]
            if not ennemis:
                self.note("tous les ennemis sont invulnérables : on passe")
                agi = True
                break
            # D1b-45 : les cibles prioritaires d'abord (invocations ennemies, priorite=), puis la plus proche
            ennemis.sort(key=lambda i: (not self.prioritaire(i), dist(ici, self.combattants[i]["case"])))
            # 1) lancer d'ici, sur le plus proche qu'on peut toucher
            fait = False
            for e in ennemis:
                s = self.choisir_sort(ici, self.combattants[e]["case"], lances, pa, e)
                if s:
                    if await self.lancer(s, e, self.combattants[e]["case"]):
                        agi = True
                        lances[s["sort"]] = lances.get(s["sort"], 0) + 1
                        lances[(s["sort"], e)] = lances.get((s["sort"], e), 0) + 1
                    else:
                        # D1a-33 : « pa = 0 » perdait le tour, et le même sort refusé revenait à chaque
                        # tour (10 tours sans frapper au Ring) : on passe au sort suivant.
                        self.sorts_refuses[s["sort"]] = self.tours
                    fait = True
                    break
            if fait:
                continue
            # 2) marcher vers une case d'où l'on touche, sinon vers le plus proche
            if pm <= 0:
                break
            # D1a-33 : sans PA pour frapper, on ne va pas se coller aux monstres pour rien (Griffe à un
            # Pouce, Massassine, Coup Percutant : au contact, ils tuent ou font très mal).
            if not any(s and s["degats"] and s["pa"] <= pa for s in (self.sorts.niveau(sp, g) for sp, g in self.barre)):
                agi = True
                break
            vus = self.atteignables(pm)
            cible = self.combattants[ennemis[0]]["case"]
            but = None
            for c in sorted(vus, key=lambda c: (len(self.chemin_vers(vus, c)), dist(c, cible))):
                if any(self.choisir_sort(c, self.combattants[e]["case"], lances, pa, e) for e in ennemis):
                    but = c
                    break
            if but is None:
                but = min(vus, key=lambda c: (dist(c, cible), len(self.chemin_vers(vus, c))))
            if but == ici:
                break
            ch = self.chemin_vers(vus, but)
            if not await self.marcher(ch):
                # D1a-33 : la marche « 366 → 409 REFUSÉE » revenait en boucle, six tours puis abandon :
                # cette case-là est retirée pour ce tour, et on en cherche une autre.
                self.interdites.add(but)
                continue
            agi = True
        # D1b-45 : ne pas finir son tour dans un glyphe ennemi (il frappe au début du tour suivant), et
        # rejoindre un « bon » glyphe (bon_glyphe=) s'il en reste de quoi marcher.
        if await self.finir_hors_glyphe(moi):
            agi = True
        elif await self.reculer(moi):
            agi = True
        return await self.finir_le_tour(moi, pa, agi, retire)

    async def finir_le_tour(self, moi, pa, agi, retire):
        await asyncio.sleep(R("pauses.combat.jouer_tour_1", 0.3))
        if self.tour_de in (0, self.moi()) and not self.fini.is_set() and self.toujours_mon_tour():
            # D1a-89 : un sort a pu finir le tour (1031) ; 1/12 (tours_stricts=1) : jamais la fin d'un AUTRE tour
            await self.bot.envoyer("jxy")
        self.note(f"fin du tour {self.tours} ({moi.get('pa', pa)} PA, {moi.get('pm', 0)} PM restants)")
        if not agi and retire:
            self.note("rien à faire ce tour : PA, PM ou portée retirés")
            self.tours_prives += 1
            return True
        return agi

    async def finir_hors_glyphe(self, moi):
        pm = moi.get("pm", 0)
        if pm <= 0 or not self.toujours_mon_tour():
            return False
        ici = self.ma_case()
        danger, bonnes = self.cases_dangereuses(), self.bonnes_cases()
        vus = self.atteignables(pm)
        but = None
        if bonnes and ici not in bonnes:
            dans = [c for c in vus if c in bonnes]
            if dans:
                but = min(dans, key=lambda c: len(self.chemin_vers(vus, c)))
                self.note(f"vers le bon glyphe : case {but}")
        if but is None and ici in danger:
            hors = [c for c in vus if c not in danger and c != ici]
            if not hors and self.option("traverser_glyphes", "0") in ("1", "oui", "true"):
                # D1b-298c : glyphes de fin de tour (402, gardien du Marché de Kelba) : les traverser ne
                # coûte rien, seul y finir son tour tue. Option éteinte par défaut.
                vus = self.atteignables(pm, traverser=True)
                hors = [c for c in vus if c not in danger and c != ici]
            if hors:
                but = min(hors, key=lambda c: len(self.chemin_vers(vus, c)))
                self.note(f"sur un glyphe ennemi (case {ici}) : on en sort vers {but}")
            else:
                self.note(f"sur un glyphe ennemi (case {ici}) et aucune case hors glyphe à portée")
        if but is None:
            return False
        return await self.marcher(self.chemin_vers(vus, but))

    async def jouer(self, delai=None, placer=True):
        """Joue le combat en cours jusqu'aux résultats (ou au délai). Rend le résultat.
        D1a-57 : placer=False : le combat est déjà commencé (gestes d'une fiche, retour après une déconnexion) ;
        si c'est son tour, il le joue tout de suite."""
        debut = time.monotonic()
        fin = debut + (delai or R("delais.combat_s", 600))
        # D1a-89 : au délai, un combat qui avance encore (des coups qui portent) continue : ce n'est pas un délai du
        # jeu mais la patience du bot (delais.combat_max_s au plus ; delais.combat_sans_progres_s sans dommage : fini)
        fin_dure = fin if delai else max(fin, debut + float(R("delais.combat_max_s", 0)))
        progres, faits = debut, self.degats_faits
        self.pilote = True
        self.bloque = False
        abandonner = getattr(self, "abandonner", False)     # perdre exprès (donjon perdre=N, D1a-23)
        self.abandonner = False
        vides = 0
        if placer:
            await asyncio.sleep(R("pauses.combat.jouer_1", 1.0))
            await self.placer()
        elif self.tour_de == self.moi() and not self.fini.is_set():
            self.jyj_tour = self.tours
            self.mon_tour.set()
        while not self.fini.is_set() and self.fantome is None:
            maintenant = time.monotonic()
            if self.degats_faits != faits:
                progres, faits = maintenant, self.degats_faits
            if maintenant >= fin and (maintenant >= fin_dure
                                      or maintenant - progres >= float(R("delais.combat_sans_progres_s", 180))):
                break
            try:
                await asyncio.wait_for(self.mon_tour.wait(), 1.0)
            except asyncio.TimeoutError:
                continue
            self.mon_tour.clear()
            if self.fini.is_set():
                break
            # « à toi » (jyj) ne suffit pas : on attend aussi que le tour annoncé (jzc) soit le sien,
            # sinon le serveur ignore ce que le bot envoie (vu en salle 2 du donjon, 29/10).
            t = time.monotonic() + 5
            while self.tour_de != self.moi() and time.monotonic() < t and not self.fini.is_set():
                await asyncio.sleep(R("pauses.combat.jouer_3", 0.1))
            if self.tour_de == 0:
                self.tour_de = self.moi()      # D1a-57 : combat repris en plein tour (pas de jzc renvoyé) : « à toi » fait foi
                self.jyj_tour = self.tours
            if self.tour_de != self.moi():
                self.note("« à toi » reçu hors de son tour : ignoré")
                continue
            if self.strict() and not await self.a_toi_de_ce_tour():
                continue
            await asyncio.sleep(R("pauses.combat.jouer_2", 0.8))
            if self.strict() and self.tour_de != self.moi():
                self.note("tour passé à un autre pendant l'attente : ignoré (tours_stricts)")
                continue
            if abandonner:
                self.note("abandon voulu (perdre=) : le combat est perdu exprès")
                await self.bot.envoyer("kme")
                abandonner = False
                continue
            try:
                if await self.jouer_tour():
                    vides = 0
                else:
                    vides += 1
                if vides >= R("seuils.combat_tours_bloques", 6) and self.ennemis():
                    # six tours sans pouvoir ni frapper ni avancer : le bot abandonne (kme) plutôt que
                    # de tourner sans fin, et le combat est noté « bloqué » dans le rapport
                    self.bloque = True
                    self.note("BLOQUÉ : six tours sans rien pouvoir faire ; abandon du combat")
                    await self.bot.envoyer("kme")
                    vides = -999
            except Exception as e:  # un tour raté ne doit pas figer le combat
                self.note(f"tour interrompu : {type(e).__name__}: {e}")
                await self.bot.envoyer("jxy")
        self.pilote = False
        return self.resultat


# ─── D1a-57 : la graine du combat (bases\\combats.db de l'atelier, Journaux/Combats) ────────────────

def base_combats(bot):
    return bot.atelier / "bases" / R("graine.base", "combats.db")


def dernier_combat(bot):
    """Le numéro du dernier combat noté dans la copie (avant un cas ou un combat)."""
    f = base_combats(bot)
    if not f.exists():
        return 0
    try:
        with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
            return c.execute("select coalesce(max(Id), 0) from Combats").fetchone()[0]
    except sqlite3.Error:
        return 0


def combats_depuis(bot, apres, perso):
    """Les combats notés depuis `apres` où joue `perso` : numéro, graine (ligne « debut »), gagnant, rondes, et la
    commande qui le rejoue (banc Astresang Rejeu, docs/fight.md)."""
    f = base_combats(bot)
    if not f.exists():
        return []
    out = []
    try:
        with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
            lignes = c.execute("select Id, Genre, Carte, Gagnant, Rondes, Personnages from Combats where Id > ? order by Id",
                               (apres,)).fetchall()
            for (n, genre, carte_, gagnant, rondes, persos) in lignes:
                if perso and str(perso) not in str(persos or ""):
                    continue
                d = c.execute("select Donnees from Evenements where Combat=? and Genre='debut' order by N limit 1", (n,)).fetchone()
                graine = None
                if d:
                    try:
                        graine = json.loads(d[0]).get("graine")
                    except ValueError:
                        pass
                out.append({"numero": n, "graine": graine, "genre": genre, "carte": carte_, "gagnant": gagnant, "rondes": rondes,
                            "rejeu": R("graine.rejeu", 'dotnet run --project Astresang.Rejeu -c Release -- {numero} --combats "{combats}" --bases "{bases}"')
                            .format(numero=n, combats=f, bases=bot.atelier / "bases")})
    except sqlite3.Error as e:
        bot.log(f"  graine : {f} illisible ({e})")
    return out


async def graines_apres(bot, apres, perso, attente=None):
    """Comme combats_depuis, en laissant au serveur le temps d'écrire (il dépose ses lignes en tâche de fond)."""
    fin = time.monotonic() + (attente if attente is not None else R("graine.attente_s", 3))
    while True:
        r = combats_depuis(bot, apres, perso)
        if (r and all(x["graine"] is not None for x in r)) or time.monotonic() > fin:
            return r
        await asyncio.sleep(R("pauses.combat.graines_apres_1", 0.3))


def perso_gagne(bot, numero, perso):
    """D1b-236 : le camp de `perso` a-t-il gagné le combat `numero` (combats.db : Gagnant bleu/rouge, Combattants.Equipe
    0/1) ? None si on ne sait pas. Le journal du serveur est commun à tous les bots d'un atelier : « Fin du combat … :
    victoire » d'un autre bot ne prouve rien pour celui-ci."""
    f = base_combats(bot)
    if not f.exists():
        return None
    try:
        with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
            g = c.execute("select Gagnant from Combats where Id=?", (numero,)).fetchone()
            e = c.execute("select Equipe from Combattants where Combat=? and Personnage=?", (numero, perso)).fetchone()
    except sqlite3.Error:
        return None
    if not g or g[0] is None or not e:
        return None
    return {0: "bleu", 1: "rouge"}.get(e[0]) == str(g[0])


def victoire_trop_rapide(bot, numero, boss=()):
    """D1b-236 (DV.209, 30/11) : un bot renforcé ne doit pas tuer le boss avant qu'il ait joué. Rend un texte (la victoire
    ne compte pas) si le combat a duré moins de `campagne.victoire_rondes_min` rondes ou si le boss (modèles `boss`,
    sinon n'importe quel monstre d'origine) n'a lancé aucun sort ; None si la victoire compte ou si on ne sait pas lire."""
    f = base_combats(bot)
    if not f.exists():
        return None
    try:
        with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
            r = c.execute("select Rondes from Combats where Id=?", (numero,)).fetchone()
            monstres = c.execute("select Id, MonstreId from Combattants where Combat=? and Personnage=0 and Monstre=1"
                                 " and Nom not like 'invocado%'", (numero,)).fetchall()
            ids = [i for i, m in monstres if not boss or m in boss] or [i for i, m in monstres]
            sorts = c.execute(f"select count(*) from Evenements where Combat=? and Genre='sort' and Qui in ({','.join('?' * len(ids))})",
                              (numero, *ids)).fetchone()[0] if ids else 0
    except sqlite3.Error:
        return None
    mini = int(R("campagne.victoire_rondes_min", 3))
    if r and r[0] is not None and r[0] < mini:
        return T("campagne.victoire_trop_rapide_rondes", "victoire trop rapide : {r} ronde(s) (au moins {m})", r=r[0], m=mini)
    if ids and sorts == 0:
        return T("campagne.victoire_trop_rapide_sorts", "victoire trop rapide : le boss n'a lancé aucun sort")
    return None


def texte_graines(combats):
    if not combats:
        return ""
    return " ; " + "; ".join(T("graine.texte", "combat n° {n}, graine {g}", n=x["numero"], g=x["graine"]) for x in combats)
