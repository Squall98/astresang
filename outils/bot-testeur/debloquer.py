"""Ce qui débloque un monstre intouchable, lu dans ses sorts (étape D1a-89, point 9 du tri des donjons D1b-126).

Un boss invulnérable (ou à 100 % et plus de résistances partout) porte presque toujours, dans son sort de départ, la
ligne qui le débloque : « retire l'état 56 quand P » (poussé), « quand PPD » (on lui pousse quelqu'un dessus), « quand
DI » (frappé par une invocation), « quand DF » (frappé au feu)… Le joueur tactique lit ces lignes au lieu d'apprendre un
geste par donjon : il donne de la valeur aux sorts qui font partir le déclencheur, et joue le reste comme avant.

Rien n'est écrit par donjon ici. Les déclencheurs sont ceux du serveur (EffectEngine, « AlSerEmpujado » et suivants) ;
la poussée est celle de MapGeometry.ComputePush. Réglages : reglages.json, `combat.debloquer.*`, repli dans REPLI.
"""
import json

import carte
from config import R

REPLI = {
    "valeur": 3000.0, "valeur_tue": 100000.0, "resistance_mur": 100, "profondeur": 4,
    "effets_sous_sort": [1160, 792, 2160, 2794, 1017, 1019],
    "effets_retire_etat": [951, 952], "effets_retire_sort": [406], "effets_baisse_resistance": [215, 216, 217, 218, 219, 1077],
    "effets_mort": [141], "effet_pousse": 5, "effets_deplace": [5, 6, 1103],
    "elements": {"DN": 0, "DE": 1, "DF": 2, "DW": 3, "DA": 4},
}


def P(cle):
    v = R("combat.debloquer." + cle)
    return REPLI[cle] if v is None else v


def xy(c):
    return carte._POS[c]


def dist(a, b):
    (ax, ay), (bx, by) = xy(a), xy(b)
    return abs(ax - bx) + abs(ay - by)


def poussee(depuis, cible, n, sol, prises):
    """MapGeometry.ComputePush : (case d'arrivée, case qui l'arrête ou None, pas faits)."""
    if not n or depuis == cible:
        return cible, None, 0
    (ox, oy), (x, y) = xy(depuis), xy(cible)
    dx, dy = x - ox, y - oy
    sx, sy = ((dx > 0) - (dx < 0), 0) if abs(dx) >= abs(dy) else (0, (dy > 0) - (dy < 0))
    if n < 0:
        sx, sy = -sx, -sy
    ici = cible
    for faits in range(abs(n)):
        suivante = carte._CASE.get((x + sx, y + sy))
        if suivante is None or suivante not in sol or suivante in prises:
            return ici, -1 if suivante is None else suivante, faits
        x, y, ici = x + sx, y + sy, suivante
    return ici, None, abs(n)


def sorts_du_monstre(lire, modele, grade):
    """[(sort, grade du sort)] d'un monstre : MonsterTemplates.Data (spells, spellGrades), comme DatabaseManager du
    serveur ; Monsters.Spells est vide dans la copie."""
    r = lire("select Data from MonsterTemplates where Id=?", (modele,)) if modele else None
    try:
        d = json.loads(r[0])
        sorts = d.get("spells", {}).get("Array", [])
        grades = d.get("spellGrades", {}).get("Array", [])
    except (TypeError, ValueError, AttributeError):
        return []
    out = []
    for k, sort in enumerate(sorts):
        if not isinstance(sort, int) or sort < 0:
            continue
        g = 1
        par_grade = [x for x in str(grades[k]).split(";") if x] if k < len(grades) else []
        if par_grade:
            premier = par_grade[min(max(0, grade - 1), len(par_grade) - 1)].split(",")[0]
            g = max(1, int(premier)) if premier.strip().isdigit() else 1
        out.append((sort, g))
    return out


class Regles:
    """Les déclencheurs utiles d'un monstre, lus une fois par modèle et grade."""

    def __init__(self, lire, etats):
        self.lire = lire                # (sql, valeurs) -> une ligne de la copie
        self.etats = etats
        self._lues = {}

    def effets(self, sort, grade):
        r = self.lire("select EffectsJson from SpellLevels where SpellId=? and Grade<=? order by Grade desc limit 1",
                      (sort, max(1, grade)))
        try:
            return json.loads(r[0] or "[]") if r else []
        except ValueError:
            return []

    def ouvre(self, e):
        """Cette ligne retire-t-elle une invulnérabilité ou un mur de résistances ?"""
        n = e.get("effectId")
        if n in P("effets_retire_etat"):
            return bool((self.etats.get(e.get("value")) or {}).get("invulnerable"))
        return n in P("effets_retire_sort") or n in P("effets_baisse_resistance")

    def suite(self, e, profondeur=0, vus=None):
        """(ouvre, rayon, tue) de ce que fait cette ligne, sous-sorts compris."""
        vus = set() if vus is None else vus
        z = e.get("zoneDescr") or {}
        rayon = z.get("param1", 0) if z.get("shape", 80) != 80 else 0
        ouvre, tue = self.ouvre(e), e.get("effectId") in P("effets_mort")
        portee = rayon if ouvre else None
        cle = (e.get("diceNum") or 0, e.get("diceSide") or 1)
        if e.get("effectId") in P("effets_sous_sort") and cle[0] and cle not in vus and profondeur < P("profondeur"):
            vus.add(cle)
            for enfant in self.effets(*cle):
                o, r, t = self.suite(enfant, profondeur + 1, vus)
                tue = tue or t
                if o and not ouvre:
                    ouvre, portee = True, r
        return ouvre, portee or 0, tue

    def de(self, modele, grade):
        """[{declencheur, delai, rayon, ouvre, tue}] de ce monstre."""
        cle = (modele, grade)
        if cle in self._lues:
            return self._lues[cle]
        out = []
        self._lues[cle] = out
        r = self.lire("select Grades from Monsters where Id=?", (modele,)) if modele else None
        try:
            grades = json.loads(r[0])["Array"]
            g = next((x for x in grades if x.get("grade") == grade), grades[-1])
        except (TypeError, ValueError, KeyError, IndexError):
            return out
        pile = sorts_du_monstre(self.lire, modele, g.get("grade", 1))
        if g.get("startingSpellId"):
            d = self.lire("select SpellId, Grade from SpellLevels where Id=?", (g["startingSpellId"],))
            if d:
                pile.insert(0, (d[0], d[1]))
        for sort, gr in pile:
            for e in self.effets(sort, gr):
                for morceau in str(e.get("triggers") or "I").split("|"):
                    declencheur = morceau.split(":")[0].strip()
                    if not declencheur or declencheur == "I":
                        continue
                    ouvre, rayon, tue = self.suite(e)
                    if ouvre or tue:
                        out.append({"declencheur": declencheur, "delai": e.get("delay") or 0, "rayon": rayon,
                                    "ouvre": ouvre, "tue": tue})
        return out


class Deblocage:
    """Pour l'état d'un combat : qui est à débloquer, et ce que vaut un sort pour ça."""

    def __init__(self, joueur, regles):
        self.j, self.regles = joueur, regles
        self.a_ouvrir, self.pieges, self.mourants, self.fermes = {}, {}, {}, {}

    def regarder(self):
        """À chaque action : ennemis fermés qui ont une clé, pièges de collision, monstres qui ouvrent en mourant."""
        j, cb = self.j, self.j.cb
        self.a_ouvrir, self.pieges, self.mourants, self.fermes = {}, {}, {}, {}
        for e in j.tous_ennemis:
            f = cb.combattants[e]
            regles = self.regles.de(f.get("modele", 0), f.get("grade", 1))
            ferme = j.intouchable(e) or j.mur_de_resistances(e, P("resistance_mur"))
            if ferme:
                self.fermes[e] = f["case"]
            cles = [r for r in regles if r["ouvre"] and r["declencheur"] != "X"
                    and (not r["delai"] or cb.tours > r["delai"])]
            if ferme and cles:
                self.a_ouvrir[e] = cles
            if any(r["tue"] and r["declencheur"] == "PD" for r in regles):
                self.pieges[e] = True
            en_mourant = [r for r in regles if r["ouvre"] and r["declencheur"] == "X"]
            if en_mourant:
                self.mourants[e] = max(r["rayon"] for r in en_mourant)

    def veut(self, *declencheurs):
        return any(r["declencheur"] in declencheurs for cles in self.a_ouvrir.values() for r in cles)

    def cibles_en_plus(self):
        """Ce qu'on vise en plus des ennemis touchables : les fermés à clé, et qui leur pousser dessus."""
        out = list(self.a_ouvrir)
        if self.veut("PPD", "PMD"):
            out += [i for i, _ in self.j.vivants if i != self.j.cb.moi() and i not in out]
        return out

    def valeur(self, s, depuis, cible, visee, dommages):
        """Ce que ce sort vaut pour ouvrir (ou coûte, s'il fait partir un piège)."""
        j, gain = self.j, 0.0
        v = P("valeur")
        pousse = s.get("pousse", 0)
        arret = None
        faits = 0
        if pousse:
            prises = {c for i, c in j.vivants if i != cible and i != j.cb.moi()} | {depuis}
            _, arret, faits = poussee(depuis, visee, pousse, j.sol, prises)
            if arret is not None and cible in self.pieges:
                return -P("valeur_tue")
        contact = dist(depuis, visee) <= 1
        for e, cles in self.a_ouvrir.items():
            case = j.cb.combattants[e]["case"]
            for r in cles:
                d = r["declencheur"]
                ok = False
                if cible == e:
                    if d in ("P", "MP"):
                        ok = bool(s.get("deplace_cible")) and (not pousse or faits > 0)
                    elif d == "M":
                        ok = bool(s.get("deplace_cible")) and (not pousse or faits > 0)
                    elif d == "PD":
                        ok = bool(pousse) and arret is not None
                    elif d == "APA":
                        ok = bool(s["retire_pa"])
                    elif d == "MPA":
                        ok = bool(s["retire_pm"])
                    elif d in ("D", "DS"):
                        ok = bool(s["lignes"])
                    elif d == "DM":
                        ok = bool(s["lignes"]) and contact
                    elif d == "DR":
                        ok = bool(s["lignes"]) and not contact
                    elif d == "DCAC":
                        ok = s["sort"] == 0
                    elif d in P("elements"):
                        ok = any(l["element"] == P("elements")[d] for l in s["lignes"])
                elif d in ("PPD", "PMD") and pousse:
                    ok = arret == case
                    if ok and r["rayon"]:       # le sous-sort part de qui est contre lui : il faut y être
                        miens = [depuis] + [c for i, c in j.vivants if i in j.amis and i != j.cb.moi()]
                        ok = any(dist(c, case) <= r["rayon"] for c in miens)
                if ok:
                    gain += v
                    break
        if cible in self.mourants and dommages >= j.vie(cible) and self.fermes:
            pres = any(dist(visee, c) <= max(1, self.mourants[cible]) for e, c in self.fermes.items() if e != cible)
            gain += v if pres else -v       # l'achever seulement contre celui qu'il ouvre
        return gain

    def case_d_invocation(self, cases, depuis):
        """Où poser une invocation quand elle sert à ouvrir (la frappe d'une invocation, un témoin au contact)."""
        voulus = [self.j.cb.combattants[e]["case"] for e, cles in self.a_ouvrir.items()
                  if any(r["declencheur"] == "DI" or (r["declencheur"] in ("PPD", "PMD") and r["rayon"]) for r in cles)]
        if not voulus:
            return None
        return min(cases, key=lambda c: (min(dist(c, v) for v in voulus), dist(depuis, c)))
