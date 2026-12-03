"""Le joueur de combat « tactique » (étape D1a-89, lot J20) : il joue pour gagner, avec les seules règles du jeu.

combat.py tient l'état du combat et garde la main sur les gestes (marche, sort, fin de tour) ; ce module décide :

- d'où lancer : pour chaque case atteignable, le meilleur tour qu'on y joue (portée, ligne, vue, relances, limites) ;
- quoi lancer : dommages estimés comme le serveur (dés, caractéristique, puissance, fixes, critique, résistances,
  zone), corrigés par ce que le serveur a vraiment retiré aux coups d'avant ;
- sur qui : le monstre qui fait le plus mal pour le peu de vie qui lui reste, les cibles prioritaires de l'ordre d'abord,
  jamais un invulnérable, et ce qui ne perd rien au coup n'est plus qu'un dernier choix ;
- se renforcer et se soigner quand ça rapporte plus qu'un coup ;
- où finir : la case la moins exposée aux monstres (portée, pas, ligne de vue), sans perdre de vue sa prochaine cible.

Il ne lit que ce qu'un joueur voit (messages du serveur, fiches des sorts et des monstres) ; il n'envoie que des marches,
des sorts et des fins de tour. Réglages : reglages.json, `combat.tactique.*` (valeurs de repli dans REPLI).
Options d'un ordre ou d'un geste : celles du joueur simple (priorite=, distance=, glyphes=0, bon_glyphe=, sans=,
immobile=1, invoquer=0, soins=0, invocs=0), plus joueur=tactique|simple et sorts=<n°>,<n°> (seulement ceux-là).

Gestes de placement (30/11 nuit), tous désactivés tant que l'option n'est pas donnée (<m> = modèle de monstre) :
en_ligne=<m>,… / hors_ligne=<m>,… (ne le frapper qu'aligné / jamais aligné) ; alterner=<m>,… (contact puis distance
à chaque coup qui porte) ; selon_etat=<m>:<état>:cac|loin|ligne,… (selon l'état qu'il porte) ; finir_glyphe=1|<sorts>
(finir son tour sur un glyphe) ; pousser=<m>,… / attirer=<m>,… (préférer les sorts qui le poussent / l'attirent) ;
element=<m>:feu/air,… (ne le frapper qu'avec ces éléments) ; un_element=<m>,… (garder l'élément du premier coup) ;
gestes_boss=1 : ajoute les options de gestes-boss.json pour les boss présents (celles de l'ordre passent avant).

Gestes de mécanique (30/11 nuit, D1b-236), éteints eux aussi sans leur option ; gestes_mecanique=1 ajoute le champ
« mecanique » de gestes-boss.json pour les boss présents (et rend aussi lisibles par là les gestes de placement
ci-dessus et distance=<m>:cac|loin) :
cible_d_abord=<m>,… (à abattre d'abord) ; jamais=<m>,… (ne jamais le frapper) ; en_dernier=<m>,… (pas tant qu'il
reste un autre ennemi) ; pas_si_etat=<m>:<état>,… (pas tant qu'il porte l'état ; m=0 : tout monstre) ;
attendre_etat=<m>:<état>,… (seulement quand il porte l'état) ; sans_pousser=<m>,… (ni poussée ni attirance sur lui,
m=0 : sur personne) ; element_selon_etat=<m>:<état>:feu/air,… ; element_tour=<m>:eau>feu>terre>air (un élément par
tour, dans l'ordre) ; element_des_morts=<boss>:<m>=air,… (le boss seulement dans les éléments des <m> morts, et
pas avant qu'un soit mort) ; selon_mon_etat=<m>:<état>:cac|loin|ligne (selon l'état que JE porte) ;
loin_de=<m>:<cases>[:<tour>:<période>] (finir à au moins <cases> de lui ; avec tour et période : seulement ces
tours-là et celui d'avant) ; fin_contact=<m>,… (finir collé à lui) ; fin_hors_vue=<m>,… (finir hors de sa vue).

12 donjons durs (1/12), éteints sans leur option (sur l'ordre, ou dans gestes-boss.json avec gestes_mecanique=1) :
tueurs_indirects=1 (compter aussi la mort posée par glyphe ou piège : sort qui pose un sort à effet 141) ;
hors_portee_tueur=1 (ne pas entrer frapper dans l'allonge d'un tueur, finir hors de son allonge : ses PM plus la
portée) ; tueur_d_abord=1 (les tueurs d'abord) ; invocations_d_abord=1 (les invocations ennemies d'abord) ;
proteger_ronde=<r>,… (boucliers, renforts et soin la ronde d'avant et la ronde même) ; sans_progres=<n> (un ennemi
frappé dont la vie ne baisse pas en n rondes passe derrière ; rien qui baisse en 2n rondes : tours écourtés).

Bot en groupe (1/12 après-midi), éteints sans leur option : role=tank|soin|degats (tank : bouclier sur soi au contact,
finir collé au plus menaçant ; soin : soigner l'allié le plus touché sous soin_allies_sous=0.7, bouclier sur lui la
ronde dangereuse ; degats : hors_portee_tueur et tueur_d_abord) ; allonge=1 (rien à frapper : sort sur soi de portée
ou de PM, effets 117/128/78) ; rapprocher=<m>,…|1 (rien à frapper : bond au plus près de ce monstre) ;
gestes_groupe=1 : ajoute le champ « groupe » de gestes-boss.json pour les boss présents.

Défis tenus (nuit du 1/12, D1b-275), éteints sans leur option : tenir=<id>,… lit la condition de ces défis dans le
catalogue du client (datos/retos_*.json) et allume ce qu'il faut (table au-dessus de options_de_defi) : pas_tour=1|tout|0
(Zombi, Nómada, Estatua), mains_propres=1, fin_tour=contact_ennemi|loin_ennemi|contact_allie|loin_joueur, blitzkrieg=1,
versatile=1, un_element_tous=1, barbare=1, pas_les_invocations=1, cible_d_abord= / en_dernier= (Primero, Último) ;
invocations_max=<n>. Ces options s'écrivent aussi seules sur l'ordre.
frapper_des=<r> (2/12) : aucun coup avant la ronde r (victoire d'au moins 3 rondes : frapper_des=3).
"""
import json
import math
import re
import sqlite3
import time
from collections import defaultdict, deque

import importlib

import carte
import debloquer
from config import R, T

importlib.reload(debloquer)

REPLI = {
    "tour_s": 28, "actions_max": 16, "cout_par_pm": 12.0, "bonus_mort": 0.6, "poids_priorite": 8.0,
    "poids_invocation_sans_menace": 0.25, "poids_protege": 1.8, "poids_insensible": 0.04, "poids_deja_vise": 1.15,
    "poids_par_invocation": 0.25, "invocations_comptees_max": 4, "expo_tueur": 50.0,
    "vol_de_vie": 0.35, "valeur_retrait_pa": 45.0, "valeur_retrait_pm": 30.0, "valeur_repousse": 120.0,
    "dommages_a_moi": 1.2, "dommages_allie": 2.5, "renfort_gain_min": 0.12, "soin_sous": 0.55,
    "apprentissage": 0.5, "insensible_sous": 0.12, "insensible_coups": 2, "insensible_tours": 2,
    "expo_contact": 0.9, "expo_coin": 0.02, "expo_hors_portee": 0.25, "expo_hors_vue": 0.12,
    # effets (EffectsJson de SpellLevels)
    "elements_dommages": {"91": 3, "92": 1, "93": 4, "94": 2, "95": 0, "96": 3, "97": 1, "98": 4, "99": 2, "100": 0,
                          "2822": -1},
    "effets_vol": [91, 92, 93, 94, 95], "effets_sous_sort": [1160, 2160], "effets_retrait_pa": [101, 1079, 84],
    "effets_retrait_pm": [127, 1080, 77], "effets_repousse": [5, 1041], "effets_soin": [108, 143, 1109],
    "effets_pc_vie": [1048], "effets_mort": [141], "vie_de_reference": 8000,
    "effets_renfort": {"138": 1.0, "118": 0.4, "126": 0.4, "123": 0.4, "119": 0.4, "112": 3.0, "115": 2.0,
                       "1171": 6.0, "2812": 6.0},
    "duree_infinie": 4,
    "etats_sous_controle": [2130], "monstres_sans_retrait": [3483],
    # gestes de placement (30/11 nuit)
    "effets_attire": [6], "valeur_pousser": 150.0, "valeur_attirer": 150.0,
    # gestes de mécanique (30/11 nuit)
    "poids_cible_d_abord": 8.0, "expo_meca": 100.0,
    # 12 donjons durs (1/12) : options éteintes par défaut
    "effets_pose": [400, 401, 402], "expo_tueur_dur": 500.0, "poids_tueur": 6.0, "poids_invocation_d_abord": 4.0,
    "poids_sans_progres": 0.05, "effets_bouclier": [1020, 1039, 1040], "actions_si_bloque": 2,
    # bot en groupe (1/12 après-midi) : options éteintes par défaut
    "effets_allonge": {"117": 1.0, "128": 1.5, "78": 1.5}, "soin_allies_sous": 0.7,
    # défis tenus (nuit du 1/12) : blitzkrieg=1 et barbare=1
    "blitz_marge": 1.0, "contact_par_case": 0.5, "barbare_marge": 1.5, "barbare_sous": 0.3, "valeur_invulnerable": 40.0,
}
# role=tank|soin|degats (1/12 après-midi) : les options qu'un rôle allume quand l'ordre ne les donne pas
ROLES = {"tank": {"tank": "1", "proteger_toujours": "1"},
         "soin": {"soin_allies": "1", "soins": "1", "proteger_allies": "1"},
         "degats": {"hors_portee_tueur": "1", "tueur_d_abord": "1"}}
OUI = ("1", "oui", "true")

ELEMENTS = {"neutre": 0, "terre": 1, "feu": 2, "eau": 3, "air": 4}
FICHIER_GESTES_BOSS = "gestes-boss.json"
_tables_boss = {}

# ─── Défis tenus (nuit du 1/12, D1b-275) ─────────────────────────────────────────────────────────────────────
# tenir=<id>,<id> sur l'ordre (defis= est déjà pris : choix du défi proposé, campagne.g_combat) : le joueur tient ces défis, d'après leur condition dans le client (catalogue
# datos/retos_*.json, extrait de challengesdataroot : le world.db n'a pas de table des défis). Chaque condition
# allume des options du joueur, éteintes sans elles (une option écrite sur l'ordre passe avant) :
#   TM=1,0 Zombi           pas_tour=1       exactement un PM marché par tour
#   TM=m,0 Nómada          pas_tour=tout    tous ses PM marchés chaque tour
#   Tm<1,0 Estatua         pas_tour=0       finir sur sa case de départ (ni marche ni bond)
#   Sd!0   Manos limpias   mains_propres=1  aucun dommage direct : poisons (TB/TE), pièges, invocations
#   TD<2,…,e1 Audaz        fin_tour=contact_ennemi
#   TD>1,…,e1 Prudente     fin_tour=loin_ennemi
#   TD<2,hc0,hc0 Pegajoso  fin_tour=contact_allie
#   TD>1,hc0,hc0 Anacoreta fin_tour=loin_joueur
#   SW<1,1 Blitzkrieg      blitzkrieg=1     ne frapper un ennemi que si on l'achève dans le tour
#   SAt0   Versátil        versatile=1      chaque sort une seule fois par tour
#   SC=…   Elemental       un_element_tous=1  un seul élément de dommages pour tout le combat
#   CK#m,1 Primero         cible_d_abord=m ;  Ck#m,1 Último  en_dernier=m
#   Ma=1 « arma » Bárbaro  barbare=1        le coup qui achève part du contact (Challenges : RematadoCuerpoACuerpo)
#   Ma=1 « invocación enemiga » Protección  pas_les_invocations=1
# Crono, Dúo, Superviviente, Duelo (seul) : rien à changer, gagner suffit.
_retos = {}


def retos(atelier):
    """Le catalogue des défis du client (datos/retos_*.json de l'atelier), lu une fois : id -> fiche."""
    cle = str(atelier)
    if cle not in _retos:
        table = {}
        try:
            import pathlib
            for f in sorted(pathlib.Path(atelier, "datos").glob("retos_*.json"))[-1:]:
                table = {int(k): v for k, v in json.loads(f.read_text("utf-8")).get("retos", {}).items() if k.isdigit()}
        except (OSError, ValueError, TypeError):
            table = {}
        _retos[cle] = table
    return _retos[cle]


def options_de_defi(fiche):
    """Les options du joueur qui tiennent ce défi, d'après sa condition (cumplimiento) et sa description."""
    c = str((fiche or {}).get("cumplimiento") or "").strip()
    d = str((fiche or {}).get("descripcion") or "").lower()
    o = {}
    m = re.match(r"(CK|Ck)#(\d+)", c)
    if m:
        o["cible_d_abord" if m.group(1) == "CK" else "en_dernier"] = m.group(2)
    elif c.startswith("TM=1,"):
        o["pas_tour"] = "1"
    elif c.startswith("TM=m"):
        o["pas_tour"] = "tout"
    elif c.startswith("Tm<1"):
        o["pas_tour"] = "0"
    elif c.startswith("Sd!0"):
        o["mains_propres"] = "1"
    elif c.startswith("TD<2") or c.startswith("TD>1"):
        contact = c.startswith("TD<2")
        ennemi = c.split(",")[-1].startswith("e")
        o["fin_tour"] = ("contact_" if contact else "loin_") + ("ennemi" if ennemi else ("allie" if contact else "joueur"))
    elif c.startswith("SW<"):
        o["blitzkrieg"] = "1"
    elif c.startswith("SAt"):
        o["versatile"] = "1"
    elif c.startswith("SC="):
        o["un_element_tous"] = "1"
    elif c.startswith("Ma="):
        if "invocaci" in d and "enemig" in d:
            o["pas_les_invocations"] = "1"
        elif "arma" in d or "cuerpo a cuerpo" in d:
            o["barbare"] = "1"
    return o


def options_des_defis(ids, table):
    """Les options de plusieurs défis réunies (fin_tour, cible_d_abord, en_dernier : listes jointes)."""
    out = {}
    for i in ids:
        for k, v in options_de_defi(table.get(i)).items():
            if k in ("fin_tour", "cible_d_abord", "en_dernier") and out.get(k) and v not in out[k].split(","):
                out[k] += "," + v
            else:
                out.setdefault(k, v)
    return out


def gestes_boss(chemin=None):
    """Les options de geste par boss (gestes-boss.json à côté de ce fichier) : {modèle: {option: valeur}}."""
    return _table_boss("options", chemin)


def gestes_meca(chemin=None):
    """Les gestes de mécanique par boss (champ « mecanique » de gestes-boss.json), lus avec gestes_mecanique=1."""
    return _table_boss("mecanique", chemin)


def _table_boss(champ, chemin=None):
    if chemin is None and champ in _tables_boss:
        return _tables_boss[champ]
    import os
    p = chemin or os.path.join(os.path.dirname(os.path.abspath(__file__)), FICHIER_GESTES_BOSS)
    try:
        with open(p, encoding="utf-8") as f:
            brut = json.load(f)
    except (OSError, ValueError):
        brut = {}
    out = {}
    for k, v in (brut.get("boss") or {}).items():
        if str(k).isdigit() and isinstance(v, dict):
            out[int(k)] = {o: str(x) for o, x in (v.get(champ) or {}).items()}
    if chemin is None:
        _tables_boss[champ] = out
    return out


def options_des_boss(modeles, table, *autres):
    """Fusionne les options des boss présents : les listes de modèles s'ajoutent, le reste prend la 1re valeur."""
    out = {}
    for t, m in [(t, m) for t in (table,) + autres for m in sorted(set(modeles))]:
        for o, v in (t.get(m) or {}).items():
            if not v:
                continue
            if o in out and o != "finir_glyphe" and v not in out[o].split(","):
                out[o] = out[o] + "," + v
            else:
                out.setdefault(o, v)
    return out


def paires(texte):
    """« 4264:cac,7790:feu/air » -> {4264: ['cac'], 7790: ['feu/air']} (modèle : le reste après le 1er « : »)."""
    out = defaultdict(list)
    for morceau in str(texte or "").split(","):
        m, _, reste = morceau.strip().partition(":")
        if m.strip().isdigit() and reste.strip():
            out[int(m)].append(reste.strip())
    return dict(out)


def nombres(texte):
    return {int(x) for x in str(texte or "").replace(":", ",").split(",") if x.strip().isdigit()}


def elements_de(texte):
    """« feu/air » ou « 2/4 » -> {2, 4}."""
    out = set()
    for x in str(texte).replace("+", "/").split("/"):
        x = x.strip().lower()
        if x in ELEMENTS:
            out.add(ELEMENTS[x])
        elif x.isdigit():
            out.add(int(x))
    return out


def aligne(a, b):
    (ax, ay), (bx, by) = xy(a), xy(b)
    return a != b and (ax == bx or ay == by)

CAR_VIE, CAR_VIE_MANQUE, CAR_FIXES, CAR_CRITIQUE, CAR_PUISSANCE, CAR_DCRIT = 0, 97, 16, 18, 25, 87
CAR_FUITE, CAR_TACLE, DRAPEAU_TACLE = 78, 79, 128
CAR_PC_DISTANCE, CAR_PC_CAC, CAR_PC_SORTS, CAR_RES_TOUT = 120, 125, 123, 101
STAT = {0: 10, 1: 10, 2: 15, 3: 13, 4: 14}              # élément -> caractéristique
FIXE = {0: 92, 1: 88, 2: 89, 3: 90, 4: 91}
RESISTANCE = {0: 37, 1: 33, 2: 34, 3: 35, 4: 36}
CHAMP_GRADE = {0: "neutralResistance", 1: "earthResistance", 2: "fireResistance", 3: "waterResistance",
               4: "airResistance"}
DESSUS_DESSOUS = ((1, 0), (-1, 0), (0, 1), (0, -1))
DIAGONALES = ((1, 1), (-1, -1), (1, -1), (-1, 1))


def P(cle):
    v = R("combat.tactique." + cle)
    return REPLI[cle] if v is None else v


def xy(c):
    return carte._POS[c]


def dist(a, b):
    (ax, ay), (bx, by) = carte._POS[a], carte._POS[b]
    return abs(ax - bx) + abs(ay - by)


def pas_jusqu_au_contact(libres, cibles):
    """2/12 (Audaz) : pour chaque case libre, le nombre de pas de marche jusqu'à une case collée à une des cibles
    (parcours en largeur depuis les cases de contact, sur les cases libres)."""
    depart = [v for x in cibles for v in voisins4(x) if v in libres]
    pas = {c: 0 for c in depart}
    file = deque(depart)
    while file:
        c = file.popleft()
        for v in voisins4(c):
            if v in libres and v not in pas:
                pas[v] = pas[c] + 1
                file.append(v)
    return pas


def voisins4(c):
    x, y = carte._POS[c]
    for dx, dy in DESSUS_DESSOUS:
        v = carte._CASE.get((x + dx, y + dy))
        if v is not None:
            yield v


# ─── les fiches des sorts et des monstres ────────────────────────────────────────────────────────

class Connaissances:
    """Ce que la copie dit des sorts et des monstres, lu une fois par atelier."""

    def __init__(self, atelier):
        self.base = atelier / "bases" / "world.db"
        self._sorts, self._monstres = {}, {}
        try:
            etats = json.loads((atelier / "datos" / "spell_states.json").read_text("utf-8"))
        except (OSError, ValueError):
            etats = {"56": {"invulnerable": True}}
        self.etats = {int(k): v for k, v in etats.items() if str(k).isdigit()}
        self.regles = debloquer.Regles(self.lire, self.etats)

    def lire(self, sql, valeurs):
        c = sqlite3.connect(f"file:{self.base.as_posix()}?mode=ro", uri=True, timeout=5)
        try:
            return c.execute(sql, valeurs).fetchone()
        finally:
            c.close()

    def sort(self, sort, grade, profondeur=0):
        cle = (sort, grade)
        if cle in self._sorts:
            return self._sorts[cle]
        self._sorts[cle] = None             # un sort qui se relance lui-même ne boucle pas
        r = self.lire("select Id, APCost, MinRange, MaxRange, CastInLine, CastTestLos, MaxCastPerTurn, MaxCastPerTarget, "
                      "NeedFreeCell, NeedTakenCell, Flags, MinCastInterval, InitialCooldown, CriticalHitProbability, "
                      "EffectsJson, CriticalEffectsJson, CastInDiagonal from SpellLevels "
                      "where SpellId=? and Grade<=? order by Grade desc limit 1", (sort, max(grade, 1)))
        if not r:
            return None
        s = {"sort": sort, "grade": grade, "id": r[0], "pa": r[1] or 0, "pmin": r[2] or 0, "pmax": r[3] or 0,
             "ligne": bool(r[4]), "vue": bool(r[5]), "par_tour": r[6] or 99, "par_cible": r[7] or 99,
             "case_libre": bool(r[8]), "case_prise": bool(r[9]), "modifiable": bool((r[10] or 0) & 64),
             "intervalle": r[11] or 0, "attente": r[12] or 0, "cc": r[13] or 0}
        try:
            effets = json.loads(r[14] or "[]")
        except ValueError:
            effets = []
        try:
            critiques = json.loads(r[15] or "[]")
        except ValueError:
            critiques = []
        elements = {int(k): v for k, v in P("elements_dommages").items()}
        renforts = {int(k): v for k, v in P("effets_renfort").items()}
        vols = set(P("effets_vol"))
        s.update(lignes=[], renfort=0.0, retire_pa=0, retire_pm=0, repousse=0, soin=0.0, deplace=False, invocation=False, pc_vie=0, pousse=0,
                 deplace_cible=False, frappe_invoquee=False, attire=0, bouclier=0.0, allonge=0.0)
        allonges = {int(k): v for k, v in P("effets_allonge").items()}
        for k, e in enumerate(effets):
            n, masque = e.get("effectId"), [t.strip() for t in str(e.get("targetMask", "")).split(",") if t.strip()]
            des, cotes = e.get("diceNum") or 0, e.get("diceSide") or 0
            declenche, duree = str(e.get("triggers", "I")), e.get("duration") or 0
            ennemi = any(t in ("A", "M") for t in masque) or not any(t in ("a", "g", "C", "c") for t in masque)
            a_moi = "C" in masque or ((s["pmax"] == 0 or s["pmin"] == 0) and "a" in masque)
            if "PB" in masque:              # la variante d'une ligne déjà comptée
                continue
            zone = e.get("zoneDescr") or {}
            if n in elements and des > 0:
                fois = 0
                if declenche == "I":
                    fois = 1 if duree == 0 else 0
                elif declenche in ("TB", "TE"):
                    fois = min(abs(duree), P("duree_infinie")) if duree else 1
                if not fois:
                    continue
                c = critiques[k] if k < len(critiques) and critiques[k].get("effectId") == n else None
                moyen = (des + max(cotes, des)) / 2
                cd, cc = (c.get("diceNum") or 0, c.get("diceSide") or 0) if c else (0, 0)
                s["lignes"].append({"element": elements[n], "moyen": moyen * fois, "direct": declenche == "I",
                                    "critique": ((cd + max(cc, cd)) / 2 if c else moyen * 1.2) * fois,
                                    "vol": n in vols, "masque": masque, "forme": zone.get("shape", 80),
                                    "taille": zone.get("param1", 1), "creux": zone.get("param2", 0),
                                    "baisse": (zone.get("damageDecreaseStepPercent") or 0) / 100})
            elif n in P("effets_sous_sort") and declenche == "I" and des > 0 and ennemi and profondeur < 2:
                enfant = self.sort(des, cotes or 1, profondeur + 1)
                if enfant:
                    for ligne in enfant["lignes"]:
                        s["lignes"].append({**ligne, "masque": [t for t in masque if t[:1] in "*eE"] + ligne["masque"]})
                    s["pc_vie"] = max(s["pc_vie"], enfant["pc_vie"])
            if declenche == "I" and n in allonges and a_moi and des > 0:
                s["allonge"] += allonges[n] * max(des, cotes)          # 1/12 après-midi : allonge=1 (+portée, +PM)
            if declenche == "I" and n in P("effets_bouclier") and (a_moi or "a" in masque):
                s["bouclier"] += max(des, cotes, e.get("value") or 0)     # 1/12 : proteger_ronde=
            if declenche == "I":
                if n == debloquer.P("effet_pousse") and des > 0 and (ennemi or "a" in masque):
                    s["pousse"] = max(s["pousse"], des)
                if n in debloquer.P("effets_deplace") and des > 0 and ennemi:
                    s["deplace_cible"] = True
                if n in P("effets_attire") and des > 0 and ennemi:
                    s["attire"] = max(s["attire"], des)
                if ennemi and n in P("effets_pc_vie"):
                    s["pc_vie"] = max(s["pc_vie"], min(100, des))
                elif ennemi and n in P("effets_mort") and "A" in masque:
                    s["pc_vie"] = 100
                if n in renforts and a_moi:
                    s["renfort"] += renforts[n] * max(des, cotes)
                elif n in P("effets_retrait_pa") and ennemi:
                    s["retire_pa"] = max(s["retire_pa"], des)
                elif n in P("effets_retrait_pm") and ennemi:
                    s["retire_pm"] = max(s["retire_pm"], des)
                elif n in P("effets_repousse") and ennemi:
                    s["repousse"] = max(s["repousse"], des)
                elif n in P("effets_soin") and (a_moi or "a" in masque):
                    s["soin"] += (des + max(cotes, des)) / 2
                elif n == 4:
                    s["deplace"] = True
                    s["bond"] = "C" in masque or "a" in masque
            if n in R("combat.effets_invocation", [181, 180, 1008, 1011]):
                s["invocation"] = True
        self._sorts[cle] = s
        return s

    def monstre(self, modele, grade):
        """La fiche d'un monstre, et ce qu'il peut faire en un tour : portée, pas, dommages."""
        cle = (modele, grade)
        if cle in self._monstres:
            return self._monstres[cle]
        m = {"vie": 1000, "pm": 3, "portee": 1, "menace": 100.0, "res": {}, "tacle": 0}
        d = self.lire("select Data from MonsterTemplates where Id=?", (modele,)) if modele else None
        try:
            tacle_possible = bool(int(json.loads(d[0]).get("m_flags", DRAPEAU_TACLE)) & DRAPEAU_TACLE)
        except (TypeError, ValueError, AttributeError):
            tacle_possible = True
        r = self.lire("select Grades from Monsters where Id=?", (modele,)) if modele else None
        try:
            grades = json.loads(r[0])["Array"]
            g = next((x for x in grades if x.get("grade") == grade), grades[-1])
            m.update(vie=g.get("lifePoints") or 1000, pm=g.get("movementPoints") or 0,
                     res={el: g.get(champ, 0) for el, champ in CHAMP_GRADE.items()})
            pa = g.get("actionPoints") or 6
            stat = max(g.get(k, 0) for k in ("strength", "intelligence", "chance", "agility"))
            portee, menace = 0, 0.0
            for n, grade_sort in debloquer.sorts_du_monstre(self.lire, modele, g.get("grade", 1)):
                s = self.sort(n, grade_sort) if n else None
                if not s or not (s["pc_vie"] or any("A" in l["masque"] for l in s["lignes"])):
                    continue
                fort = s["pc_vie"] / 100 * P("vie_de_reference")
                coup = sum(l["moyen"] for l in s["lignes"] if "A" in l["masque"]) * (100 + stat) / 100
                menace = max(menace, fort + coup * min(s["par_tour"], s["par_cible"], pa // max(1, s["pa"])))
                portee = max(portee, s["pmax"] + (g.get("bonusRange", 0) if s["modifiable"] else 0))
            # D1b-236 (30/11) : un sort de mort directe (effet 141) sur l'ennemi : 21 défaites sur 59 du jour viennent
            # d'un seul coup (Massassine 5053, Griffe à un Pouce 6517, Gloutage 1164), lancés au contact. Sa portée.
            tue = -1
            for n, grade_sort in debloquer.sorts_du_monstre(self.lire, modele, g.get("grade", 1)):
                ligne = self.lire("select EffectsJson, MaxRange from SpellLevels where SpellId=? order by Grade limit 1", (n,)) if n else None
                if ligne and re.search(r'"effectId":\s*141(?!\d)', ligne[0] or ""):
                    tue = max(tue, int(ligne[1] or 1))
            # 1/12 (12 donjons durs) : la mort posée par glyphe ou piège (effets 400-402, ou sous-sort 1160/2160, dont le
            # sort déclenché porte l'effet 141) : 946 du 1044 (Kimbo), 28767 des 7777-7780, 28957, 28986. Portée du sort
            # qui la pose plus la taille de sa zone. Lu seulement avec tueurs_indirects=1.
            tue_pose = -1
            for n, grade_sort in debloquer.sorts_du_monstre(self.lire, modele, g.get("grade", 1)):
                tue_pose = max(tue_pose, self.portee_mort_posee(n))
            m.update(portee=portee, menace=menace, tacle=g.get("agility", 0) // 10 if tacle_possible else None, tue=tue,
                     tue_pose=tue_pose)
        except (TypeError, ValueError, KeyError, IndexError, AttributeError):
            pass
        self._monstres[cle] = m
        return m


    def portee_mort_posee(self, sort):
        """La portée d'où ce sort pose une mort directe (glyphe, piège ou sous-sort dont l'effet 141 tue), sinon -1."""
        ligne = self.lire("select EffectsJson, MaxRange from SpellLevels where SpellId=? order by Grade desc limit 1",
                          (sort,)) if sort else None
        try:
            effets = json.loads(ligne[0] or "[]") if ligne else []
        except ValueError:
            return -1
        poses = set(P("effets_pose")) | set(P("effets_sous_sort"))
        for e in effets:
            enfant = e.get("diceNum") or 0
            if e.get("effectId") not in poses or not enfant or enfant == sort:
                continue
            sous = self.lire("select group_concat(EffectsJson, ' ') from SpellLevels where SpellId=?", (enfant,))
            if sous and re.search(r'"effectId":\s*141(?!\d)', sous[0] or ""):
                zone = (e.get("zoneDescr") or {}).get("param1") or 0
                return int(ligne[1] or 0) + int(zone if zone < 10 else 0)
        return -1


_CONNU = {}


def connaissances(atelier):
    return _CONNU.setdefault(str(atelier), Connaissances(atelier))


# ─── la zone d'un sort ───────────────────────────────────────────────────────────────────────────

def dans_zone(ligne, depuis, visee, case):
    """À quel pas du centre « case » est touchée (None : pas touchée). Une forme inconnue : la seule case visée."""
    if case == visee:
        return None if chr(ligne["forme"] or 80) in "Q#O" and ligne["taille"] else 0
    forme, n = chr(ligne["forme"] or 80), ligne["taille"]
    if forme in "aA":
        return 0
    (ax, ay), (bx, by) = xy(visee), xy(case)
    dx, dy = bx - ax, by - ay
    d = abs(dx) + abs(dy)
    if forme == "C":
        return d if max(1, ligne["creux"]) <= d <= n else None
    if forme == "O":
        return 0 if d == n else None
    if forme in "XQ":
        return d if (not dx or not dy) and d <= n else None
    if forme in "+#":
        return abs(dx) if abs(dx) == abs(dy) <= n else None
    if forme == "*":
        pas = max(abs(dx), abs(dy))
        return pas if (not dx or not dy or abs(dx) == abs(dy)) and pas <= n else None
    if forme == "G":
        pas = max(abs(dx), abs(dy))
        return pas if pas <= n else None
    if forme in "LT/-":
        (ox, oy) = xy(depuis)
        sx, sy = ax - ox, ay - oy
        sx, sy = ((sx > 0) - (sx < 0), 0) if abs(sx) >= abs(sy) else (0, (sy > 0) - (sy < 0))
        long, large = dx * sx + dy * sy, dx * -sy + dy * sx
        if forme in "L/":
            return long if not large and 0 <= long <= n else None
        return abs(large) if not long and abs(large) <= n else None
    return None


# ─── le joueur ───────────────────────────────────────────────────────────────────────────────────

class Joueur:
    """Le cerveau d'un combat : une instance par combat (Combat.tactique()), qui garde ce qu'elle a appris."""

    def __init__(self, cb, ligne_de_vue):
        self.cb = cb
        self.vue_brute = ligne_de_vue
        self.su = connaissances(cb.bot.atelier)
        self.recharges = {}         # sort -> tour où il se relance
        self.facteur = {}           # (sort, cible) -> vu / attendu
        self.sans_effet = {}        # cible -> [coups sans effet, tour du dernier]
        self.refus_places = set()   # (tour, sort, depuis, vers)
        self.refus_du_tour = defaultdict(int)
        self.vues = {}
        self.vise = None
        self.deblocage = debloquer.Deblocage(self, self.su.regles)
        self.a_epargner = set()     # combattants qu'on nous a fait contrôler : les frapper casse la mécanique
        self.controlables = set()   # leurs modèles : ni PA ni PM retirés, il faudra les faire jouer
        self.options_boss = None    # gestes_boss=1 : les options de gestes-boss.json des boss présents
        self.dernier_mode = {}      # alterner= : cible -> 'cac' | 'loin' du dernier coup qui a porté
        self.element_tenu = {}      # un_element= : cible -> élément du premier coup
        self.element_combat = None  # un_element_tous=1 (défi Elemental) : l'élément du premier coup du combat
        self._pas = {}              # pas_tour= (Zombi, Nómada) : tour -> PM marchés
        self.entames = {}           # blitzkrieg=1 : cible -> tour où on l'a frappée
        self._defis = None          # tenir=<ids> : les options tirées des conditions des défis

    # ─── l'état lu ───────────────────────────────────────────────────────────────────

    def vue(self, a, b):
        cle = (a, b) if a < b else (b, a)
        if cle not in self.vues:
            self.vues[cle] = self.vue_brute(a, b, self.obstacles)
        return self.vues[cle]

    def car(self, qui, numero):
        return (self.cb.combattants.get(qui, {}).get("cars") or {}).get(numero, 0)

    def monstre(self, qui):
        f = self.cb.combattants.get(qui, {})
        return self.su.monstre(f.get("modele", 0), f.get("grade", 1)) if f.get("monstre") \
            else {"vie": 4000, "pm": 5, "portee": 8, "menace": 600.0, "res": {}}

    def vie(self, qui):
        f = self.cb.combattants.get(qui, {})
        if qui == self.cb.moi() and self.cb.bot.vie_max:
            return max(1, self.cb.bot.vie)
        maxi = f.get("vie_max") or self.monstre(qui)["vie"]
        return max(1, maxi - f.get("perdu", 0))

    def etats_de(self, qui):
        return self.cb.etats_actifs(qui)

    def tacleurs(self, case):
        """Les ennemis au contact de cette case qui peuvent tacler, avec leur tacle (Placajes.cs)."""
        out = []
        for e in self.tous_ennemis:
            if dist(self.cb.combattants[e]["case"], case) != 1:
                continue
            if any((self.su.etats.get(x) or {}).get("cantTackle") for x in self.etats_de(e)):
                continue
            cars = self.cb.combattants[e].get("cars") or {}
            base = self.monstre(e).get("tacle", 0)
            if base is not None:
                out.append(cars.get(CAR_TACLE) or base)
        return out

    def tacle(self, case, pa, pm):
        """Ce qui reste en quittant cette case (Placaje.Calculer) : (PA, PM)."""
        moi = self.cb.moi()
        if any((self.su.etats.get(x) or {}).get("cantBeTackled") for x in self.etats_de(moi)):
            return pa, pm
        fuite, part = max(0, self.car(moi, CAR_FUITE)), 1.0
        for t in self.tacleurs(case):
            part *= min(1.0, (fuite + 2) / (2.0 * (max(0, t) + 2)))
        if part >= 1:
            return pa, pm
        perd = lambda n: min(n, math.floor(n * (1 - part) + 0.5 + 1e-9))
        return pa - perd(pa), pm - perd(pm)

    def pas_possibles(self, pa, pm):
        """Les cases où l'on arrive vraiment : le tacle coûte au départ, et on s'arrête au premier contact qui tacle.
        Rend (cases -> case d'avant, PA qu'il reste une fois parti)."""
        cb = self.cb
        ici = cb.ma_case()
        pa_apres, pm = self.tacle(ici, pa, pm) if pm > 0 else (pa, 0)
        sol = set(cb.pisables())
        pris = cb.occupees(sauf=cb.moi()) | (cb.cases_dangereuses() - {ici}) | cb.interdites
        arrete = {}
        vus, file = {ici: None}, deque([(ici, 0)])
        while file:
            c, n = file.popleft()
            if n >= pm:
                continue
            if c != ici:
                if c not in arrete:
                    arrete[c] = self.tacle(c, 100, 100) != (100, 100)
                if arrete[c]:
                    continue
            for v in voisins4(c):
                if v in vus or v not in sol or v in pris or cb.bloquee(v):
                    continue
                vus[v] = c
                file.append((v, n + 1))
        return vus, pa_apres

    async def bondir(self, pa, lances):
        """Taclé, un joueur à distance sort du contact par un bond (téléportation : le tacle n'y fait rien)."""
        if not self.a_distance or self.immobile() or self.contact_voulu():
            return False        # 2/12 : Audaz, Pegajoso (fin_tour=contact_…) : rester au contact, pas de bond de sortie
        ici = self.cb.ma_case()
        if self.tacle(ici, 100, 100) == (100, 100):
            return False
        libres = set(self.cb.pisables()) - {c for _, c in self.vivants} - self.cb.cases_dangereuses()
        cases = [self.cb.combattants[e]["case"] for e in self.tous_ennemis]
        for s in self.sorts:
            if not (s.get("bond") and s["case_libre"] and not s["lignes"] and self.disponible(s, lances, pa)):
                continue
            ou = [c for c in libres if self.vise_ok(s, ici, c) and not self.tacleurs(c)]
            if ou:
                case = max(ou, key=lambda c: (min(dist(c, v) for v in cases), sum(1 for v in voisins4(c) if v in libres)))
                return await self.lancer(s, 0, case, lances, quoi="bond")
        return False

    def intouchable(self, qui, distance=None):
        for e in self.etats_de(qui):
            d = self.su.etats.get(e) or {}
            if d.get("invulnerable"):
                return True
            if distance is not None and d.get("invulnerableMelee") and distance <= 1:
                return True
            if distance is not None and d.get("invulnerableRange") and distance > 1:
                return True
        return False

    def mur_de_resistances(self, qui, seuil):
        """À 100 % et plus dans les quatre éléments : fermé, comme un invulnérable."""
        cars = self.cb.combattants.get(qui, {}).get("cars") or {}
        base = self.monstre(qui)["res"] if not all(RESISTANCE[el] in cars for el in (1, 2, 3, 4)) else {}
        tout = cars.get(CAR_RES_TOUT, 0)
        return all(cars.get(RESISTANCE[el], base.get(el, 0)) + tout >= seuil for el in (1, 2, 3, 4))

    def insensible(self, qui):
        n, tour = self.sans_effet.get(qui, (0, 0))
        return n >= P("insensible_coups") and self.cb.tours - tour < P("insensible_tours")

    def masque_ok(self, masque, qui, ami=False):
        cotes = {"a", "g", "A", "M", "L", "H", "I", "J", "m", "l"}
        ici = set(masque) & cotes
        f = self.cb.combattants.get(qui, {})
        if ami:
            if not ({"a"} & ici or ("g" in ici and qui != self.cb.moi())):
                return False
        elif ici and not ({"A"} & ici or ("M" in ici and not f.get("invocation"))
                          or (ici & {"I", "J"} and f.get("invocation")) or (ici & {"L", "H"} and not f.get("monstre"))):
            return False
        modeles = []
        for t in masque:
            sur_moi = t.startswith("*")
            corps = t.lstrip("*")
            if len(corps) < 2 or not corps[1:].isdigit():
                continue
            n, porteur = int(corps[1:]), self.cb.moi() if sur_moi else qui
            if corps[0] == "E" and n not in self.etats_de(porteur):
                return False
            if corps[0] == "e" and n in self.etats_de(porteur):
                return False
            if corps[0] == "R":
                return False
            if corps[0] == "F" and not sur_moi:
                modeles.append(n)
            if corps[0] == "f" and not sur_moi and f.get("modele") == n:
                return False
        return not modeles or f.get("modele") in modeles

    # ─── ce que vaut un coup ─────────────────────────────────────────────────────────

    def dommages_ligne(self, s, ligne, cible, distance):
        moi, el = self.cb.moi(), ligne["element"]
        if el < 0:                  # « meilleur élément »
            el = max((1, 2, 3, 4), key=lambda x: self.car(moi, STAT[x]))
        mult = (100 + max(0, self.car(moi, STAT[el])) + max(0, self.car(moi, CAR_PUISSANCE))) / 100
        plus = self.car(moi, FIXE[el]) + self.car(moi, CAR_FIXES)
        p = min(1.0, max(0.0, (s["cc"] + self.car(moi, CAR_CRITIQUE)) / 100)) if s["cc"] else 0.0
        brut = (1 - p) * (ligne["moyen"] * mult + plus) + p * (ligne["critique"] * mult + plus + self.car(moi, CAR_DCRIT))
        cars = self.cb.combattants.get(cible, {}).get("cars") or {}
        if RESISTANCE[el] in cars:
            res = cars[RESISTANCE[el]] + cars.get(CAR_RES_TOUT, 0)
        else:
            res = self.monstre(cible)["res"].get(el, 0)
        pc = self.car(moi, CAR_PC_SORTS) + self.car(moi, CAR_PC_CAC if distance <= 1 else CAR_PC_DISTANCE)
        return max(0.0, brut * (1 - min(100, res) / 100) * (100 + pc) / 100)

    def coups(self, s, depuis, visee, avec_amis=True):
        """Qui perd combien si ce sort part de « depuis » vers « visee », et ce que le lanceur vole."""
        out, vole = defaultdict(float), 0.0
        for ligne in s["lignes"]:
            candidats = self.au_centre.get(visee, []) if ligne["forme"] == 80 else self.vivants
            for qui, case in candidats:
                if qui == self.cb.moi():
                    case = depuis
                ami = qui in self.amis
                if ami and not avec_amis:
                    continue
                pas = dans_zone(ligne, depuis, visee, case)
                if pas is None or not self.masque_ok(ligne["masque"], qui, ami):
                    continue
                if not ami and self.intouchable(qui, dist(depuis, case)):
                    continue
                d = self.dommages_ligne(s, ligne, qui, dist(depuis, case)) * max(0.0, 1 - ligne["baisse"] * pas)
                d *= self.facteur.get((s["sort"], qui), 1.0)
                out[qui] += d
                if ligne["vol"] and not ami:
                    vole += d / 2
        return out, vole

    def poids_des_cibles(self):
        cb = self.cb
        proteges = [cb.combattants[i]["case"] for i in cb.allies_de_depart
                    if i in cb.combattants and cb.combattants[i]["vivant"]]
        brut, vus = {}, {}
        for e in self.ennemis:
            m, f = self.monstre(e), cb.combattants[e]
            w = (200 + m["menace"]) / (800 + self.vie(e))
            if f.get("invocation") and not m["menace"]:
                w *= P("poids_invocation_sans_menace")
            if proteges and min(dist(f["case"], c) for c in proteges) <= m["pm"] + m["portee"]:
                w *= P("poids_protege")
            brut[e] = w
        # D1b-236 (DV.197) : un ennemi qui invoque passe devant : ses invocations vivantes (Moon et ses totems, les Blops
        # royaux) font l'essentiel des ennemis des défaites notées ; l'abattre arrête le flot.
        vivantes = {}
        for i, f in cb.combattants.items():
            if f.get("invocation") and f.get("vivant") and f.get("invoque_par") is not None:
                vivantes[f["invoque_par"]] = vivantes.get(f["invoque_par"], 0) + 1
        for e in brut:
            n = min(vivantes.get(e, 0), P("invocations_comptees_max"))
            if n:
                brut[e] *= 1 + P("poids_par_invocation") * n
        haut = max(brut.values(), default=1) or 1
        lents = self.sans_progres_de()
        for e, w in brut.items():
            w = 0.4 + 0.6 * w / haut
            f = cb.combattants[e]
            if f.get("modele") and f["modele"] in cb.modeles("priorite"):
                w *= P("poids_priorite")
            if f.get("modele") and f["modele"] in nombres(self.opt("cible_d_abord")):
                w *= P("poids_cible_d_abord")
            if self.insensible(e):
                w *= P("poids_insensible")
            if self.oui("tueur_d_abord") and self.portee_tueur(e) >= 0:
                w *= P("poids_tueur")
            if self.oui("invocations_d_abord") and f.get("invocation"):
                w *= P("poids_invocation_d_abord")
            if e in lents:
                w *= P("poids_sans_progres")
            if e == self.vise:
                w *= P("poids_deja_vise")       # finir celui qu'on a commencé
            vus[e] = w
        return vus

    def valeur(self, s, depuis, cible, visee):
        """La valeur d'un sort visé sur ce monstre : (valeur, dommages sur lui)."""
        touches, vole = self.coups(s, depuis, visee)
        v = 0.0
        for qui, d in touches.items():
            if qui == self.cb.moi():
                v -= d * P("dommages_a_moi")
            elif qui in self.epargnes:
                v -= d * P("dommages_allie")
            elif qui in self.amis:
                v -= d * (P("dommages_allie") if qui in self.cb.allies_de_depart else 0.2)
            else:
                reste = self.vie(qui)
                v += min(d, reste) * self.poids[qui]
                if d >= reste:
                    v += (P("bonus_mort") * self.monstre(qui)["menace"] + 50) * self.poids[qui]
        if vole:
            manque = max(0, (self.cb.bot.vie_max or 0) - self.cb.bot.vie)
            v += min(vole, manque) * P("vol_de_vie")
        w = min(2.0, self.poids.get(cible, 1.0) / max(0.05, P("poids_insensible") if self.insensible(cible) else 1.0))
        sans_retrait = self.controlables | set(P("monstres_sans_retrait"))
        if self.cb.combattants.get(cible, {}).get("modele") in sans_retrait:
            if s["retire_pm"]:
                v *= 0.5        # il devra marcher jusqu'au chef
        elif not self.intouchable(cible) or not s["lignes"]:
            v += (s["retire_pa"] * P("valeur_retrait_pa") + s["retire_pm"] * P("valeur_retrait_pm")) * w
        if s["repousse"] and self.a_distance and dist(depuis, visee) == 1:
            v += P("valeur_repousse")
        v += self.deblocage.valeur(s, depuis, cible, visee, touches.get(cible, 0.0))
        v += self.bonus_deplacement(s, cible)
        return v, touches.get(cible, 0.0)

    # ─── gestes de placement (30/11 nuit) : tous éteints sans leur option ──────────────

    def opt(self, nom):
        """L'option du geste : celle de l'ordre d'abord, sinon (gestes_boss=1) celle des boss présents."""
        v = self.cb.option(nom, "")
        if v != "":
            return v
        role = ROLES.get(self.cb.option("role", "").strip().lower(), {})
        if role.get(nom):
            return role[nom]
        defis = self.options_defis()
        if defis.get(nom):
            self.dire_geste("defi:" + nom, defis[nom])
            return defis[nom]
        boss, meca = self.cb.option("gestes_boss", "0") in OUI, self.meca()
        groupe = self.cb.option("gestes_groupe", "0") in OUI      # 1/12 après-midi : champ « groupe » de gestes-boss.json
        if boss or meca or groupe:
            if self.options_boss is None:
                modeles = [f.get("modele") for f in self.cb.combattants.values() if f.get("modele")]
                if not modeles:
                    return ""
                tables = ([gestes_boss()] if boss else []) + ([gestes_meca()] if meca else [])                     + ([_table_boss("groupe")] if groupe else [])
                self.options_boss = options_des_boss(modeles, *tables)
            v = self.options_boss.get(nom, "")
            if v:
                self.dire_geste(nom, v)
            return v
        return ""

    def dire_geste(self, nom, valeur):
        """1/12 : une ligne de journal « geste X joué » par combat et par geste lu dans gestes-boss.json."""
        dits = self.__dict__.setdefault("_gestes_dits", set())
        if nom in dits:
            return
        dits.add(nom)
        try:
            self.cb.bot.log("[Gestes] geste %s joué (%s)" % (nom, valeur))
        except Exception:
            pass

    def meca(self):
        """gestes_mecanique=1 : les gestes de mécanique de gestes-boss.json (champ « mecanique »)."""
        return self.cb.option("gestes_mecanique", "0") in OUI

    # ─── 12 donjons durs (1/12) : options éteintes par défaut ────────────────────────────

    def oui(self, nom):
        return self.opt(nom) in OUI

    def entier(self, nom):
        v = str(self.opt(nom)).strip()
        return int(v) if v.isdigit() else 0

    def retenir(self):
        """frapper_des=<r> (2/12) : ne frapper personne avant la ronde r (se protéger, s'approcher, attendre), pour une
        vraie victoire d'au moins 3 rondes quand le bot renforcé achèverait trop tôt ; le défi tenu reste tenu."""
        r = self.entier("frapper_des")
        return bool(r) and self.cb.tours < r

    def portee_tueur(self, e):
        """Jusqu'où ce monstre tue d'un coup ce tour-ci (ses PM plus la portée du sort de mort), sinon -1.
        tueurs_indirects=1 : aussi la mort posée par glyphe ou piège (Connaissances.portee_mort_posee)."""
        m = self.monstre(e)
        port = m.get("tue", -1)
        if self.oui("tueurs_indirects"):
            port = max(port, m.get("tue_pose", -1))
        return -1 if port < 0 else m.get("pm", 0) + max(1, port)

    def expo_tueurs(self, c):
        """hors_portee_tueur=1 : le nombre de monstres qui tuent d'un coup et atteignent la case c (0 sans l'option)."""
        if not self.oui("hors_portee_tueur"):
            return 0
        n = 0
        for e in getattr(self, "tous_ennemis", None) or self.ennemis:
            case = self.cb.combattants.get(e, {}).get("case", -1)
            r = self.portee_tueur(e)
            if r >= 0 and case >= 0 and dist(case, c) <= r:
                n += 1
        return n

    def suivre_progres(self):
        """sans_progres=<rondes> : note à chaque tour la vie des ennemis et ce que mes coups leur ont retiré."""
        n = self.entier("sans_progres")
        if not n:
            return
        hist = self.__dict__.setdefault("_progres", {})
        hist[self.cb.tours] = {e: (self.vie(e), self.cb.degats_sur.get(e, 0)) for e in self.tous_ennemis}
        for t in [t for t in hist if t < self.cb.tours - 2 * n]:
            del hist[t]

    def _progres_entre(self, rondes):
        hist = self.__dict__.get("_progres", {})
        return hist.get(self.cb.tours - rondes), hist.get(self.cb.tours)

    def sans_progres_de(self):
        """Les ennemis que j'ai frappés depuis <n> rondes sans que leur vie baisse (soins, résurrection, bouclier, le
        7897 du donjon 158 qui encaisse 431 000 sans tomber) : à laisser pour une autre cible."""
        n = self.entier("sans_progres")
        avant, maint = self._progres_entre(n) if n else (None, None)
        if not avant or not maint:
            return set()
        return {e for e, (v, d) in maint.items() if e in avant and d > avant[e][1] and v >= avant[e][0]}

    def bloque(self):
        """sans_progres=<n> : aucun ennemi n'a perdu de vie en 2n rondes (combats annulés à 10 min des donjons 31, 139,
        158) : on écourte ses tours pour que les rondes qui changent le combat (phases, ronde 10) arrivent plus tôt."""
        n = self.entier("sans_progres")
        avant, maint = self._progres_entre(2 * n) if n else (None, None)
        if not avant or not maint:
            return False
        communs = set(avant) & set(maint)
        return bool(communs) and len(maint) >= len(avant) and \
            sum(maint[e][0] for e in communs) >= sum(avant[e][0] for e in communs)

    def ronde_dangereuse(self):
        """proteger_ronde=<r>,… : la ronde annoncée dangereuse, et celle d'avant."""
        rondes = nombres(self.opt("proteger_ronde"))
        return bool(rondes) and (self.cb.tours in rondes or self.cb.tours + 1 in rondes)

    async def se_proteger(self, pa, lances, vus=None):
        """proteger_ronde= : boucliers et renforts sur soi avant la ronde dangereuse, puis soin dès qu'il manque de la vie."""
        if not self.ronde_dangereuse():
            return False
        cb = self.cb
        ici, moi = cb.ma_case(), cb.moi()
        for s in sorted(self.sorts, key=lambda x: -(x.get("bouclier", 0) * 10 + x["renfort"])):
            if not (s.get("bouclier") or s["renfort"]) or s["lignes"] or s["case_libre"] or lances.get(s["sort"]) \
                    or not self.disponible(s, lances, pa) or not self.vise_ok(s, ici, ici):
                continue
            if await self.lancer(s, moi, ici, lances, quoi="protection"):
                return True
        if cb.bot.vie_max and cb.bot.vie < cb.bot.vie_max:
            for s in sorted(self.sorts, key=lambda x: -x["soin"]):
                if s["soin"] and not s["lignes"] and self.disponible(s, lances, pa) and self.vise_ok(s, ici, ici) \
                        and await self.lancer(s, moi, ici, lances, quoi="soin"):
                    cb.soins += 1
                    return True
        return False

    def modele_de(self, qui):
        return self.cb.combattants.get(qui, {}).get("modele")

    def mode_voulu(self, cible):
        """'cac', 'loin', 'ligne' ou '' : selon_etat= (l'état qu'il porte) puis alterner= (l'inverse du dernier coup)."""
        m = self.modele_de(cible)
        if m is None:
            return ""
        regles = paires(self.opt("selon_etat")).get(m)
        if regles:
            etats = set(self.etats_de(cible) or ())
            for r in regles:
                etat, _, quoi = r.partition(":")
                if etat.strip().isdigit() and int(etat) in etats and quoi.strip():
                    return quoi.strip()
        regles = paires(self.opt("selon_mon_etat")).get(m)
        if regles:
            miens = set(self.etats_de(self.cb.moi()) or ())
            for r in regles:
                etat, _, quoi = r.partition(":")
                if etat.strip().isdigit() and int(etat) in miens and quoi.strip():
                    return quoi.strip()
        if m in nombres(self.opt("alterner")) and cible in self.dernier_mode:
            return "loin" if self.dernier_mode[cible] == "cac" else "cac"
        return ""

    def placement_ok(self, depuis, vers, cible):
        """en_ligne=, hors_ligne=, selon_etat=, alterner= : d'où ce monstre se frappe."""
        m = self.modele_de(cible)
        if m is None:
            return True
        d = dist(depuis, vers)
        if m in nombres(self.opt("en_ligne")) and not aligne(depuis, vers):
            return False
        if m in nombres(self.opt("hors_ligne")) and aligne(depuis, vers):
            return False
        voulu = self.mode_voulu(cible)
        if (voulu == "cac" and d > 1) or (voulu == "loin" and d <= 1) or (voulu == "ligne" and not aligne(depuis, vers)):
            return False
        if self.meca():
            for quoi in paires(self.opt("distance")).get(m, ()):
                if (quoi == "cac" and d > 1) or (quoi == "loin" and d <= 1):
                    return False
        return True

    def elements_du_sort(self, s):
        return {l["element"] for l in s.get("lignes", ()) if l.get("element", -1) >= 0}

    def element_ok(self, s, cible):
        """element=<m>:feu/air ; un_element=<m> : seulement ces éléments (un sort sans dommage passe)."""
        if self.oui("un_element_tous") and self.elements_du_sort(s):
            tenu = getattr(self, "element_combat", None)
            if (tenu is None and len(self.elements_du_sort(s)) != 1) or (tenu is not None and self.elements_du_sort(s) != {tenu}):
                return False
        m = self.modele_de(cible)
        if m is None:
            return True
        els = self.elements_du_sort(s)
        if not els:
            return True
        permis = set()
        for r in paires(self.opt("element")).get(m, ()):
            permis |= elements_de(r)
        if permis and not els <= permis:
            return False
        if not self.element_meca_ok(els, cible, m):
            return False
        if m in nombres(self.opt("un_element")) and cible in self.element_tenu:
            return els == {self.element_tenu[cible]}
        if m in nombres(self.opt("un_element")):
            return len(els) == 1        # jamais un sort à plusieurs éléments
        return True

    def bonus_deplacement(self, s, cible):
        """pousser=<m> / attirer=<m> : un sort qui le pousse / l'attire vaut plus."""
        m = self.modele_de(cible)
        if m is None:
            return 0.0
        v = 0.0
        if (s.get("repousse") or s.get("pousse")) and m in nombres(self.opt("pousser")):
            v += P("valeur_pousser")
        if s.get("attire") and m in nombres(self.opt("attirer")):
            v += P("valeur_attirer")
        return v

    def cases_glyphe_voulues(self):
        """finir_glyphe=1 : les cases de tous les glyphes ; finir_glyphe=<sorts> : de ces glyphes-là."""
        voulu = self.opt("finir_glyphe")
        if voulu in ("", "0", "non", "false"):
            return set()
        sorts = nombres(voulu) if voulu not in ("1", "oui", "true") else None
        out = set()
        for g in (getattr(self.cb, "glyphes", None) or {}).values():
            if sorts is None or g.get("sort") in sorts or g.get("declenche") in sorts:
                out |= set(g.get("cases") or ())
        return out

    # ─── gestes de mécanique (30/11 nuit) : tous éteints sans leur option ──────────────

    def cases_de(self, modele):
        return [f["case"] for f in self.cb.combattants.values()
                if f.get("modele") == modele and f.get("vivant") and f.get("case", -1) >= 0]

    def elements_des_morts(self, boss):
        """element_des_morts=<boss>:<m>=<élément> : les éléments des <m> déjà morts."""
        morts = {f.get("modele") for f in self.cb.combattants.values() if f.get("modele") and not f.get("vivant")}
        out = set()
        for r in paires(self.opt("element_des_morts")).get(boss, ()):
            m, _, el = r.partition("=")
            if m.strip().isdigit() and int(m) in morts:
                out |= elements_de(el)
        return out

    def element_meca_ok(self, els, cible, m):
        """element_selon_etat=, element_tour=, element_des_morts= (els : les éléments du sort, non vide)."""
        regles = paires(self.opt("element_selon_etat")).get(m)
        if regles:
            etats = set(self.etats_de(cible) or ())
            for r in regles:
                etat, _, el = r.partition(":")
                if etat.strip().isdigit() and int(etat) in etats and elements_de(el):
                    if not els <= elements_de(el):
                        return False
                    break
        for r in paires(self.opt("element_tour")).get(m, ()):
            suite = [elements_de(x) for x in r.split(">") if elements_de(x)]
            if suite and not els <= suite[(max(1, self.cb.tours) - 1) % len(suite)]:
                return False
        if m in paires(self.opt("element_des_morts")):
            permis = self.elements_des_morts(m)
            if permis and not els <= permis:
                return False
        return True

    def cible_permise(self, e):
        """en_dernier=, pas_si_etat=, attendre_etat=, element_des_morts= : le viser ou non (jamais= : dans relever)."""
        if self.oui("pas_les_invocations") and self.cb.combattants.get(e, {}).get("invocation"):
            return False        # défi Protección : aucune invocation ennemie tuée
        m = self.modele_de(e)
        if m is None:
            return True
        etats = set(self.etats_de(e) or ())
        sauf = paires(self.opt("pas_si_etat"))
        if any(r.strip().isdigit() and int(r) in etats for r in sauf.get(m, []) + sauf.get(0, [])):
            return False
        attendus = paires(self.opt("attendre_etat")).get(m)
        if attendus and not any(r.strip().isdigit() and int(r) in etats for r in attendus):
            return False
        autres = [x for x in self.ennemis if x != e]
        derniers = nombres(self.opt("en_dernier"))
        if m in derniers and any(self.modele_de(x) not in derniers for x in autres):
            return False
        if m in paires(self.opt("element_des_morts")) and not self.elements_des_morts(m) and autres:
            return False
        return True

    def sans_pousser(self, s, cible):
        """sans_pousser=<m> (0 : tous) : ni poussée ni attirance sur lui."""
        if not (s.get("repousse") or s.get("pousse") or s.get("attire")):
            return False
        liste = nombres(self.opt("sans_pousser"))
        return bool(liste) and (0 in liste or self.modele_de(cible) in liste)

    def fin_penalite(self, c, loin_seul=False):
        """loin_de=, fin_contact=, fin_hors_vue= : combien de ces vœux de fin de tour la case c ne tient pas."""
        n, t = 0, self.cb.tours
        for m, regles in paires(self.opt("loin_de")).items():
            cases = self.cases_de(m)
            for r in regles:
                bouts = [int(x) for x in r.split(":") if x.strip().isdigit()]
                if not bouts:
                    continue
                if len(bouts) >= 3:
                    t0, periode = bouts[1], max(1, bouts[2])
                    if t < t0 - 1 or (t - t0) % periode not in (0, periode - 1):
                        continue
                if any(dist(c, x) < bouts[0] for x in cases):
                    n += 1
        n += self.fin_defi(c, loin_seul=loin_seul)       # fin_tour= (défis, 1/12 nuit)
        if loin_seul:
            return n
        for m in nombres(self.opt("fin_contact")):
            cases = self.cases_de(m)
            if cases and min(dist(c, x) for x in cases) > 1:
                n += 1
        for m in nombres(self.opt("fin_hors_vue")):
            if any(self.vue(x, c) for x in self.cases_de(m)):
                n += 1
        if self.oui("tank"):            # role=tank (1/12 après-midi) : finir collé au plus menaçant
            gros = self.le_plus_menacant()
            if gros is not None and dist(c, self.cb.combattants[gros]["case"]) > 1:
                n += 1
        return n

    # ─── bot en groupe (1/12 après-midi) : options éteintes par défaut ─────────────────

    def le_plus_menacant(self):
        """L'ennemi vivant le plus menaçant (le boss, d'ordinaire) : celui que le tank garde collé."""
        ennemis = [e for e in getattr(self, "tous_ennemis", []) if e in self.cb.combattants]
        if not ennemis:
            return None
        return max(ennemis, key=lambda e: (self.monstre(e).get("menace", 0), self.vie(e)))

    def blesses(self, seuil):
        """Les alliés (pas moi) à qui il manque plus que (1 - seuil) de leur vie, les joueurs avant les invocations,
        le plus touché d'abord : [(qui, case)]."""
        cb, out = self.cb, []
        for i in getattr(self, "amis", set()):
            f = cb.combattants.get(i) or {}
            if i == cb.moi() or not f.get("vivant") or f.get("case", -1) < 0 or not f.get("vie_max"):
                continue
            manque = f.get("perdu", 0) / f["vie_max"]
            if manque > 1 - seuil:
                out.append((manque + (0 if f.get("monstre") else 1), i, f["case"]))
        return [(i, c) for _, i, c in sorted(out, reverse=True)]

    async def soigner_allies(self, pa, lances, vus):
        """role=soin / soin_allies=1 : soigner l'allié le plus touché (sous soin_allies_sous de sa vie), d'ici ou après
        quelques pas ; proteger_allies=1 : sinon un bouclier sur lui la ronde dangereuse (proteger_ronde=)."""
        if not self.oui("soin_allies"):
            return False
        cb = self.cb
        v = str(self.opt("soin_allies_sous") or "").strip()
        seuil = float(v) if v.replace(".", "", 1).isdigit() else P("soin_allies_sous")
        ici = cb.ma_case()
        soins = [s for s in sorted(self.sorts, key=lambda x: -x["soin"]) if s["soin"] and not s["lignes"]
                 and self.disponible(s, lances, pa)]
        boucliers = [s for s in self.sorts if s.get("bouclier") and not s["lignes"] and self.disponible(s, lances, pa)] \
            if self.oui("proteger_allies") and self.ronde_dangereuse() else []
        for qui, case in self.blesses(seuil):
            for liste, quoi in ((soins, "soin"), (boucliers, "protection")):
                for s in liste:
                    if self.vise_ok(s, ici, case):
                        if await self.lancer(s, qui, case, lances, quoi=quoi + " d'un allié"):
                            cb.soins += quoi == "soin"
                            return True
                    elif vus and not self.immobile():
                        d_ou = [c for c in vus if c != ici and self.vise_ok(s, c, case)]
                        if d_ou:
                            but = min(d_ou, key=lambda c: (self.expo_tueurs(c), len(cb.chemin_vers(vus, c))))
                            if await self.marcher(cb.chemin_vers(vus, but)):
                                return await self.lancer(s, qui, case, lances, quoi=quoi + " d'un allié")
        return False

    async def proteger_tank(self, pa, lances, vus=None):
        """role=tank / proteger_toujours=1 : collé à un ennemi, un bouclier sur soi dès le début du tour."""
        if not self.oui("proteger_toujours"):
            return False
        cb = self.cb
        ici, moi = cb.ma_case(), cb.moi()
        if not any(dist(ici, cb.combattants[e]["case"]) <= 1 for e in self.tous_ennemis):
            return False
        for s in sorted(self.sorts, key=lambda x: -(x.get("bouclier", 0) * 10 + x["renfort"])):
            if not s.get("bouclier") or s["lignes"] or s["case_libre"] or lances.get(s["sort"]) \
                    or not self.disponible(s, lances, pa) or not self.vise_ok(s, ici, ici):
                continue
            if await self.lancer(s, moi, ici, lances, quoi="protection du tank"):
                return True
        return False

    async def s_allonger(self, pa, lances):
        """allonge=1 : rien à frapper d'aucune case atteignable : un sort sur soi qui donne de la portée ou des PM
        (Noximilien, Percimol : boss hors de portée), une fois par sort et par tour."""
        if not self.oui("allonge"):
            return False
        ici, moi = self.cb.ma_case(), self.cb.moi()
        for s in sorted(self.sorts, key=lambda x: -x.get("allonge", 0)):
            if not s.get("allonge") or s["lignes"] or lances.get(s["sort"]) or not self.disponible(s, lances, pa) \
                    or not self.vise_ok(s, ici, ici):
                continue
            if await self.lancer(s, moi, ici, lances, quoi="allonge"):
                return True
        return False

    def cibles_a_rapprocher(self):
        """rapprocher=<m>,… : ces monstres ; rapprocher=1 : le plus menaçant."""
        voulu = str(self.opt("rapprocher") or "").strip()
        if not voulu or voulu == "0":
            return []
        modeles = set() if voulu in OUI else nombres(voulu)
        cibles = [e for e in self.tous_ennemis if modeles and self.modele_de(e) in modeles]
        if not cibles:
            gros = self.le_plus_menacant()
            cibles = [gros] if gros is not None else []
        return cibles

    async def se_rapprocher(self, pa, lances):
        """rapprocher=<m>,…|1 : rien à frapper : un bond (téléportation sur une case libre) au plus près de ce monstre,
        là où la marche seule n'y arrive pas (Noximilien : 16-20 cases)."""
        cb = self.cb
        cibles = self.cibles_a_rapprocher()
        if not cibles or self.immobile():
            return False
        ici = cb.ma_case()
        cases = [cb.combattants[e]["case"] for e in cibles]
        avant = min(dist(ici, c) for c in cases)
        libres = set(cb.pisables()) - {c for _, c in self.vivants} - cb.cases_dangereuses()
        for s in self.sorts:
            if not (s.get("bond") and s["case_libre"] and not s["lignes"] and self.disponible(s, lances, pa)):
                continue
            ou = [c for c in libres if self.vise_ok(s, ici, c) and self.expo_tueurs(c) <= self.expo_tueurs(ici)]
            if ou and self.contact_voulu():
                # 2/12 (Audaz) : la case d'où la marche mène le plus vite au contact (arènes à trous : la plus proche à
                # vol d'oiseau laissait le boss hors d'atteinte des PM)
                marche = pas_jusqu_au_contact(libres, cases)
                but = min(ou, key=lambda c: (marche.get(c, 99), min(dist(c, x) for x in cases)))
                if marche.get(but, 99) >= 99 and await self.marcher_puis_bondir(s, pa, lances, marche):
                    return True
                if marche.get(but, 99) < marche.get(ici, 99) or min(dist(but, x) for x in cases) < avant:
                    return await self.lancer(s, 0, but, lances, quoi="rapprocher")
            elif ou:
                but = min(ou, key=lambda c: min(dist(c, x) for x in cases))
                if min(dist(but, x) for x in cases) < avant:
                    return await self.lancer(s, 0, but, lances, quoi="rapprocher")
        return False

    async def marcher_puis_bondir(self, s, pa, lances, marche):
        """2/12 (Audaz, gardien 5688) : le boss est sur une autre île de l'arène, aucune case d'arrivée du bond ne mène au
        contact à pied : marcher d'abord (le moins possible) jusqu'à une case d'où le bond tombe collé au boss."""
        cb = self.cb
        fiche = cb.combattants.get(cb.moi(), {})
        vus, _ = self.pas_possibles(pa, self.pm_permis(fiche.get("pm", 0)))
        colles = [c for c, n in marche.items() if n == 0]
        ici = cb.ma_case()
        for w in sorted(vus, key=lambda c: len(cb.chemin_vers(vus, c))):
            k = next((k for k in colles if self.vise_ok(s, w, k)), None)
            if k is None:
                continue
            if w != ici and not await self.marcher(cb.chemin_vers(vus, w)):
                return False
            return await self.lancer(s, 0, k, lances, quoi="rapprocher")
        return False

    def retenir_coup(self, s, cible, distance, porte=True):
        """Après un sort lancé : le mode (alterner=) et l'élément (un_element=) du coup qui a porté."""
        if not porte:
            return
        els_combat = self.elements_du_sort(s)
        self.elements_donnes = getattr(self, "elements_donnes", {})
        self.elements_donnes.setdefault(cible, set()).update(els_combat)
        if self.oui("un_element_tous") and len(els_combat) == 1 and getattr(self, "element_combat", None) is None:
            self.element_combat = next(iter(els_combat))     # défi Elemental : cet élément jusqu'à la fin
        m = self.modele_de(cible)
        if m is None:
            return
        if m in nombres(self.opt("alterner")):
            self.dernier_mode[cible] = "cac" if distance <= 1 else "loin"
        els = self.elements_du_sort(s)
        if m in nombres(self.opt("un_element")) and len(els) == 1:
            self.element_tenu.setdefault(cible, next(iter(els)))

    # ─── défis tenus (nuit du 1/12, D1b-275) : éteints sans tenir= ni leur option ──────

    def options_defis(self):
        """tenir=<id>,… : les options tirées des conditions de ces défis (catalogue du client), lues une fois."""
        if getattr(self, "_defis", None) is None:
            ids = [int(x) for x in re.split(r"[,;]", self.cb.option("tenir", "")) if x.strip().isdigit()]
            table = getattr(self, "table_retos", None)
            if ids and table is None:
                atelier = getattr(getattr(self.cb, "bot", None), "atelier", None)
                table = retos(atelier) if atelier is not None else {}
            self._defis = options_des_defis(ids, table or {}) if ids else {}
            if ids:
                try:
                    self.cb.bot.log("[Défis tenus] %s : %s" % (",".join(map(str, ids)), self._defis))
                except Exception:
                    pass
        return self._defis

    def immobile(self):
        """immobile=1 (ordre) ou pas_tour=0 (Estatua) : ni marche ni bond."""
        return self.cb.option("immobile") in OUI or self.opt("pas_tour") == "0"

    def fins_de_tour(self):
        regles = [x.strip() for x in self.opt("fin_tour").split(",") if x.strip()]
        if self.oui("barbare") and "contact_ennemi" not in regles and self.achevable_bientot():
            regles.append("contact_ennemi")     # Bárbaro : le coup qui achève part du contact : y rester quand il faiblit
        return regles

    def achevable_bientot(self):
        """barbare=1 : un monstre (pas une invocation) sous barbare_sous (0,3) de sa vie : il faut l'achever au contact."""
        for e in getattr(self, "ennemis", ()) or ():
            f = self.cb.combattants.get(e, {})
            if f.get("invocation"):
                continue
            maxi = f.get("vie_max") or self.monstre(e).get("vie", 0)
            if maxi and self.vie(e) <= maxi * float(P("barbare_sous")):
                return True
        return False

    def pas_faits(self):
        return getattr(self, "_pas", {}).get(self.cb.tours, 0)

    def pm_permis(self, pm):
        """Les PM qu'on peut encore marcher ce tour : pas_tour=1 (Zombi) n'en laisse qu'un par tour."""
        if self.immobile():
            return 0
        if self.opt("pas_tour") == "1":
            return max(0, min(pm, 1 - self.pas_faits()))
        return max(0, pm)

    async def marcher(self, chemin):
        """La marche du joueur, comptée pour pas_tour= (le serveur juge les PM marchés, pas les bonds)."""
        cb = self.cb
        if len(chemin) < 2:
            return True
        if self.immobile():
            return False
        if self.opt("pas_tour") == "1":
            reste = 1 - self.pas_faits()
            if reste <= 0:
                return False
            chemin = chemin[:reste + 1]
        ok = await cb.marcher(chemin)
        ici = cb.ma_case()
        n = chemin.index(ici) if ici in chemin else (len(chemin) - 1 if ok else 0)
        self._pas = getattr(self, "_pas", {})
        self._pas[cb.tours] = self.pas_faits() + n
        return ok

    def fin_defi(self, c, loin_seul=False):
        """fin_tour= : combien de règles de fin de tour (Audaz, Prudente, Pegajoso, Anacoreta) la case c ne tient pas.
        Le serveur compte tout combattant vivant au contact (invocations comprises), sauf l'Anacoreta : les joueurs."""
        regles = self.fins_de_tour()
        if not regles:
            return 0
        cb, moi = self.cb, self.cb.moi()

        def cases(ids):
            return [cb.combattants[i]["case"] for i in ids if i in cb.combattants
                    and cb.combattants[i].get("vivant", True) and cb.combattants[i].get("case", -1) >= 0]
        amis = [i for i in getattr(self, "amis", ()) if i != moi]
        ennemis = cases(getattr(self, "tous_ennemis", ()))
        colle = lambda liste: any(dist(c, x) == 1 for x in liste)
        n = 0
        for r in regles:
            if r == "loin_ennemi" and colle(ennemis):
                n += 1
            elif r == "loin_joueur" and colle(cases([i for i in amis if not cb.combattants.get(i, {}).get("monstre")
                                                       and not cb.combattants.get(i, {}).get("invocation")])):
                n += 1
            elif loin_seul:
                continue
            elif r == "contact_ennemi" and not colle(ennemis):
                n += 1
            elif r == "contact_allie" and not colle(cases(amis)):
                n += 1
        return n

    def contact_voulu(self):
        return any(r.startswith("contact_") for r in self.fins_de_tour())

    def approche_contact(self, vus):
        """2/12 (Audaz) : la case à portée de pas d'où il reste le moins de marche jusqu'au contact d'un ennemi."""
        cb = self.cb
        libres = set(cb.pisables()) - {c for _, c in self.vivants} - cb.cases_dangereuses()
        cases = [cb.combattants[e]["case"] for e in self.tous_ennemis if e in cb.combattants]
        marche = pas_jusqu_au_contact(libres | {cb.ma_case()}, cases)
        return min(vus, key=lambda c: (marche.get(c, 99), min((dist(c, x) for x in cases), default=99)), default=None)

    def degats_tour(self, options, lances, pa):
        """Les dommages qu'on peut faire ce tour avec ces options (même ordre et mêmes limites que plan)."""
        total, par_sort, par_cible = 0.0, defaultdict(int), defaultdict(int)
        versatile = self.oui("versatile")
        for _, d, s, e, _ in options:
            fois_sort = s["par_tour"] - lances.get(s["sort"], 0)
            if s.get("intervalle") or versatile:
                fois_sort = min(fois_sort, 1)
            fois_cible = s["par_cible"] - lances.get((s["sort"], e), 0)
            while pa >= s["pa"] and par_sort[s["sort"]] < fois_sort and par_cible[(s["sort"], e)] < fois_cible:
                total += d
                pa -= s["pa"]
                par_sort[s["sort"]] += 1
                par_cible[(s["sort"], e)] += 1
                if not s["pa"]:
                    break
        return total

    def blitz(self, options, lances, pa):
        """blitzkrieg=1 : un ennemi ne se frappe que si on l'achève avant son tour (ou qu'on l'a déjà entamé ce tour)."""
        if not options or not self.oui("blitzkrieg"):
            return options
        t, par = self.cb.tours, defaultdict(list)
        for o in options:
            par[o[3]].append(o)
        garde = []
        for e, liste in par.items():
            if getattr(self, "entames", {}).get(e) == t or \
                    self.degats_tour(liste, lances, pa) >= self.vie(e) * float(P("blitz_marge")):
                garde += liste
        garde.sort(key=lambda o: (-o[0] / max(1, o[2]["pa"]), -o[0]))
        return garde

    def coup_barbare_refuse(self, depuis, case, cible, d):
        """barbare=1 (Bárbaro) : un coup qui peut achever un monstre (pas une invocation) ne part que du contact."""
        if not self.oui("barbare") or dist(depuis, case) <= 1:
            return False
        if self.cb.combattants.get(cible, {}).get("invocation"):
            return False
        return d * float(P("barbare_marge")) >= self.vie(cible)

    def sort_permis_par_defi(self, s):
        """mains_propres=1 : seuls les sorts sans dommage direct (poisons TB/TE) ; barbare=1 : pas de poison qui achève."""
        lignes = s.get("lignes") or ()
        if self.oui("mains_propres") and any(l.get("direct", True) for l in lignes):
            return False
        if self.oui("barbare") and any(not l.get("direct", True) for l in lignes):
            return False
        if s.get("repousse") and self.contact_voulu():
            return False        # 2/12 (Audaz, Pegajoso) : repousser l'ennemi casse le contact voulu en fin de tour
        return True

    # ─── ce qui peut partir ──────────────────────────────────────────────────────────

    def disponible(self, s, lances, pa):
        if not s or s["pa"] > pa or s["sort"] in getattr(self.cb, "sans_sorts", ()):
            return False
        if self.oui("versatile") and lances.get(s["sort"], 0) >= 1:
            return False        # défi Versátil : chaque sort une seule fois par tour
        seuls = self.cb.modeles("sorts")
        if seuls and s["sort"] not in seuls:
            return False
        t = self.cb.tours
        if self.recharges.get(s["sort"], 0) > t or self.refus_du_tour[(t, s["sort"])] >= 2:
            return False
        if s["attente"] and t <= s["attente"]:
            return False
        return lances.get(s["sort"], 0) < s["par_tour"]

    def portee(self, s):
        if s["pmax"] <= 0 or not s["modifiable"]:
            return s["pmax"]
        return s["pmax"] + self.cb.combattants.get(self.cb.moi(), {}).get("portee", 0)

    def vise_ok(self, s, depuis, vers, cible=None):
        d = dist(depuis, vers)
        if d < s["pmin"]:
            return False
        if (s["pmax"] > 0 or s["pmin"] == 0) and d > self.portee(s):
            return False
        if cible is not None:
            voulu = self.cb.distance_voulue(cible)
            if (voulu == "cac" and d > 1) or (voulu == "loin" and d <= 1):
                return False
            if not self.placement_ok(depuis, vers, cible):
                return False
        if s["ligne"] and d:
            (ax, ay), (bx, by) = xy(depuis), xy(vers)
            if ax != bx and ay != by:
                return False
        if s["vue"] and d > 1 and not self.vue(depuis, vers):
            return False
        return (self.cb.tours, s["sort"], depuis, vers) not in self.refus_places

    def options(self, depuis, lances, pa):
        out = []
        for s in self.attaques:
            if not self.disponible(s, lances, pa):
                continue
            for e in self.cibles:
                case = self.cb.combattants[e]["case"]
                if not self.element_ok(s, e) or not self.cible_permise(e) or self.sans_pousser(s, e):
                    continue
                if lances.get((s["sort"], e), 0) >= s["par_cible"] or not self.vise_ok(s, depuis, case, e):
                    continue
                cle = (s["sort"], e, depuis if s["selon_depart"] or (s["pousse"] and self.poussee_compte)
                       else dist(depuis, case) <= 1)
                if cle not in self.memo:
                    self.memo[cle] = self.valeur(s, depuis, e, case)
                v, d = self.memo[cle]
                if v <= 0 and self.intouchable(e) and self.modele_de(e) in nombres(self.opt("frapper_invulnerables")):
                    # frapper_invulnerables=<m> : le frapper quand même, un élément pas encore donné d'abord (ses sorts se
                    # déclenchent sur le coup reçu de chaque élément : DE, DA, DF, DW)
                    neufs = self.elements_du_sort(s) - getattr(self, "elements_donnes", {}).get(e, set())
                    v, d = float(P("valeur_invulnerable")) * (2 if neufs else 1), 0.0
                if v > 0 and not self.coup_barbare_refuse(depuis, case, e, d):
                    out.append((v, d, s, e, case))
        out.sort(key=lambda o: (-o[0] / max(1, o[2]["pa"]), -o[0]))
        return out

    def plan(self, options, lances, pa):
        """Le tour qu'on jouerait d'ici : le meilleur rendement d'abord, dans les limites, sans frapper un mort."""
        total, premier, par_sort, par_cible, restes = 0.0, None, defaultdict(int), defaultdict(int), {}
        for o in options:
            v, d, s, e, _ = o
            sort = s["sort"]
            fois_sort = s["par_tour"] - lances.get(sort, 0)
            fois_cible = s["par_cible"] - lances.get((sort, e), 0)
            if s["intervalle"] or self.oui("versatile"):
                fois_sort = min(fois_sort, 1)
            reste = restes.setdefault(e, self.vie(e))
            while pa >= s["pa"] and par_sort[sort] < fois_sort and par_cible[(sort, e)] < fois_cible and reste > 0:
                part = min(1.0, (reste + 1) / d) if d else 1.0
                total += v * part
                pa -= s["pa"]
                par_sort[sort] += 1
                par_cible[(sort, e)] += 1
                reste -= d
                premier = premier or o
                if not s["pa"]:
                    break
            restes[e] = reste
        return total, premier

    def relever(self):
        cb = self.cb
        moi = cb.moi()
        mien = cb.equipe_de(moi)
        self.obstacles = cb.obstacles()
        self.vivants = [(i, f["case"]) for i, f in cb.combattants.items() if f.get("vivant") and f.get("case", -1) >= 0]
        self.au_centre = defaultdict(list)
        for i, c in self.vivants:
            self.au_centre[c].append((i, c))
        self.amis = {i for i, _ in self.vivants if i == moi or cb.equipe_de(i) == mien}
        sous_controle = set(P("etats_sous_controle"))
        # D1b-236 : option epargner=<modèles> (le geste « épargner » du banc des monstres) : ces monstres-là ne se frappent
        # pas (la Fantomalamère : son invocation 2950 tue le joueur qui la frappe).
        a_laisser = cb.modeles("epargner") | nombres(self.opt("jamais"))
        menes = {i for i, _ in self.vivants if i in self.a_epargner or self.etats_de(i) & sous_controle
                 or cb.combattants.get(i, {}).get("modele") in a_laisser}
        autres = [i for i, _ in self.vivants if i not in self.amis and i not in menes]
        self.epargnes = menes if autres else set()
        a_frapper = nombres(self.opt("frapper_invulnerables"))      # nuit du 1/12 : Chronomorphes de l'Aurore Pourpre
        self.ennemis = [i for i, _ in self.vivants
                        if i not in self.amis and i not in self.epargnes
                        and (not self.intouchable(i) or cb.combattants.get(i, {}).get("modele") in a_frapper)]
        self.tous_ennemis = [i for i, _ in self.vivants if i not in self.amis]
        self.sol = set(cb.pisables())
        self.deblocage.regarder()
        self.poussee_compte = bool(self.deblocage.a_ouvrir or self.deblocage.pieges)
        self.cibles = self.ennemis + [i for i in self.deblocage.cibles_en_plus() if i not in self.ennemis]
        self.poids = self.poids_des_cibles()
        self.sorts, self.attaques = [], []
        for n, g in cb.barre:
            s = self.su.sort(n, g) if n else None
            if not s:
                continue
            self.sorts.append(s)
            utile = s["lignes"] or s["retire_pa"] or s["retire_pm"] or (self.poussee_compte and s["deplace_cible"])
            if not (s["case_libre"] or s["deplace"]) and utile and self.sort_permis_par_defi(s):
                s["selon_depart"] = any(l["forme"] != 80 for l in s["lignes"])
                self.attaques.append(s)
        portees = [self.portee(s) for s in self.attaques if s["lignes"]]
        self.portee_max = max(portees, default=1)
        self.a_distance = self.portee_max >= int(R("combat.portee_distance", 4))
        self.memo = {}

    # ─── les gestes ──────────────────────────────────────────────────────────────────

    async def lancer(self, s, cible, case, lances, quoi="", attendu=None):
        cb = self.cb
        avant = dict(cb.degats_sur)
        depuis = cb.ma_case()
        if not await cb.lancer(s, cible, case, quoi=quoi):
            self.refus_places.add((cb.tours, s["sort"], depuis, case))
            self.refus_du_tour[(cb.tours, s["sort"])] += 1
            cb.sorts_refuses[s["sort"]] = cb.tours
            return False
        lances[s["sort"]] = lances.get(s["sort"], 0) + 1
        if cible:
            lances[(s["sort"], cible)] = lances.get((s["sort"], cible), 0) + 1
            if cible not in getattr(self, "amis", ()):
                self.entames = getattr(self, "entames", {})
                self.entames[cible] = cb.tours          # blitzkrieg=1 : entamé ce tour, à achever
            vu_ici = cb.degats_sur.get(cible, 0) - avant.get(cible, 0)
            self.retenir_coup(s, cible, dist(depuis, case), porte=vu_ici > 0 or not attendu)
        if s["intervalle"]:
            self.recharges[s["sort"]] = cb.tours + s["intervalle"]
        if attendu and attendu > 0:
            vu = cb.degats_sur.get(cible, 0) - avant.get(cible, 0)
            mort = not cb.combattants.get(cible, {}).get("vivant", True)
            if not mort:
                cle = (s["sort"], cible)
                f = self.facteur.get(cle, 1.0)
                cible_f = max(0.05, min(2.0, f * vu / attendu))
                self.facteur[cle] = f + (cible_f - f) * P("apprentissage")
                n = self.sans_effet.get(cible, (0, 0))[0]
                if vu < attendu * P("insensible_sous"):
                    self.sans_effet[cible] = (n + 1, cb.tours)
                    if n + 1 == P("insensible_coups"):
                        cb.note(T("tactique.insensible", "{c} ne perd presque rien à nos coups ({v} pour {a} attendus) : "
                                  "autre cible", c=cible, v=vu, a=round(attendu)))
                else:
                    self.sans_effet.pop(cible, None)
        return True

    async def se_renforcer(self, pa, lances, vus):
        """Un renfort sur soi s'il augmente le tour plus que ce que ses PA auraient frappé."""
        if not self.ennemis:
            return False
        ici, moi = self.cb.ma_case(), self.cb.moi()
        if not any(self.vise_ok(s, c, self.cb.combattants[e]["case"], e)
                   for s in self.attaques if s["lignes"] and s["pa"] < pa for c in vus for e in self.ennemis):
            return False
        base = 100 + max(self.car(moi, STAT[el]) for el in STAT) + self.car(moi, CAR_PUISSANCE)
        choix, meilleur = None, P("renfort_gain_min")
        for s in self.sorts:
            if not s["renfort"] or s["lignes"] or s["case_libre"] or lances.get(s["sort"]) \
                    or not self.disponible(s, lances, pa) or not self.vise_ok(s, ici, ici):
                continue
            gain = (1 + s["renfort"] / base) * (pa - s["pa"]) / max(1, pa) - 1
            if gain > meilleur:
                choix, meilleur = s, gain
        return bool(choix) and await self.lancer(choix, moi, ici, lances, quoi="renfort")

    async def se_soigner(self, pa, lances):
        cb = self.cb
        if cb.option("soins", "1") == "0":
            return False
        seuil = float(cb.option("soin_sous", "") or P("soin_sous"))
        ici, malades = cb.ma_case(), []
        if cb.bot.vie_max and cb.bot.vie < cb.bot.vie_max * seuil:
            malades.append((cb.moi(), ici))
        for i in cb.allies_de_depart:          # l'allié qu'une quête demande de garder en vie
            f = cb.combattants.get(i)
            if f and f["vivant"] and f.get("vie_max") and f.get("perdu", 0) > f["vie_max"] * (1 - seuil):
                malades.append((i, f["case"]))
        for qui, case in malades:
            for s in sorted(self.sorts, key=lambda x: -x["soin"]):
                if s["soin"] and not s["lignes"] and self.disponible(s, lances, pa) and self.vise_ok(s, ici, case) \
                        and await self.lancer(s, qui, case, lances, quoi="soin"):
                    cb.soins += 1
                    return True
        return False

    async def invoquer(self, pa, lances):
        cb = self.cb
        if cb.option("invoquer", "1") == "0" or not self.cibles:
            return False
        maxi = int(R("combat.invocations_max", 1))
        maxi = max(maxi, self.entier("invocations_max"), 4 if self.oui("mains_propres") else 0)
        if self.deblocage.veut("DI"):
            maxi = max(maxi, int(R("combat.debloquer.invocations_max", 3)))
        if len(cb.mes_invocations()) >= maxi:
            return False
        sorts = [s for s in self.sorts if s["invocation"] and self.disponible(s, lances, pa)
                 and cb.invocations_refusees.get(s["sort"], 0) < int(R("combat.invocation_refus_max", 2))]
        preferes = [int(x) for x in R("combat.tactique.invocations_preferees", [])]
        sorts.sort(key=lambda s: preferes.index(s["sort"]) if s["sort"] in preferes else len(preferes))
        ici = cb.ma_case()
        pris = {c for _, c in self.vivants}
        proche = min((cb.combattants[e]["case"] for e in self.cibles), key=lambda c: dist(ici, c))
        for s in sorts:
            cases = [c for c in cb.pisables() if c not in pris and self.vise_ok(s, ici, c)]
            if not cases:
                continue
            case = self.deblocage.case_d_invocation(cases, ici)
            if case is None:
                case = min(cases, key=lambda c: (dist(c, proche), dist(ici, c)))
            if await self.lancer(s, 0, case, lances, quoi="invocation"):
                cb.invocations += 1
                return True
            cb.invocations_refusees[s["sort"]] = cb.invocations_refusees.get(s["sort"], 0) + 1
            return False
        return False

    async def jouer_controle(self, qui, sort):
        """Le tour d'un monstre qu'on nous fait jouer : le chemin qui l'amène d'où son sort touche le chef (id -1),
        avec les PM qu'il a vraiment, puis le sort."""
        cb = self.cb
        f, chef = cb.combattants.get(qui), cb.combattants.get(-1)
        if not f or not chef:
            return
        self.a_epargner.add(qui)
        if f.get("modele"):
            self.controlables.add(f["modele"])
        s = self.su.sort(sort, f.get("grade", 1))
        cars = f.get("cars") or {}
        pm = cars[23] if 23 in cars else self.monstre(qui)["pm"]
        ici, cible = f["case"], chef["case"]
        self.obstacles = cb.obstacles()
        portee = max(1, s["pmax"] if s else 1)

        def tire(c):
            d = dist(c, cible)
            if not (s["pmin"] if s else 1) <= d <= portee:
                return False
            return not (s and s["vue"] and d > 1 and not self.vue(c, cible))
        pris = cb.occupees(sauf=qui)
        sol = set(cb.pisables()) - pris
        vus, file = {ici: None}, deque([(ici, 0)])
        while file:
            c, n = file.popleft()
            if n >= pm:
                continue
            for v in voisins4(c):
                if v in sol and v not in vus:
                    vus[v] = c
                    file.append((v, n + 1))
        buts = {c for c in sol | {ici} if tire(c)}
        loin, file = {c: 0 for c in buts}, deque(buts)
        while file:
            c = file.popleft()
            for v in voisins4(c):
                if v in sol | {ici} and v not in loin:
                    loin[v] = loin[c] + 1
                    file.append(v)
        but = min(vus, key=lambda c: (loin.get(c, 999), dist(c, cible), len(cb.chemin_vers(vus, c))))
        if but != ici:
            ch = cb.chemin_vers(vus, but)
            await cb.marcher_autre(qui, ch)
        ici = cb.combattants[qui]["case"]
        if tire(ici):
            await cb.sort_autre(qui, sort, cible)
        else:
            cb.note(T("tactique.controle_loin", "contrôle : {q} encore à {d} cases du chef ({p} PM)", q=qui,
                      d=dist(ici, cible), p=pm))

    def approche(self, vus, pa, lances):
        """Sans cible à portée ce tour : le pas qui raccourcit le chemin (murs contournés) vers une case de tir."""
        cb = self.cb
        sorts = [s for s in self.attaques if s["lignes"] and s["sort"] not in getattr(cb, "sans_sorts", ())]
        cases = [cb.combattants[e]["case"] for e in self.ennemis or self.cibles]
        if not cases:
            return None
        pris = {c for _, c in self.vivants} - {cb.ma_case()}
        sol = set(cb.pisables()) - pris - cb.cases_dangereuses()
        tir = {c for c in sol if any(self.vise_ok(s, c, v) for s in sorts for v in cases)}
        if not tir:
            tir = {v for c in cases for v in voisins4(c) if v in sol}
        loin, file = {c: 0 for c in tir}, deque(tir)
        while file:
            c = file.popleft()
            for v in voisins4(c):
                if v in sol and v not in loin:
                    loin[v] = loin[c] + 1
                    file.append(v)
        a_portee = [c for c in vus if c in loin]
        if not a_portee:
            return min(vus, key=lambda c: min(dist(c, v) for v in cases))
        return min(a_portee, key=lambda c: (loin[c], len(cb.chemin_vers(vus, c))))

    def abri(self, vus, pm, forcer=False, parmi=None):
        """La case où finir son tour. forcer=True (pas_tour=) : une case de parmi (ou de vus) autre qu'ici, la meilleure."""
        cb = self.cb
        if not self.tous_ennemis:
            return None
        ici = cb.ma_case()
        cases = {e: cb.combattants[e]["case"] for e in self.tous_ennemis}
        sol = set(cb.pisables())
        gens, tueurs = [], []
        for e in self.tous_ennemis:
            m = self.monstre(e)
            pas = m["pm"]
            autour = [c for c in sol if dist(c, cases[e]) <= pas] or [cases[e]]
            gens.append((cases[e], pas, m["portee"], max(50.0, m["menace"]), autour))
            if m.get("tue", -1) >= 0:
                tueurs.append((cases[e], pas, m["tue"]))
        total = sum(g[3] for g in gens) or 1
        bonnes = (cb.bonnes_cases() | self.cases_glyphe_voulues()) & set(vus)
        danger = cb.cases_dangereuses() - bonnes
        ouvert = [cb.combattants[e]["case"] for e in self.ennemis] or list(cases.values())
        contact = self.contact_voulu()

        def note(c):
            if bonnes and c not in bonnes:
                return (math.inf, 0)
            expose, colle = 0.0, 0.0
            for case, pas, portee, menace, autour in gens:
                d = dist(case, c)
                if d <= pas + 1:
                    colle += menace * (1 if d <= 1 else 0.5)
                if portee and d <= pas + portee and any(dist(x, c) <= portee and self.vue(x, c) for x in autour):
                    expose += menace
            n = (expose + colle * (P("expo_contact") if self.a_distance else 0)) / total
            if self.a_distance:
                n += P("expo_coin") * (4 - sum(1 for v in voisins4(c) if v in sol))
            if c in danger:
                n += 10
            n += P("expo_meca") * self.fin_penalite(c)
            if contact and self.fin_defi(c):    # 2/12 (Audaz) : contact hors d'atteinte : finir au plus près, pas à l'abri
                n += P("contact_par_case") * min(dist(c, v) for v in ouvert)
            # D1b-236 : hors d'atteinte d'un monstre qui tue d'un coup (ses PM plus la portée de ce sort)
            n += P("expo_tueur") * sum(1 for case, pas, port in tueurs if dist(case, c) <= pas + max(1, port))
            n += P("expo_tueur_dur") * self.expo_tueurs(c)     # hors_portee_tueur=1 (1/12)
            proche = min(dist(c, v) for v in ouvert)
            if proche > pm + self.portee_max:
                n += P("expo_hors_portee")
            elif not any(dist(c, v) <= self.portee_max + pm and self.vue(c, v) for v in ouvert):
                n += P("expo_hors_vue")
            return (round(n, 3), -proche if self.a_distance else proche)
        if forcer:
            choix = [c for c in (parmi if parmi is not None else vus) if c != ici]
            return min(choix, key=lambda c: (note(c), len(cb.chemin_vers(vus, c)))) if choix else None
        depart = note(ici)
        but = min(vus, key=lambda c: (note(c), len(cb.chemin_vers(vus, c))))
        return but if but != ici and note(but)[0] <= depart[0] and note(but) < depart else None

    # ─── le tour ─────────────────────────────────────────────────────────────────────

    async def jouer(self, pa, pm):
        """Joue le tour (sans le finir). Rend vrai s'il a fait quelque chose d'utile."""
        cb = self.cb
        fin = time.monotonic() + P("tour_s")
        lances, agi = {}, False
        preparer = [self.se_proteger, lambda p, l, v: self.se_soigner(p, l), lambda p, l, v: self.invoquer(p, l),
                    self.se_renforcer]
        if self.cb.option("role", "") or self.cb.option("soin_allies", "") or self.cb.option("proteger_toujours", ""):
            preparer = [self.proteger_tank, self.soigner_allies] + preparer     # 1/12 après-midi : rôles du groupe
        allonge_faite = False
        fiche = cb.combattants.get(cb.moi(), {})
        suivi, bloque, faits = False, False, 0
        for _ in range(P("actions_max")):
            if cb.fini.is_set() or cb.tour_de not in (0, cb.moi()) or time.monotonic() > fin:
                break
            pa, pm = fiche.get("pa", pa), fiche.get("pm", pm)
            ici = cb.ma_case()
            if ici < 0:
                break
            self.relever()
            if not self.tous_ennemis:
                break
            if not suivi:           # sans_progres= (1/12) : une fois par tour
                suivi = True
                self.suivre_progres()
                bloque = self.bloque()
                if bloque:
                    self.dire_geste("bloque", "ronde %s" % cb.tours)
            if bloque and faits >= P("actions_si_bloque"):
                break
            vus, pa_parti = self.pas_possibles(pa, self.pm_permis(pm))
            retenu = self.retenir()         # frapper_des= (2/12) : aucun coup avant la ronde voulue
            if not retenu and getattr(cb, "frapper_chef", False) and -1 in self.tous_ennemis and not lances.get("chef"):
                lances["chef"] = 1
                case = cb.combattants[-1]["case"]
                bons = [s for s in self.attaques if self.disponible(s, lances, pa) and self.vise_ok(s, ici, case, -1)]
                if bons and await self.lancer(min(bons, key=lambda s: s["pa"]), -1, case, lances, quoi="chef"):
                    agi = True
                    continue
            prepare = False
            while preparer and not prepare:
                prepare = await preparer.pop(0)(pa, lances, vus)
            if prepare:
                agi = True
                continue
            if not self.cibles:
                cb.note(T("tactique.intouchables", "tous les ennemis sont invulnérables : on s'abrite et on attend"))
                agi = True
                break
            if await self.bondir(pa, lances):
                agi = True
                continue
            meilleur, but, coup = 0.0, ici, None
            loin_ici = self.fin_penalite(ici, loin_seul=True)
            tueurs_ici = self.expo_tueurs(ici)
            # fin_tour=contact_… (Audaz, Pegajoso) : frapper d'une case qui tient la règle, s'il y en a une à portée de pas
            tenues = [c for c in vus if self.fin_defi(c) == 0] if self.contact_voulu() else []
            if self.contact_voulu() and lances.get("_vu_contact") != cb.tours:
                lances["_vu_contact"] = cb.tours   # D1b-275d : où le bot croit les ennemis (Audaz)
                cb.note("contact : moi %s, ennemis %s, cases tenues %s" % (ici, [(e, cb.combattants.get(e, {}).get("case"))
                        for e in self.tous_ennemis], sorted(tenues)[:8]))
            if self.contact_voulu() and not tenues and lances.get("bond_fin", 0) < 4:
                # Audaz : la case voulue est hors de portée de pas : un bond (rapprocher=) puis des PM en plus (allonge=1)
                lances["bond_fin"] = lances.get("bond_fin", 0) + 1
                if await self.se_rapprocher(pa, lances) or await self.s_allonger(pa, lances):
                    agi = True
                    continue
            for c in ([] if retenu else (tenues or vus)):
                if c != ici and self.fin_penalite(c, loin_seul=True) > loin_ici:
                    continue        # loin_de= : ne pas aller frapper trop près
                if c != ici and self.expo_tueurs(c) > tueurs_ici:
                    continue        # hors_portee_tueur= (1/12) : ne pas entrer dans l'allonge d'un tueur pour frapper
                reste = pa if c == ici else pa_parti
                total, premier = self.plan(self.blitz(self.options(c, lances, reste), lances, reste), lances, reste)
                if premier is None:
                    continue
                net = total - (len(cb.chemin_vers(vus, c)) - 1) * P("cout_par_pm")
                if net > meilleur or coup is None:
                    meilleur, but, coup = net, c, premier
            if coup is None and not allonge_faite and not tenues:   # 2/12 (D1b-275d) : contact à portée de pas : garder le bond
                allonge_faite = True     # allonge=1 / rapprocher= (1/12 après-midi) : une fois par tour, puis on recalcule
                if await self.s_allonger(pa, lances) or await self.se_rapprocher(pa, lances):
                    agi = True
                    allonge_faite = False
                    continue
            if coup is None:
                if tenues and ici not in tenues and not self.pas_faits() and lances.get("_vers_tenue") != cb.tours:
                    # 2/12 (D1b-275d, Audaz 5752) : marcher jusqu'à la case tenue la plus proche (le bond reste pour
                    # le tour où le gardien déplace le joueur et lui retire ses PM)
                    lances["_vers_tenue"] = cb.tours
                    proche = min(tenues, key=lambda c: len(cb.chemin_vers(vus, c)))
                    if await self.marcher(cb.chemin_vers(vus, proche)):
                        agi = True
                if tenues:
                    break       # la case de fin voulue est à portée : pas d'approche qui en éloigne
                # nuit du 1/12 : une invocation ou un renfort du début de tour n'empêche plus l'approche (gardien de la
                # Tour minérale : invocation tous les 3 tours, jamais un pas vers lui) ; seuls un coup ou une marche l'empêchent
                contact = self.contact_voulu()      # 2/12 (Audaz) : après un bond, marcher encore vers le contact
                if not (faits or self.pas_faits() or (agi and not (self.oui("approche_apres_preparation") or contact)))                         and pm > 0 and any(s["lignes"] for s in self.attaques):
                    but = self.approche_contact(vus) if contact else self.approche(vus, pa, lances)
                    if but is not None and but != ici:
                        if await self.marcher(cb.chemin_vers(vus, but)):
                            agi = True
                            continue
                        cb.interdites.add(but)
                        continue
                break
            if but != ici:
                if not await self.marcher(cb.chemin_vers(vus, but)):
                    cb.interdites.add(but)
                else:
                    agi = True
                continue
            valeur, attendu, s, cible, case = coup
            if cible not in self.ennemis or valeur >= debloquer.P("valeur"):
                cb.note(T("tactique.debloque", "pour débloquer : sort {s} sur {c}", s=s["sort"], c=cible))
            if await self.lancer(s, cible, case, lances, attendu=attendu):
                agi = True
                faits += 1
                self.vise = cible
        if not cb.fini.is_set() and cb.tour_de in (0, cb.moi()) and not self.immobile():
            pm = fiche.get("pm", 0)
            regle = self.opt("pas_tour")
            if pm > 0 and cb.ma_case() >= 0:
                self.relever()
                if regle == "1":            # Zombi : un pas, ni plus ni moins
                    if self.pas_faits() == 0:
                        vus, _ = self.pas_possibles(fiche.get("pa", 0), 1)
                        but = self.abri(vus, fiche.get("pm_max", pm), forcer=True)
                        if but is not None and await self.marcher(cb.chemin_vers(vus, but)):
                            agi = True
                elif regle == "tout":       # Nómada : tous les PM qui restent
                    vus, _ = self.pas_possibles(fiche.get("pa", 0), pm)
                    longueur = {c: len(cb.chemin_vers(vus, c)) - 1 for c in vus}
                    maxi = max(longueur.values(), default=0)
                    if maxi > 0:
                        but = self.abri(vus, fiche.get("pm_max", pm), forcer=True,
                                        parmi=[c for c in vus if longueur[c] == maxi])
                        if but is not None and await self.marcher(cb.chemin_vers(vus, but)):
                            agi = True
                else:
                    vus, _ = self.pas_possibles(fiche.get("pa", 0), pm)
                    but = self.abri(vus, fiche.get("pm_max", pm))
                    if but is not None:
                        if await self.marcher(cb.chemin_vers(vus, but)):
                            agi = True
        return agi
