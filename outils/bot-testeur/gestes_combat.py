"""Gestes de combat qui manquaient pour les fiches (étape D1a-78, morceau 3, groupe combat) : la faute voulue et la
conduite tenue pendant un combat (défis), le placement précis, viser un combattant précis.

- `deplacer` : marcher pendant son tour vers une case précise (n pas, au contact d'une cible, loin d'elle, case n°).
- `frapper` : frapper une cible précise (modèle, désigné d'un défi, pas encore frappé, invocation, allié…), une ou
  plusieurs fois, ou jusqu'à sa mort.
- `conduite` : jouer tous ses tours en tenant une règle (nombre de pas par tour, finir au contact ou loin d'une cible),
  jusqu'à la fin du combat.
- `invoquer` : poser une invocation sur une case à une distance donnée d'une cible.
- Le serveur dit la cible d'un défi (Premier, Dernier, Élitiste…) par le message `kwm` : il est lu ici (cible
  `designe`), sans toucher à combat.py (la lecture s'ajoute à `Combat.recevoir`).

Branché par gestes_plus.gestes() (fichiers gestes_*.py du dossier), sans toucher à campagne.py. Réglages et textes :
`gestes_combat.json` à côté (clés « reglages » et « textes ») ; s'il manque une clé, celle de reglages.json
(`campagne.gestes_combat.*`) ou textes.json (`gestes_combat.*`), sinon la valeur de repli du code.
Mode d'emploi : les docstrings ci-dessous ; tableau des gestes dans developpement\\D1a-78-…\\BILAN.md (« Morceau 3 ·
combat »), à reporter dans LISEZ-MOI.md et cas/SCHEMA.md par la conversation principale (fichiers d'autres missions).
"""
import asyncio
import json
import time

import proto
from config import R, T, ICI

C = None            # le module campagne (EchecGeste, verdicts, attendre_mon_tour…), donné par gestes()
_FICHIER = ICI / "gestes_combat.json"
_donnees = {}


def relire():
    global _donnees
    try:
        _donnees = json.loads(_FICHIER.read_text("utf-8"))
    except (OSError, ValueError):
        _donnees = {}


def _chercher(racine, cle):
    v = _donnees.get(racine, {})
    for m in cle.split("."):
        if not isinstance(v, dict) or m not in v:
            return None
        v = v[m]
    return v


def G(cle, repli):
    v = _chercher("reglages", cle)
    return R("campagne.gestes_combat." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _chercher("textes", cle)
    if isinstance(v, str):
        try:
            return v.format(**valeurs) if valeurs else v
        except (KeyError, IndexError, ValueError):
            pass
    return T("gestes_combat." + cle, repli, **valeurs)


def echec(verdict, cle, repli, **v):
    return C.EchecGeste(verdict, X(cle, repli, **v))


def entier(d, cle, defaut=None):
    v = d.get(cle, defaut)
    return defaut if v in (None, "") else int(v)


def oui(v):
    return str(v).lower() in ("1", "true", "oui", "ok", "yes")


def dist(a, b):
    return C.combat_mod.dist(a, b)


# ─── la cible d'un défi (kwm) : lue à côté de Combat.recevoir ──────────────────────────────

def _lire_kwm(cb, c):
    """kwm { f2: ldd { f2: défi, f3 (répété) { f2: case, f3: combattant } } } (FightProtocol.BuildChallengeObjective)."""
    ldd = proto.premier(c, 2, 2, b"")
    defi = proto.premier(ldd, 2, 0, 0)
    for o in proto.tous(ldd, 3, 2):
        qui = proto.signe(proto.premier(o, 3, 0, 0))
        if qui:
            cibles = getattr(cb, "cibles_defis", None)
            if cibles is None:
                cibles = cb.cibles_defis = {}
            cibles[defi] = qui
            cb.note(X("note_designe", "défi {d} : le serveur désigne {q}", d=defi, q=qui))


def _lire_ordre(cb, c):
    """D1a-82 5e tour : l'ordre de jeu que le serveur envoie au début du combat (et à chaque changement)
    jxe { f3 (répété) { f2 { f1: combattant } } } (FightHandler.BuildTurnListBytes)."""
    ordre = [proto.signe(proto.premier(proto.premier(e, 2, 2, b""), 1, 0, 0)) for e in proto.tous(c, 3, 2)]
    if ordre:
        cb.ordre_jeu = ordre


def _ordre_du_journal(cb):
    """L'ordre de jeu écrit par le serveur dans la ligne « debut » du dernier combat du joueur (bases\\combats.db de la
    copie, Journaux/Combats : « ordre » = FightInstance.TurnOrder) ; [] si absent. Le serveur n'envoie pas toujours jxe."""
    import sqlite3
    try:
        import combat as combat_mod
        f = combat_mod.base_combats(cb.bot)
        if not f.exists():
            return []
        with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
            r = c.execute(G("desenvouter.sql_ordre", "select e.Donnees from Evenements e join Combats k on k.Id = e.Combat "
                            "where e.Genre = 'debut' and k.Personnages like ? order by e.Combat desc limit 1"),
                          (f"%{cb.moi()}%",)).fetchone()
        return [int(x) for x in json.loads(r[0]).get("ordre", [])] if r else []
    except (sqlite3.Error, ValueError, TypeError, AttributeError, ImportError):
        return []


def _ordre_apres_moi(cb):
    """L'ordre du serveur vu depuis le joueur : ceux qui jouent après lui jusqu'à son tour suivant (jxe s'il est
    venu, sinon la ligne « debut » de combats.db)."""
    o = list(getattr(cb, "ordre_jeu", []) or []) or _ordre_du_journal(cb)
    moi = cb.moi()
    if moi not in o:
        return []
    k = o.index(moi)
    return o[k + 1:] + o[:k]


def brancher_combat(combat_mod):
    """Ajoute la lecture du kwm à Combat.recevoir et la remise à zéro à Combat.remettre (une fois par classe :
    un « recharger » refait la classe, et ce branchement avec)."""
    K = combat_mod.Combat
    if getattr(K, "_gestes_combat", False):
        return
    recevoir, remettre = K.recevoir, K.remettre
    op_cible = G("defis.op_cible", "kwm")

    op_ordre = G("desenvouter.op_ordre", "jxe")

    def recevoir_plus(self, op, c):
        if op == op_cible:
            try:
                _lire_kwm(self, c)
            except (ValueError, TypeError):
                pass
        elif op == op_ordre:
            try:
                _lire_ordre(self, c)
            except (ValueError, TypeError):
                pass
        return recevoir(self, op, c)

    def remettre_plus(self):
        remettre(self)
        self.cibles_defis = {}
        self.frappes = set()
        self.ordre_jeu = []
        self.invoc_sort = None     # D1b-233 : geste invocation-sort, pour ce combat seulement
        self.invoc_marche, self.invoc_cible = False, None     # D1b-235 : invocation-sort marche=1 cible=<modèle>
        self._lances_gc = None     # D1b-233 : les lancers du tour 1 du combat d'avant ne comptent plus (sort pas relancé)

    K.recevoir, K.remettre, K._gestes_combat = recevoir_plus, remettre_plus, True


# ─── qui viser ─────────────────────────────────────────────────────────────────────────────

def cibles(cb, quoi):
    """Les combattants vivants que désigne « quoi » (le plus proche d'abord) :
    ennemi · ennemi:<modèle> · sauf:<modèle> (ennemi d'un autre modèle) · designe[:<défi>] · non-designe[:<défi>] ·
    pas-frappe (ennemi pas encore frappé par « frapper ») · deja-frappe · invocation-ennemie · allie (joueur ou
    invocation du camp, sauf soi) · joueur-allie · invocation (les siennes) · moi."""
    quoi = str(quoi or "ennemi")
    moi = cb.moi()
    ici = cb.ma_case()
    mien = cb.equipe_de(moi)
    vivants = {i: f for i, f in cb.combattants.items() if f.get("vivant") and f.get("case", -1) >= 0}
    ennemis = [i for i in vivants if i != moi and cb.equipe_de(i) != mien]
    allies = [i for i in vivants if i != moi and cb.equipe_de(i) == mien]
    nom, _, val = quoi.partition(":")
    designes = getattr(cb, "cibles_defis", {}) or {}
    if val and nom in ("designe", "non-designe"):
        designes = {k: v for k, v in designes.items() if str(k) == val}
    frappes = getattr(cb, "frappes", set()) or set()
    if nom in ("designe", "non-designe") and not designes:
        # sans le kwm, « non-designe » viserait n'importe qui : la faute voulue ne serait plus sûre
        raise echec(C.BOT, "pas_de_designe", "aucune cible de défi désignée par le serveur ({op}) : « {c} » impossible",
                    op=G("defis.op_cible", "kwm"), c=quoi)
    if nom == "moi":
        out = [moi]
    elif nom == "ennemi" and val:
        out = [i for i in ennemis if vivants[i].get("modele") == int(val)]
    elif nom == "ennemi":
        out = ennemis
    elif nom == "sauf":
        out = [i for i in ennemis if vivants[i].get("modele") != int(val)]
    elif nom == "designe":
        out = [i for i in ennemis if i in designes.values()]
    elif nom == "non-designe":
        out = [i for i in ennemis if i not in designes.values()]
    elif nom == "pas-frappe":
        out = [i for i in ennemis if i not in frappes]
    elif nom == "deja-frappe":
        out = [i for i in ennemis if i in frappes]
    elif nom == "invocation-ennemie":
        out = [i for i in ennemis if vivants[i].get("invocation")]
    elif nom == "allie":
        out = allies
    elif nom == "joueur-allie":
        out = [i for i in allies if i > 0]
    elif nom == "invocation":
        out = [i for i in cb.mes_invocations() if i in vivants]
    else:
        raise echec(C.BOT, "cible_inconnue", "cible « {c} » inconnue (gestes_combat)", c=quoi)
    return sorted(out, key=lambda i: dist(ici, vivants[i]["case"]))


# ─── marcher, frapper, finir le tour ───────────────────────────────────────────────────────

async def mon_tour(bot, delai=None):
    return await C.attendre_mon_tour(bot, delai)


def pm_de(cb):
    return max(0, int(cb.combattants.get(cb.moi(), {}).get("pm", 0)))


def pa_de(cb):
    return max(0, int(cb.combattants.get(cb.moi(), {}).get("pa", 0)))


async def marcher_vers(cb, vus, but):
    """La marche du joueur de combat, même si l'option immobile=1 du combat est posée (un geste qui marche le veut)."""
    ch = cb.chemin_vers(vus, but)
    if len(ch) < 2:
        return True
    opts = getattr(cb.bot, "options_combat", None) or {}
    garde = opts.pop("immobile", None)
    try:
        return await cb.marcher(ch)
    finally:
        if garde is not None:
            opts["immobile"] = garde


def case_ok(cb, c, regle):
    """« contact:<cible> » : au contact (1 case) d'au moins une cible ; « loin:<cible> » : au contact d'aucune ;
    « distance:<n>:<cible> » : à n cases d'au moins une ; « ligne:<cible> » : sur la ligne ou la colonne d'au moins
    une (défis de boss « linea_contrario », D1a-82 tour 2) ; « horsligne:<cible> » : sur celle d'aucune. Sans règle :
    toute case."""
    if not regle:
        return True
    genre, _, reste = str(regle).partition(":")
    if genre in ("ligne", "horsligne"):
        cases = [cb.combattants[i]["case"] for i in cibles(cb, reste or "ennemi")]
        alignee = any(C.combat_mod.en_ligne(c, x) for x in cases)
        return alignee if genre == "ligne" else not alignee
    if genre == "distance":
        n, _, qui = reste.partition(":")
        cases = [cb.combattants[i]["case"] for i in cibles(cb, qui or "ennemi")]
        return any(dist(c, x) == int(n) for x in cases)
    cases = [cb.combattants[i]["case"] for i in cibles(cb, reste or "ennemi")]
    if genre == "contact":
        return any(dist(c, x) == 1 for x in cases)
    if genre == "loin":
        return all(dist(c, x) > 1 for x in cases)
    raise echec(C.BOT, "regle_inconnue", "règle de case « {r} » inconnue (contact:, loin:, distance:, ligne:, horsligne:)", r=regle)


def choisir_case(cb, pas=None, regle=None, case=None, preferer=None):
    """La case où aller : pas = nombre exact de pas (None : libre, "tout" : tous ses PM) ; regle : voir case_ok ;
    case : une case précise ; preferer(c) -> bool : à préférer parmi les bonnes. Rend (vus, case) ou (vus, None)."""
    pm = pm_de(cb)
    vus = cb.atteignables(pm)
    longueur = {c: len(cb.chemin_vers(vus, c)) - 1 for c in vus}
    bonnes = list(vus)
    if case is not None:
        bonnes = [c for c in bonnes if c == case]
    if pas == "tout":
        maxi = max(longueur.values()) if longueur else 0
        bonnes = [c for c in bonnes if longueur[c] == maxi]
    elif pas is not None:
        bonnes = [c for c in bonnes if longueur[c] == int(pas)]
    bonnes = [c for c in bonnes if case_ok(cb, c, regle)]
    if not bonnes:
        return vus, None
    return vus, min(bonnes, key=lambda c: (not (preferer(c) if preferer else True), longueur[c]))


def lances_du_tour(cb):
    """Les lancers de ce tour (sort et sort × cible), comme le joueur de combat les compte."""
    t = getattr(cb, "_lances_gc", None)
    if not t or t[0] != cb.tours:
        t = cb._lances_gc = (cb.tours, {})
    return t[1]


def sort_pour(cb, ici, e, sort=None):
    """Le sort pour frapper e depuis ici : sort= imposé (son grade de la barre), sinon le choix du joueur de combat."""
    lances, pa = lances_du_tour(cb), pa_de(cb)
    case = cb.combattants[e]["case"]
    if sort is None:
        return cb.choisir_sort(ici, case, lances, pa, e)
    grade = next((g for sp, g in cb.barre if sp == sort), None) or int(R("combat.grade_hors_barre", 6))
    s = cb.sorts.niveau(sort, grade)
    if s and s["pa"] <= pa and lances.get(sort, 0) < s["par_tour"] and lances.get((sort, e), 0) < s["par_cible"] \
            and cb.peut_viser(s, ici, case):
        return s
    return None


def _portee_du_sort(cb, e, sort):
    """La portée (min, max) du sort imposé, ou de ce que le joueur de combat peut lancer sur e (None : inconnue)."""
    if sort is not None:
        grade = next((g for sp, g in cb.barre if sp == sort), None) or int(R("combat.grade_hors_barre", 6))
        s = cb.sorts.niveau(sort, grade)
        return (s["pmin"], max(cb.portee_max(s), s["pmin"])) if s else None
    ss = [s for s in (cb.sorts.niveau(sp, g) for sp, g in cb.barre) if s and s["degats"] and s["sort"] != 0]
    if not ss:
        return None
    s = max(ss, key=lambda s: cb.portee_max(s))
    return (s["pmin"], max(cb.portee_max(s), s["pmin"]))


async def approcher(cb, e, sort=None):
    """D1a-82 4e tour : la cible est hors de portée pour ce tour. Se rapprocher jusqu'à la portée du sort (pas plus
    près qu'il ne faut), en essayant d'autres cases si le serveur refuse la marche (tacle, case prise) ; la raison
    est notée dans le journal du combat quand rien ne bouge. True si le joueur a bougé."""
    depart = cb.ma_case()
    portee = _portee_du_sort(cb, e, sort)
    pmax = portee[1] if portee else 1
    essayees = set()
    for _ in range(int(G("frapper.approche_essais", 3))):
        if fini(cb) or not cb.combattants.get(e, {}).get("vivant"):
            break
        ici, pm = cb.ma_case(), pm_de(cb)
        cible = cb.combattants[e]["case"]
        if pm <= 0:
            cb.note(X("note_sans_pm", "approche de {c} (case {k}, à {d}) : 0 PM", c=e, k=cible, d=dist(ici, cible)))
            break
        vus = cb.atteignables(pm)

        def ecart(c):
            # au-delà de la portée : la distance qui reste ; dedans : on garde la case la plus courte à atteindre
            return max(0, dist(c, cible) - pmax)
        if ecart(ici) > 0:
            candidates = sorted((c for c in vus if c != ici and c not in essayees and ecart(c) < ecart(ici)),
                                key=lambda c: (ecart(c), len(cb.chemin_vers(vus, c))))
        else:
            # à portée mais sans ligne ni vue : se rapprocher encore
            candidates = sorted((c for c in vus if c != ici and c not in essayees and dist(c, cible) < dist(ici, cible)),
                                key=lambda c: (dist(c, cible), len(cb.chemin_vers(vus, c))))
        if not candidates:
            cb.note(X("note_bloque", "approche de {c} (case {k}, à {d}, portée {p}) : aucune case plus proche parmi {n} "
                      "atteignable(s) avec {pm} PM", c=e, k=cible, d=dist(ici, cible), p=pmax, n=len(vus) - 1, pm=pm))
            break
        but = candidates[0]
        essayees.add(but)
        if await marcher_vers(cb, vus, but):
            return True
    return cb.ma_case() != depart


async def fuir(cb, quoi, fenetre=None):
    """D1a-82 4e tour : option fuir= de frapper : pendant l'attente, aller sur la case atteignable la plus loin des
    cibles « quoi » (un boss qui n'invoque que sur une cible lointaine). fenetre=(a, b) (option fuir_distance=a-b) :
    rester entre a et b cases de la plus proche (au plus près de cette bande sinon)."""
    try:
        loin_de = [cb.combattants[i]["case"] for i in cibles(cb, quoi)]
    except Exception:
        return False
    pm = pm_de(cb)
    if not loin_de or pm <= 0:
        return False
    vus = cb.atteignables(pm)
    ici = cb.ma_case()

    def proche(c):
        return min(dist(c, x) for x in loin_de)
    if fenetre:
        a, b = fenetre

        def hors(c):
            return max(0, a - proche(c), proche(c) - b)
        if hors(ici) == 0:
            cb.note(X("note_fuite_fenetre", "fuite : à {d} cases de « {q} », dans la bande {a}-{b}", q=quoi, d=proche(ici), a=a, b=b))
            return False
        but = min(vus, key=lambda c: (hors(c), len(cb.chemin_vers(vus, c))))
        if hors(but) >= hors(ici):
            cb.note(X("note_fuite_rien", "fuite : déjà au plus loin de « {q} » ({d} cases)", q=quoi, d=proche(ici)))
            return False
        ok = await marcher_vers(cb, vus, but)
        cb.note(X("note_fuite", "fuite : à {d} cases de « {q} »", q=quoi, d=proche(cb.ma_case())))
        return ok
    but = max(vus, key=lambda c: (proche(c), -len(cb.chemin_vers(vus, c))))
    if proche(but) <= proche(ici):
        cb.note(X("note_fuite_rien", "fuite : déjà au plus loin de « {q} » ({d} cases)", q=quoi, d=proche(ici)))
        return False
    ok = await marcher_vers(cb, vus, but)
    cb.note(X("note_fuite", "fuite : à {d} cases de « {q} »", q=quoi, d=proche(cb.ma_case())))
    return ok


def libre_derriere(cb, de, vers, n):
    """D1a-82 4e tour : les n cases derrière la cible, dans l'axe lanceur → cible, sont libres (praticables, ni
    obstacle ni combattant) : une poussée la déplacera vraiment (sinon « choc », pas de déplacement)."""
    import carte as K
    (ax, ay), (bx, by) = K._POS[de], K._POS[vers]
    if ax != bx and ay != by:
        return False
    dx, dy = (bx > ax) - (bx < ax), (by > ay) - (by < ay)
    pis, occ, obs = cb.pisables(), cb.occupees(), cb.obstacles()
    for k in range(1, n + 1):
        c = K._CASE.get((bx + k * dx, by + k * dy))
        if c is None or c not in pis or c in occ or c in obs:
            return False
    return True


async def un_coup(cb, e, sort=None, marcher=True, pousser=0):
    """Un coup sur e : d'ici, sinon après une marche vers une case d'où il porte. True si le serveur l'a accepté.
    pousser=n (D1a-82 4e tour) : seulement d'une case d'où les n cases derrière la cible sont libres."""
    ici = cb.ma_case()
    def sp(cb_, c, e_, s_):
        # pousser=n : la poussée doit pouvoir déplacer la cible depuis cette case
        if pousser and not libre_derriere(cb_, c, cb_.combattants[e_]["case"], pousser):
            return None
        return sort_pour(cb_, c, e_, s_)
    s = sp(cb, ici, e, sort)
    if s is None and marcher and pm_de(cb) > 0:
        vus = cb.atteignables(pm_de(cb))
        bons = sorted((c for c in vus if sp(cb, c, e, sort)), key=lambda c: len(cb.chemin_vers(vus, c)))
        if bons:
            # D1a-82 4e tour : une marche refusée (tacle, case prise) n'arrête plus le coup : autres cases essayées
            essayees = set()
            for _ in range(int(G("frapper.approche_essais", 3))):
                bons = [c for c in bons if c not in essayees and c in vus]
                if not bons:
                    break
                but = bons[0]
                essayees.add(but)
                if but == cb.ma_case() or await marcher_vers(cb, vus, but):
                    s = sp(cb, cb.ma_case(), e, sort)
                    break
                if fini(cb) or pm_de(cb) <= 0:
                    return False
                vus = cb.atteignables(pm_de(cb))
                bons = sorted((c for c in vus if sp(cb, c, e, sort)), key=lambda c: len(cb.chemin_vers(vus, c)))
        else:
            # trop loin pour ce tour : se rapprocher de la cible (le coup viendra au tour suivant)
            await approcher(cb, e, sort)
            return False
    if s is None:
        if pm_de(cb) <= 0 or not marcher:
            cb.note(X("note_pas_de_coup", "pas de coup sur {c} (case {k}, à {d}) : {pa} PA, {pm} PM, sort {s}", c=e,
                      k=cb.combattants[e]["case"], d=dist(cb.ma_case(), cb.combattants[e]["case"]), pa=pa_de(cb),
                      pm=pm_de(cb), s=sort if sort is not None else "du joueur"))
        return False
    lances = lances_du_tour(cb)
    ok = await cb.lancer(s, e, cb.combattants[e]["case"], quoi=X("quoi", "geste frapper"))
    if ok:
        lances[s["sort"]] = lances.get(s["sort"], 0) + 1
        lances[(s["sort"], e)] = lances.get((s["sort"], e), 0) + 1
        if not hasattr(cb, "frappes") or cb.frappes is None:
            cb.frappes = set()
        cb.frappes.add(e)
    else:
        cb.sorts_refuses[s["sort"]] = cb.tours
    return ok


async def finir_tour(bot):
    cb = bot.combat
    cb.mon_tour.clear()
    await bot.envoyer("jxy")
    cb.note(X("note_fin_tour", "fin du tour {t} (geste de combat)", t=cb.tours))
    await asyncio.sleep(bot.delai("apres_fin_de_tour_s", R("combat.apres_fin_de_tour_s", 0.5)))


def fini(cb):
    return not cb.actif or cb.fini.is_set()


# ─── les gestes ────────────────────────────────────────────────────────────────────────────

async def g_deplacer(bot, d, ctx):
    """deplacer [pas=<n>|tout] [vers=<cible>] [distance=<n>] [loin=<cible>] [case=<n>]
    À son tour, marche (sans finir le tour) : n pas exactement ; au contact de la cible (vers=…, distance=1 par
    défaut) ou à n cases ; loin=… : au contact d'aucune ; case=… : cette case. Refusé ou impossible : 🤖."""
    cb = bot.combat
    if fini(cb):
        raise echec(C.BOT, "pas_en_combat", "pas en combat")
    if not await mon_tour(bot):
        raise echec(C.BOT, "pas_mon_tour", "le tour du joueur ne vient pas")
    pas = d.get("pas")
    pas = None if pas in (None, "") else ("tout" if str(pas) == "tout" else int(pas))
    regle = None
    if d.get("vers"):
        regle = f"distance:{entier(d, 'distance', 1)}:{d['vers']}"
    elif d.get("loin"):
        regle = f"loin:{d['loin']}"
    case = entier(d, "case")
    depart = cb.ma_case()
    if d.get("sort"):
        await sauter(bot, d, ctx, regle, case)
        return
    vus, but = choisir_case(cb, pas, regle, case)
    if but is None:
        raise echec(C.BOT, "aucune_case", "aucune case atteignable ({pm} PM) pour « {g} »", pm=pm_de(cb),
                    g=" ".join(f"{k}={v}" for k, v in d.items()))
    colle = any(dist(depart, cb.combattants[e]["case"]) == 1 for e in cibles(cb, "ennemi"))
    if but != depart and not await marcher_vers(cb, vus, but):
        if colle:
            raise echec(C.BOT, "marche_taclee", "marche {a} → {b} refusée : au contact d'un ennemi (tacle) ; "
                        "deplacer sort=<sort de téléportation> évite le tacle", a=depart, b=but)
        raise echec(C.BOT, "marche_refusee", "marche {a} → {b} refusée par le serveur", a=depart, b=but)
    ctx.setdefault("gestes_combat", []).append(X("trace_deplacer", "déplacé {a} → {b}", a=depart, b=but))


async def sauter(bot, d, ctx, regle, case):
    """deplacer sort=<n°> : se déplace par un sort de téléportation (Bond de l'Iop…) sur une case libre à portée qui
    tient la règle (vers=/loin=/case=) : pas de tacle. Refusé : 🤖."""
    cb = bot.combat
    sort = entier(d, "sort")
    grade = next((g for sp, g in cb.barre if sp == sort), None) or int(R("combat.grade_hors_barre", 6))
    s = cb.sorts.niveau(sort, grade)
    if not s:
        raise echec(C.BOT, "sort_inconnu", "sort {s} absent de SpellLevels", s=sort)
    ici = cb.ma_case()
    libres = set(cb.pisables()) - cb.occupees() - cb.obstacles()
    bonnes = [c for c in libres if c != ici and (case is None or c == case) and case_ok(cb, c, regle)
              and cb.peut_viser(s, ici, c)]
    if not bonnes:
        raise echec(C.BOT, "saut_aucune_case", "sort {s} : aucune case libre à portée pour « {g} »", s=sort,
                    g=" ".join(f"{k}={v}" for k, v in d.items()))
    but = min(bonnes, key=lambda c: dist(ici, c))
    if not await cb.lancer(s, 0, but, quoi=X("quoi_saut", "geste deplacer (saut)")):
        raise echec(C.BOT, "saut_refuse", "sort {s} vers la case {c} refusé par le serveur", s=sort, c=but)
    fin = time.monotonic() + 3
    while cb.ma_case() == ici and time.monotonic() < fin:
        await asyncio.sleep(0.1)
    ctx.setdefault("gestes_combat", []).append(X("trace_saut", "sauté {a} → {b} (sort {s})", a=ici, b=cb.ma_case(), s=sort))


async def g_frapper(bot, d, ctx):
    """D1a-82 4e tour : les options du joueur de combat données au geste (réglage frapper.options_combat, ex.
    glyphes=0 : marcher sur les glyphes ennemis, en mode essai) valent pendant le geste, puis sont remises."""
    opts = getattr(bot, "options_combat", None)
    if opts is None:
        opts = bot.options_combat = {}
    gardees = {}
    for k in G("frapper.options_combat", ["glyphes"]):
        if k in d:
            gardees[k] = opts.get(k)
            opts[k] = str(d[k])
    try:
        await _frapper(bot, d, ctx)
    finally:
        for k, v in gardees.items():
            if v is None:
                opts.pop(k, None)
            else:
                opts[k] = v


async def _frapper(bot, d, ctx):
    """frapper [cible=<cible>] [sort=<n°>] [fois=1] [jusqua=mort] [tours=<max>] [attendre=<tours>] [finir_tour=0] [fuir=<cible> [fuir_distance=<a>-<b>]] [pousser=<n>]
    Frappe la cible (le plus proche de ce genre ; cibles : voir cibles()) avec le sort donné ou celui du joueur de
    combat, en marchant s'il faut. fois=n : n coups (sur plusieurs tours au besoin) ; jusqua=mort : jusqu'à la mort
    de la cible visée au premier coup. attendre=n : si la cible n'existe pas encore (une invocation à venir), passer
    jusqu'à n tours. Entre deux tours il finit le sien ; à la fin, il garde la main (finir_tour=1 : il passe).
    fuir=<cible> (D1a-82 4e tour) : tant que la cible n'existe pas, il va au plus loin de celle-ci à chaque tour.
    Hors de portée, il s'approche jusqu'à la portée du sort, en essayant d'autres cases si la marche est refusée."""
    cb = bot.combat
    if fini(cb):
        if ctx.get("combats"):
            raise echec(C.BOT, "combat_deja_fini", "le combat est déjà fini avant le geste frapper")
        raise echec(C.BOT, "pas_en_combat", "pas en combat")
    quoi = d.get("cible", "ennemi")
    sort = entier(d, "sort")
    fois = entier(d, "fois", 1)
    jusqua_mort = str(d.get("jusqua", "")) == "mort"
    tours_max = entier(d, "tours", int(G("frapper.tours_max", 15)))
    attendre = entier(d, "attendre", 0)
    vise, coups, tours, essais_vides = None, 0, 0, 0
    while True:
        if not await mon_tour(bot):
            if fini(cb):
                break
            raise echec(C.BOT, "pas_mon_tour", "le tour du joueur ne vient pas")
        tours += 1
        frappe_ce_tour = False
        while True:
            if vise is not None and not cb.combattants.get(vise, {}).get("vivant"):
                break
            liste = cibles(cb, quoi) if vise is None else [vise]
            if not liste:
                break
            if not await un_coup(cb, liste[0], sort, pousser=entier(d, "pousser", 0)):
                break
            vise = liste[0] if vise is None else vise
            coups += 1
            frappe_ce_tour = True
            if not jusqua_mort and coups >= fois:
                break
            if fini(cb):
                break
        if fini(cb):
            break
        mort = vise is not None and not cb.combattants.get(vise, {}).get("vivant")
        if (jusqua_mort and mort) or (not jusqua_mort and coups >= fois):
            break
        if vise is None and not frappe_ce_tour:
            essais_vides += 1
            if essais_vides > attendre and not cibles(cb, quoi):
                raise echec(C.BOT, "cible_absente", "cible « {c} » absente du combat (attendu {n} tour(s))", c=quoi, n=attendre)
            if d.get("fuir") and not cibles(cb, quoi):
                bande = str(d.get("fuir_distance", "") or "")
                fenetre = tuple(int(x) for x in bande.split("-", 1)) if "-" in bande else None
                await fuir(cb, d["fuir"], fenetre)
        if tours >= tours_max:
            raise echec(C.BOT, "frapper_trop_long", "frapper {c} : pas fini en {n} tours ({k} coup(s))", c=quoi, n=tours, k=coups)
        await finir_tour(bot)
    ctx.setdefault("gestes_combat", []).append(X("trace_frapper", "frappé {c} : {k} coup(s) en {n} tour(s){m}", c=quoi, k=coups,
                                                 n=tours, m=X("trace_mort", ", cible morte") if vise is not None and
                                                 not cb.combattants.get(vise, {}).get("vivant") else ""))
    if coups == 0 and not fini(cb):
        raise echec(C.BOT, "aucun_coup", "frapper {c} : aucun coup possible (portée, PA, ligne de vue)", c=quoi)
    if coups and not fini(cb):
        # D1a-80 : laisser le serveur jouer les effets du dernier coup (poussée, retrait de PA…) avant le geste suivant
        # (un « abandon » envoyé dans la même milliseconde passait avant : défi « À son hypogée » jamais jugé, 21/11)
        await asyncio.sleep(float(G("frapper.apres_coup_s", 1.5)))
    if oui(d.get("finir_tour", "0")) and not fini(cb):
        await finir_tour(bot)


async def g_conduite(bot, d, ctx):
    """conduite [pas=<n>|tout|0] [fin=contact:<cible>|loin:<cible>] [frapper=1] [cible=<cible>] [tours=<max>] [exiger=1]
    Joue chacun de ses tours jusqu'à la fin du combat en tenant la règle : pas= nombre exact de pas par tour (Zombie :
    1, Nomade : tout, Statue : 0) ; fin= où finir son tour (Collant : contact:allie, Anachorète : loin:allie,
    Pusillanime raté : contact:ennemi, Enchaînemou raté : horsligne:ennemi) ; il frappe ce qu'il peut (cible=, défaut ennemi), d'où la règle le laisse.
    exiger=1 (faute voulue) : règle jamais tenue = 🤖 (le défi n'avait pas à rater)."""
    cb = bot.combat
    if fini(cb):
        raise echec(C.BOT, "pas_en_combat", "pas en combat")
    pas = d.get("pas")
    pas = None if pas in (None, "") else ("tout" if str(pas) == "tout" else int(pas))
    regle = d.get("fin") or None
    quoi = d.get("cible", "ennemi")
    frappe = str(d.get("frapper", "1")) != "0"
    tours_max = entier(d, "tours", int(G("conduite.tours_max", 40)))
    tenus, rates, tours = 0, 0, 0
    while not fini(cb) and tours < tours_max:
        if not await mon_tour(bot, bot.delai("tour_max_s", R("combat.tour_max_s", 120))):
            break
        tours += 1
        async def frapper_d_ici():
            # frapper d'ici, sans marcher (la règle tient la marche) ; avant de marcher : au contact, un tacle
            # prend les PA (vu le 21/11 : « taclé, perd 7 PA et 3 PM »)
            if not frappe:
                return
            for _ in range(8):
                faits = False
                for e in cibles(cb, quoi):
                    if await un_coup(cb, e, marcher=False):
                        faits = True
                        break
                if not faits or fini(cb):
                    break

        def frappe_de(c):
            return frappe and any(sort_pour(cb, c, e) for e in cibles(cb, quoi))
        # 0) frapper d'où l'on est
        await frapper_d_ici()
        if fini(cb):
            break
        # 1) la marche du tour : vers une case d'où l'on frappe et qui tient la règle (pas exacts, fin)
        if pas != 0:
            vus = cb.atteignables(pm_de(cb))
            longueur = {c: len(cb.chemin_vers(vus, c)) - 1 for c in vus}
            maxi = max(longueur.values()) if longueur else 0
            permises = [c for c in vus if pas is None or longueur[c] == (maxi if pas == "tout" else pas)]
            if permises:
                proche = cibles(cb, quoi)
                loin_de = cb.combattants[proche[0]]["case"] if proche else cb.ma_case()
                but = min(permises, key=lambda c: (not (case_ok(cb, c, regle) and frappe_de(c)), not frappe_de(c),
                                                    not case_ok(cb, c, regle), longueur[c] if pas is None else 0,
                                                    dist(c, loin_de)))
                if pas is None and not frappe_de(but) and not (regle and case_ok(cb, but, regle)):
                    but = min(permises, key=lambda c: (dist(c, loin_de), longueur[c]))     # se rapprocher
                if but != cb.ma_case():
                    await marcher_vers(cb, vus, but)
        # 2) frapper de la case d'arrivée
        await frapper_d_ici()
        if fini(cb):
            break
        # 3) finir le tour où la règle le veut (marche libre seulement)
        if regle and pas is None and not case_ok(cb, cb.ma_case(), regle):
            vus, but = choisir_case(cb, None, regle)
            if but is not None:
                await marcher_vers(cb, vus, but)
        if regle:
            if case_ok(cb, cb.ma_case(), regle):
                tenus += 1
            else:
                rates += 1
                cb.note(X("note_regle_ratee", "règle « {r} » pas tenue ce tour (case {c})", r=regle, c=cb.ma_case()))
        await finir_tour(bot)
    ctx.setdefault("gestes_combat", []).append(X("trace_conduite", "conduite pas={p} fin={f} : {n} tour(s), règle tenue {t}, ratée {r}",
                                                 p=pas, f=regle or "-", n=tours, t=tenus, r=rates))
    if regle and not tenus and oui(d.get("exiger", "0")):
        # la faute voulue (finir au contact…) n'a jamais pu être faite : le défi n'a pas à rater, ce n'est pas un KO
        raise echec(C.BOT, "faute_pas_faite", "règle « {r} » jamais tenue en {n} tour(s) : la faute voulue n'a pas eu lieu", r=regle, n=tours)
    if rates and not tenus:     # tenue au moins une fois : la faute ou la conduite voulue a eu lieu
        ctx.setdefault("avertissements", []).append(X("conduite_ratee", "la règle « {r} » n'a pas pu être tenue {n} fois", r=regle, n=rates))


async def g_invocation_sort(bot, d, ctx):
    """invocation-sort sort=<n°> (0 : de nouveau passer) — D1b-233 : à chaque tour de son invocation contrôlable
    (Osamodas…), elle lance ce sort sur l'ennemi le plus proche, puis passe ; sans ce geste, elle passe seulement."""
    cb = bot.combat
    cb.invoc_sort = entier(d, "sort") or None
    # D1b-235 : marche=1 : elle s'approche d'abord d'une case d'où le sort porte ; cible=<modèle> : l'ennemi visé
    # (sans cible : une invocation ennemie, sinon l'ennemi le plus proche)
    cb.invoc_marche = str(d.get("marche", "0")) in ("1", "oui", "true")
    cb.invoc_cible = entier(d, "cible", 0) or None
    ctx.setdefault("gestes_combat", []).append(X("trace_invocation_sort", "invocation : sort {s} à ses tours", s=cb.invoc_sort))


async def g_pret(bot, d, ctx):
    """pret — D1b-235 : un combat lancé par une réponse de PNJ (épreuve, quête) : au placement, le joueur se place et se
    déclare prêt, puis la main revient aux gestes suivants (sort, invoquer, fin-de-tour, finir) au premier tour du joueur."""
    cb = bot.combat
    if fini(cb):
        raise echec(C.BOT, "pas_en_combat", "pas en combat")
    await asyncio.sleep(1.0)
    await cb.placer()
    cb.pilote = True
    if not await mon_tour(bot):
        raise echec(C.BOT, "pas_mon_tour", "le tour du joueur ne vient pas")


async def g_invoquer(bot, d, ctx):
    """invoquer sort=<n°> [distance=<n>] [de=<cible>] [case=<n>] [attendre=oui|non]
    À son tour, passe d'abord les tours de la relance initiale du sort (D1b-233, sauf attendre=non), puis lance le sort
    d'invocation sur une case libre à n cases de la cible (de=, défaut ennemi), ou sur la case donnée ; marche s'il faut
    pour qu'elle soit à portée. Sans case possible, ou sort absent de la barre : 🤖."""
    cb = bot.combat
    if fini(cb):
        raise echec(C.BOT, "pas_en_combat", "pas en combat")
    if not await mon_tour(bot):
        raise echec(C.BOT, "pas_mon_tour", "le tour du joueur ne vient pas")
    sort = entier(d, "sort")
    grade = next((g for sp, g in cb.barre if sp == sort), None) or int(R("combat.grade_hors_barre", 6))
    s = cb.sorts.niveau(sort, grade)
    if not s:
        raise echec(C.BOT, "sort_inconnu", "sort {s} absent de SpellLevels", s=sort)
    await C.attendre_la_relance_initiale(bot, s, d)      # D1b-233 : relance initiale (Arbre de Vie, Sillage…)
    libres = set(cb.pisables()) - cb.occupees() - cb.obstacles()
    if d.get("case") not in (None, ""):
        voulues = {int(d["case"])} & libres
    else:
        n = entier(d, "distance", 1)
        autour = [cb.combattants[i]["case"] for i in cibles(cb, d.get("de", "ennemi"))[:1]]
        voulues = {c for c in libres if any(dist(c, x) == n for x in autour)}
    if not voulues:
        raise echec(C.BOT, "invoc_aucune_case", "aucune case libre pour l'invocation ({g})",
                    g=" ".join(f"{k}={v}" for k, v in d.items()))
    ici = cb.ma_case()
    bonnes = [c for c in voulues if cb.peut_viser(s, ici, c)]
    if not bonnes and pm_de(cb) > 0:
        vus = cb.atteignables(pm_de(cb))
        depuis = [(len(cb.chemin_vers(vus, v)), v, c) for v in vus for c in voulues if c != v and cb.peut_viser(s, v, c)]
        if depuis:
            _, v, _c = min(depuis)
            await marcher_vers(cb, vus, v)
            ici = cb.ma_case()
            bonnes = [c for c in voulues if c != ici and cb.peut_viser(s, ici, c)]
    if not bonnes:
        raise echec(C.BOT, "invoc_hors_portee", "sort {s} : aucune case voulue à portée", s=sort)
    case = min(bonnes, key=lambda c: dist(ici, c))
    if not await cb.lancer(s, 0, case, quoi=X("quoi_invoc", "geste invoquer")):
        # D1b-233 : même règle que le geste sort : un sort absent de la barre est une limite du bot (variante non choisie)
        if not any(sp == sort for sp, _ in cb.barre):
            raise echec(C.BOT, "invoc_absente", "sort {s} refusé : le personnage ne l'a pas dans sa barre ({b})",
                        s=sort, b=",".join(str(sp) for sp, _ in cb.barre[:12]))
        raise echec(C.VOIR, "invoc_refusee", "invocation {s} refusée par le serveur (case {c})", s=sort, c=case)
    cb.invocations += 1
    ctx.setdefault("gestes_combat", []).append(X("trace_invoquer", "invocation {s} case {c}", s=sort, c=case))


# ─── désenvoûtement (D1a-82, 3e tour, lot 1) ───────────────────────────────────────────────
# Aucun sort de classe n'a l'effet « Retire les envoûtements » (132) : en jeu, le désenvoûtement vient d'un monstre
# (Cuerbok et son Grito Desestabilizador sur ses ennemis, Cuerbok domesticado et son Plumero sur lui et ses alliés
# collés). Le geste pose ce qu'il faut désenvoûter, laisse jouer les monstres et lit le journal du serveur.

_desenv = {}


def _sorts_desenvoutement(bot):
    """{sort: (forme, rayon)} des sorts qui ont l'effet de désenvoûtement (réglage desenvouter.effet), lus dans la
    COPIE des bases de l'atelier (SpellLevels, lecture seule) ; forme et rayon : la zone de leur ligne 132."""
    cle = str(bot.atelier)
    if cle in _desenv:
        return _desenv[cle]
    import sqlite3
    effet = int(G("desenvouter.effet", 132))
    f = bot.atelier / "bases" / "world.db"
    out = {}
    with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True) as c:
        for sid, ej in c.execute("SELECT SpellId, EffectsJson FROM SpellLevels"):
            try:
                lignes = json.loads(ej or "[]")
            except ValueError:
                continue
            for e in lignes:
                if e.get("effectId") == effet:
                    z = e.get("zoneDescr") or {}
                    forme, rayon = chr(int(z.get("shape", 80) or 80)), int(z.get("param1", 0) or 0)
                    if forme == G("desenvouter.forme_point", "P"):
                        rayon = 0
                    avant = out.get(sid, (forme, -1))
                    if rayon > avant[1]:
                        out[sid] = (forme, rayon)
    _desenv[cle] = out
    return out


def _touche(forme, rayon, case_sort, case_cible):
    """La zone d'un sort lancé sur case_sort couvre-t-elle case_cible ? (croix « X » : en ligne seulement)."""
    if case_sort < 0 or case_cible < 0:
        return False
    if case_sort == case_cible:
        return True
    if dist(case_sort, case_cible) > rayon:
        return False
    return forme not in str(G("desenvouter.formes_en_ligne", "X")) or C.combat_mod.en_ligne(case_sort, case_cible)


def _lancers(texte):
    """Les lancers des monstres lus au journal : (lanceur, sort, cible, case), ligne [IA] de MonsterAi.cs."""
    import re
    motif = G("desenvouter.motif_lancer", r"\[IA\] (-?\d+) lance (\d+) sur (-?\d+) \(case (\d+)\)")
    return [(int(a), int(b), int(c), int(d)) for a, b, c, d in re.findall(motif, texte)]


async def _une_ronde(bot):
    """Passe son tour et note qui joue ensuite jusqu'à son tour suivant : les combattants, dans l'ordre de jeu."""
    cb = bot.combat
    moi = cb.moi()
    await finir_tour(bot)
    vus, dernier = [], moi
    fin = time.monotonic() + float(G("desenvouter.ronde_max_s", 180))
    pas = float(G("desenvouter.pas_s", 0.05))
    while time.monotonic() < fin and not fini(cb):
        t = cb.tour_de
        if t != dernier and t != moi and t not in vus:
            vus.append(t)
        dernier = t
        if t == moi and cb.mon_tour.is_set():
            break
        await asyncio.sleep(pas)
    return vus


def _vivant(cb, i):
    return cb.combattants.get(i, {}).get("vivant") and cb.combattants.get(i, {}).get("case", -1) >= 0


def _choisir_apres(cb, ordre, par):
    """Cible « apres:<modèle> » : l'ennemi qui joue après un monstre de ce modèle (lui-même joue après le joueur), le
    plus près de ce désenvoûteur d'abord ; ainsi le désenvoûtement passe avant le premier tour de la cible."""
    moi = cb.moi()
    mien = cb.equipe_de(moi)
    choix = []
    for k, t in enumerate(ordre):
        if k == 0 or not _vivant(cb, t) or cb.equipe_de(t) == mien:
            continue
        avant = [x for x in ordre[:k] if _vivant(cb, x) and cb.equipe_de(x) != mien
                 and (par is None or cb.combattants[x].get("modele") == par)]
        if avant:
            dmin = min(dist(cb.combattants[x]["case"], cb.combattants[t]["case"]) for x in avant)
            choix.append((dmin, k, t))
    return min(choix)[2] if choix else None


async def _coller(bot, qui, voisins_de):
    """D1a-86 : pose « qui » au contact (4 directions) d'un des combattants voisins_de, par la commande du staff
    .placer (serveur V258, réglage essai.ouvert), pendant le tour du joueur. Vrai dès que le serveur l'a déplacé (la
    téléportation jwe 4 met à jour sa case) ; chaque case libre et marchable est essayée au plus une fois."""
    cb = bot.combat
    commande = str(G("desenvouter.commande_placer", ".placer {qui} {case}"))
    pis, occ = cb.pisables(), cb.occupees()
    essais = 0
    for x in voisins_de:
        cx = cb.combattants[x]["case"]
        libres = [v for v in C.combat_mod.voisins4(cx) if v not in occ and (not pis or v in pis)]
        for v in libres:
            if essais >= int(G("desenvouter.placer_essais", 6)):
                break
            essais += 1
            if await _poser(bot, qui, [v]):
                cb.note(X("note_colle", "{c} posé sur la case {v}, au contact de {x} (case {k}), par {cmd}",
                          c=qui, v=v, x=x, k=cx, cmd=commande.split(" ")[0]))
                return x
    cb.note(X("note_pas_colle", "{c} n'a pas pu être posé au contact de {x} ({n} essai(s))",
              c=qui, x=", ".join(str(x) for x in voisins_de), n=essais))
    return None


async def g_placer(bot, d, ctx):
    """placer [qui=moi|<n°>|<cible>] (case=<n> | contact=<cible>)
    D1a-86 : pendant le tour du joueur, pose un combattant (moi par défaut ; sinon un n° de combattant, ou la 1re cible
    que désigne « qui », voir cibles) sur une case, ou au contact (4 directions) de la 1re cible de « contact », par la
    commande du staff .placer (serveur V258, réglage essai.ouvert). Refusé ou jamais vu : 🤖."""
    cb = bot.combat
    if fini(cb):
        raise echec(C.BOT, "pas_en_combat", "pas en combat")
    if not await mon_tour(bot):
        raise echec(C.BOT, "pas_mon_tour", "le tour du joueur ne vient pas")
    q = str(d.get("qui", "moi"))
    if q == "moi":
        qui = cb.moi()
    elif q.lstrip("-").isdigit():
        qui = int(q)
    else:
        liste = cibles(cb, q)
        if not liste:
            raise echec(C.BOT, "cible_absente", "cible « {c} » absente du combat (attendu {n} tour(s))", c=q, n=0)
        qui = liste[0]
    if "case" in d:
        ok = await _poser(bot, qui, [int(d["case"])])
    else:
        quoi = str(d.get("contact", "ennemi"))
        liste = cibles(cb, quoi)
        if not liste:
            raise echec(C.BOT, "cible_absente", "cible « {c} » absente du combat (attendu {n} tour(s))", c=quoi, n=0)
        ok = await _coller(bot, qui, liste[:1]) is not None
    if not ok:
        raise echec(C.BOT, "placer_rate", "« {g} » : {c} n'a pas été posé (refus du serveur ou aucune case libre)",
                    g="placer", c=qui)
    ctx.setdefault("gestes_combat", []).append(X("trace_placer", "{c} posé sur la case {k}", c=qui,
                                                 k=cb.combattants.get(qui, {}).get("case")))


async def _poser(bot, qui, cases):
    """Essaie .placer qui <case> pour chaque case, dans l'ordre ; vrai dès que le serveur l'a déplacé (jwe 4)."""
    cb = bot.combat
    commande = str(G("desenvouter.commande_placer", ".placer {qui} {case}"))
    attente = float(G("desenvouter.placer_attente_s", 3.0))
    pas = float(G("desenvouter.pas_s", 0.05))
    for v in cases[:int(G("desenvouter.placer_essais", 6))]:
        await bot.commande(commande.format(qui=qui, case=v))
        fin = time.monotonic() + attente
        while time.monotonic() < fin and cb.combattants.get(qui, {}).get("case") != v:
            await asyncio.sleep(pas)
        if cb.combattants.get(qui, {}).get("case") == v:
            return True
    return False


async def g_desenvouter(bot, d, ctx):
    """desenvouter [cible=moi|ennemi[:<modèle>]|apres:<modèle>] [sort=<n°>] [par=<modèle>] [tours=6] [rayon=1 ligne=1] [absent="<motif>"] [coller=1 [imposer=<sort>]]
    Le désenvoûtement d'un monstre, joué comme en jeu : à son tour, le joueur lance (sort=) l'envoûtement à retirer sur
    la cible (moi : un bonus sur soi ; apres:<m> : l'ennemi qui joue juste après un monstre de modèle m, qui le
    désenvoûtera avant son tour ; ordre de jeu lu dans le jxe du serveur dès le placement, sinon après une ronde
    regardée), puis passe ses tours (tours= au plus) jusqu'à ce que le journal
    du serveur montre un sort à effet de désenvoûtement (SpellLevels de la copie) qui touche la cible (par= : lancé
    par un monstre de ce modèle). absent= : après ce désenvoûtement, le motif ne doit plus paraître au journal
    jusqu'à la fin du tour suivant de la cible, sinon ❌ (le poison est resté). Rien vu : 🤖.
    D1a-86 : coller=1 (apres:) pose la cible au contact du monstre qui joue avant elle par .placer (serveur V258) quand
    elle n'est pas dans sa zone ; imposer=<sort> : ce désenvoûteur lance ce sort sur lui-même au début de son tour
    (.fairelancer), avant de marcher."""
    import re
    cb = bot.combat
    if fini(cb):
        raise echec(C.BOT, "pas_en_combat", "pas en combat")
    if not await mon_tour(bot):
        raise echec(C.BOT, "pas_mon_tour", "le tour du joueur ne vient pas")
    sorts = _sorts_desenvoutement(bot)
    if not sorts:
        raise echec(C.BOT, "desenv_sans_sort", "aucun sort de désenvoûtement (effet {e}) dans la copie des bases",
                    e=G("desenvouter.effet", 132))
    quoi = str(d.get("cible", "moi"))
    par = entier(d, "par")
    sort = entier(d, "sort")
    tours_max = entier(d, "tours", int(G("desenvouter.tours_max", 6)))
    absent = d.get("absent")
    coller = oui(d.get("coller", G("desenvouter.coller_defaut", "0")))
    imposer = entier(d, "imposer")
    moi = cb.moi()
    # 1) la cible
    if quoi.startswith("apres:"):
        # une ronde regardée pour l'ordre de jeu ; puis, à chaque tour du joueur, la cible n'est prise que si elle est
        # dans la zone du désenvoûtement de celui qui joue avant elle (rayon=, croix « X » : en ligne), sinon une
        # ronde de plus (tours= au plus)
        par = par or int(quoi.split(":", 1)[1])
        rayon = entier(d, "rayon", int(G("desenvouter.rayon_defaut", 1)))
        en_ligne = oui(d.get("ligne", G("desenvouter.ligne_defaut", "1")))
        cible, essais = None, 0
        # D1a-82 5e tour : au 1er tour, l'ordre envoyé par le serveur (jxe) dès le placement, sans perdre une ronde
        # (les monstres collés au départ s'écartent pendant la ronde regardée)
        ordre = _ordre_apres_moi(cb) if oui(str(G("desenvouter.ordre_du_serveur", "1"))) else []
        while cible is None:
            if ordre and essais == 0:
                cb.note(X("note_ordre_serveur", "ordre de jeu du serveur (placement) après le joueur : {o}",
                          o=", ".join(str(x) for x in ordre)))
            else:
                ordre = await _une_ronde(bot)
                cb.note(X("note_ordre", "ordre de jeu après le joueur : {o}", o=", ".join(str(x) for x in ordre)))
            essais += 1
            if fini(cb) or not await mon_tour(bot):
                raise echec(C.BOT, "pas_mon_tour", "le tour du joueur ne vient pas")
            t = _choisir_apres(cb, ordre, par)
            if t is None:
                raise echec(C.BOT, "desenv_pas_d_ordre", "aucun ennemi ne joue après un monstre {m} (ordre : {o})", m=par,
                            o=", ".join(str(x) for x in ordre))
            k = ordre.index(t)
            ct = cb.combattants[t]["case"]
            if any(_vivant(cb, x) and cb.combattants[x].get("modele") == par
                   and _touche("X" if en_ligne else "C", rayon, cb.combattants[x]["case"], ct) for x in ordre[:k]):
                cible = t
            elif coller and (colle := await _coller(bot, t, [x for x in ordre[:k] if _vivant(cb, x)
                                                            and cb.combattants[x].get("modele") == par])) is not None:
                cible = t
                if imposer:
                    # D1a-86 : le désenvoûteur lance son sort au début de son tour, avant de marcher (.fairelancer, V253)
                    await bot.commande(str(G("desenvouter.commande_imposer", ".fairelancer {m} {s} {c}"))
                                       .format(m=colle, s=imposer, c=colle))
                    cb.note(X("note_impose", "sort {s} imposé à {m} (sur lui-même)", s=imposer, m=colle))
            elif essais >= tours_max:
                raise echec(C.BOT, "desenv_loin", "{c} jamais dans la zone d'un monstre {m} qui joue avant lui ({n} ronde(s))",
                            c=t, m=par, n=essais)
    elif quoi == "moi":
        cible = moi
    else:
        liste = cibles(cb, quoi)
        if not liste:
            raise echec(C.BOT, "cible_absente", "cible « {c} » absente du combat (attendu {n} tour(s))", c=quoi, n=0)
        cible = liste[0]
    depart = C.taille_journal(bot)
    # 2) l'envoûtement à retirer
    if sort:
        if not await un_coup(cb, cible, sort):
            raise echec(C.BOT, "desenv_sort_refuse", "sort {s} sur {c} : pas lancé (portée, PA ou refus du serveur)", s=sort, c=cible)
        await asyncio.sleep(float(G("desenvouter.apres_sort_s", 1.0)))
    # 3) laisser jouer les monstres jusqu'au désenvoûtement
    vu, tours, deja_joue = None, 0, False
    pas = float(G("desenvouter.pas_s", 0.05))
    await finir_tour(bot)
    fin = time.monotonic() + float(G("desenvouter.attente_max_s", 600))
    while vu is None and not fini(cb) and time.monotonic() < fin:
        case_cible = cb.combattants.get(cible, {}).get("case", -1)
        for lanceur, s, qui, case in _lancers(C.journal_depuis(bot, depart)):
            if s in sorts and (par is None or cb.combattants.get(lanceur, {}).get("modele") == par) \
                    and (qui == cible or _touche(sorts[s][0], sorts[s][1], case, case_cible)):
                vu = (lanceur, s, qui, case)
                break
        if vu is not None:
            break
        if cible != moi and cb.tour_de == cible:
            deja_joue = True
            if quoi.startswith("apres:"):
                raise echec(C.BOT, "desenv_trop_tard", "{c} commence son tour sans avoir été désenvoûté (désenvoûteur {m})",
                            c=cible, m=par)
        if cb.tour_de == moi and cb.mon_tour.is_set():
            tours += 1
            if tours >= tours_max:
                break
            await finir_tour(bot)
        await asyncio.sleep(pas)
    if vu is None:
        raise echec(C.BOT, "desenv_rien", "aucun désenvoûtement de {c} vu en {n} tour(s) du joueur{m}", c=cible, n=tours,
                    m=X("desenv_par", " (par le monstre {p})", p=par) if par else "")
    ctx.setdefault("gestes_combat", []).append(X("trace_desenvouter", "{c} désenvoûté par {l} (sort {s}, case {k})",
                                                 c=cible, l=vu[0], s=vu[1], k=vu[3]))
    cb.note(X("note_desenvoute", "désenvoûtement vu : {l} lance {s} (case {k}), cible {c}", l=vu[0], s=vu[1], k=vu[3], c=cible))
    # 4) l'envoûtement est-il bien parti ? (absent=) : jusqu'à la fin du tour suivant de la cible
    if absent and cible != moi:
        apres = C.taille_journal(bot)
        fin = time.monotonic() + float(G("desenvouter.attente_max_s", 600))
        commence = False
        while not fini(cb) and time.monotonic() < fin:
            if cb.tour_de == cible:
                commence = True
            elif commence:
                break
            if cb.tour_de == moi and cb.mon_tour.is_set():
                await finir_tour(bot)
            await asyncio.sleep(pas)
        await asyncio.sleep(float(G("desenvouter.apres_tour_s", 1.0)))
        if re.search(str(absent), C.journal_depuis(bot, apres)):
            raise echec(C.KO, "desenv_reste", "« {a} » encore au journal après le désenvoûtement de {c}", a=absent, c=cible)
    if deja_joue:
        cb.note(X("note_deja_joue", "{c} a joué avant d'être désenvoûté", c=cible))


# ─── branchement ───────────────────────────────────────────────────────────────────────────

def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES (appelé par gestes_plus.gestes)."""
    global C
    import sys
    C = campagne
    relire()
    brancher_combat(campagne.combat_mod)
    gp = sys.modules.get("gestes_plus")
    if gp is not None and hasattr(gp, "AVEC_GUILLEMETS"):
        gp.AVEC_GUILLEMETS.add("desenvouter")      # absent="… du sort 12907" (espaces)
    return {"invocation-sort": (g_invocation_sort, "sort"),
            "deplacer": (g_deplacer, "case"), "frapper": (g_frapper, "cible"),
            "conduite": (g_conduite, "pas"), "invoquer": (g_invoquer, "sort"),
            "desenvouter": (g_desenvouter, "cible"), "placer": (g_placer, "qui"), "pret": (g_pret, "s")}
