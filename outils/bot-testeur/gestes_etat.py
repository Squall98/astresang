"""Geste de campagne `poser-etat` (étape D1a-89, demande de D1a-90) : mettre un état sur soi, le lanceur, pour qu'un sort
qui l'exige puisse partir (les masques de Zobal, le porté du Pandawa…).

    poser-etat etat=<n°> [sort=<n°>] [cible=moi|ennemi|allie|invocation|case:<n>] [tours=6] [si_absent=bot|a-voir|ok]

À son tour, le bot le fait comme un joueur : il lance un sort de sa barre qui pose cet état sur son lanceur (effet 950,
lu dans SpellLevels, sous-sorts compris ; l'état 3 « porteur » vient aussi de l'effet 50), puis vérifie que le serveur l'a
annoncé sur lui (jxm) ; porter (effet 50) n'a pas d'annonce d'état : le sort parti suffit. Déjà sur lui : rien à faire. Hors de portée (porter se fait
au contact) : il s'approche, tour après tour (tours=). Aucun sort de sa barre ne le pose (un état de monstre, une variante
pas choisie : geste `variante`) : 🤖, jamais ❌. Aucune écriture en base, aucune commande du staff.

Branché par `autres_gestes` de gestes_plus.py. Réglages et textes : `gestes_etat.json` à côté (« reglages », « textes »),
puis reglages.json `campagne.gestes_etat.*`, puis la valeur de repli du code.
"""
import asyncio
import json
import sqlite3
import time

import carte
from config import ICI, R, T

C = None            # le module campagne, donné par gestes()
_FICHIER = ICI / "gestes_etat.json"
_donnees = {}


def relire():
    global _donnees
    try:
        _donnees = json.loads(_FICHIER.read_text("utf-8"))
    except (OSError, ValueError):
        _donnees = {}


def G(cle, repli):
    v = _donnees.get("reglages", {}).get(cle)
    return R("campagne.gestes_etat." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _donnees.get("textes", {}).get(cle)
    if not isinstance(v, str):
        return T("gestes_etat." + cle, repli, **valeurs)
    try:
        return v.format(**valeurs) if valeurs else v
    except (KeyError, IndexError, ValueError):
        return v


def porte(bot, sort):
    """Ce sort porte sa cible (effet 50) : l'état « porteur » est alors tenu par le serveur, sans envoûtement annoncé."""
    c = sqlite3.connect(f"file:{(bot.atelier / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True, timeout=5)
    try:
        for (effets,) in c.execute("select EffectsJson from SpellLevels where SpellId=?", (sort,)):
            if any(e.get("effectId") in G("effets_porter", [50]) for e in json.loads(effets or "[]")):
                return True
        return False
    finally:
        c.close()


def a_l_etat(cb, etat):
    return any(q == cb.moi() and e == etat for (q, _), e in cb.etats.items())


def pose_l_etat(c, sort, grade, etat, profondeur=0, sous_condition=False):
    """Ce sort, à ce grade, met-il cet état sur celui qui le lance ? sous_condition : aussi par une ligne qui attend un
    déclencheur (le Téléfrag du Xélor : il faut une cible)."""
    r = c.execute("select EffectsJson from SpellLevels where SpellId=? and Grade<=? order by Grade desc limit 1",
                  (sort, max(1, grade))).fetchone()
    try:
        effets = json.loads(r[0] or "[]") if r else []
    except ValueError:
        return False
    for e in effets:
        if not sous_condition and str(e.get("triggers", "I")) != "I":
            continue
        n, masque = e.get("effectId"), {t.strip() for t in str(e.get("targetMask", "")).split(",")}
        if n == G("effet_etat", 950) and e.get("value") == etat and masque & {"C", "c", "a"}:
            return True
        if n in G("effets_porter", [50]) and etat == G("etat_porteur", 3):
            return True
        if n in G("effets_sous_sort", [1160, 792, 2160, 2794]) and profondeur < int(G("profondeur", 4)):
            if pose_l_etat(c, e.get("diceNum") or 0, e.get("diceSide") or 1, etat, profondeur + 1, sous_condition):
                return True
    return False


def candidats(bot, etat, voulu=None):
    """(coût, sort, cibles à essayer) des sorts de la barre qui posent l'état sur le lanceur, le moins cher d'abord."""
    c = sqlite3.connect(f"file:{(bot.atelier / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True, timeout=5)
    out = []
    try:
        for sort, grade in bot.combat.barre:
            if not sort or (voulu and sort != voulu):
                continue
            sur = bool(voulu) or pose_l_etat(c, sort, grade, etat)
            if not sur and not pose_l_etat(c, sort, grade, etat, sous_condition=True):
                continue
            r = c.execute("select APCost, MinRange, NeedFreeCell from SpellLevels where SpellId=? and Grade<=? "
                          "order by Grade desc limit 1", (sort, max(1, grade))).fetchone()
            if not r:
                continue
            cibles = [] if r[2] else ["ennemi", "allie"]
            if not r[1]:
                cibles.insert(0, "moi")
            if r[2]:
                cibles.append("case")
            out.append(((0 if sur else 100) + (r[0] or 0), sort, cibles))     # les sûrs d'abord
    finally:
        c.close()
    return sorted(out, key=lambda o: o[0])


def case_libre(cb, sort):
    grade = next((g for s, g in cb.barre if s == sort), 1)
    s = cb.sorts.niveau(sort, grade)
    ici, prises = cb.ma_case(), cb.occupees() | cb.obstacles()
    cases = sorted(c for c in cb.pisables() if c not in prises and cb.peut_viser(s, ici, c))
    return f"case:{cases[0]}" if cases else None


async def g_poser_etat(bot, d, ctx):
    cb = bot.combat
    etat = C.entier(d, "etat")
    if not etat:
        raise C.EchecGeste(C.BOT, X("sans_etat", "poser-etat : etat= manquant"))
    if not cb.actif:
        raise C.EchecGeste(C.BOT, X("pas_en_combat", "poser-etat : pas en combat"))
    if a_l_etat(cb, etat):
        ctx["mode"] = X("deja", "état {e} déjà sur le lanceur", e=etat)
        return
    if not await C.attendre_mon_tour(bot):
        raise C.EchecGeste(C.BOT, X("pas_mon_tour", "poser-etat : le tour du joueur ne vient pas"))
    si_absent = str(d.get("si_absent", C.BOT))
    si_absent = si_absent if si_absent in C.GRAVITE else C.BOT
    choix = candidats(bot, etat, C.entier(d, "sort", 0))
    essais, reste = [], max(1, int(d.get("tours", G("tours", 6))))
    while choix and reste > 0:
        reste -= 1
        essais, parti = await essayer(bot, d, ctx, etat, choix)
        if parti is True:
            return
        if parti or reste <= 0 or not await approcher(bot):
            break
    if si_absent == C.OK:
        return
    if not choix:
        raise C.EchecGeste(si_absent, X("aucun_sort", "aucun sort de la barre ne pose l'état {e} sur le lanceur", e=etat))
    raise C.EchecGeste(si_absent, X("pas_pose", "état {e} pas posé ({t})", e=etat, t=" ; ".join(essais)[:400]))


async def approcher(bot):
    """Un tour de marche vers l'ennemi le plus proche, puis le tour suivant."""
    cb = bot.combat
    ennemis = [cb.combattants[e]["case"] for e in cb.ennemis()]
    if not ennemis or cb.ma_case() < 0:
        return False
    vus = cb.atteignables(int(cb.combattants.get(cb.moi(), {}).get("pm", 0)))
    ecart = lambda c: min(abs(a - b) + abs(p - q) for e in ennemis for (a, p), (b, q) in [(carte._POS[c], carte._POS[e])])
    but = min(vus, key=lambda c: (ecart(c), len(cb.chemin_vers(vus, c))))
    if but != cb.ma_case():
        await cb.marcher(cb.chemin_vers(vus, but))
    cb.mon_tour.clear()
    await bot.envoyer("jxy")
    await asyncio.sleep(R("combat.apres_fin_de_tour_s", 0.5))
    return bool(await C.attendre_mon_tour(bot))


async def essayer(bot, d, ctx, etat, choix):
    """(essais ratés, vrai : posé | « parti » : un sort est parti sans le poser | None)."""
    cb = bot.combat
    essais, parti = [], None
    for _, sort, cibles in choix:
        for cible in [str(d["cible"])] if d.get("cible") else cibles:
            if cible == "case":
                cible = case_libre(cb, sort)
                if cible is None:
                    continue
            try:
                await C.GESTES["sort"][0](bot, {"sort": sort, "cible": cible}, ctx)
            except C.EchecGeste as e:
                essais.append(f"{sort}/{cible} : {e.detail}")
                continue
            sans_annonce = etat == G("etat_porteur", 3) and porte(bot, sort)
            fin = time.monotonic() + float(G("annonce_s", 3))
            while not sans_annonce and not a_l_etat(cb, etat) and time.monotonic() < fin:
                await asyncio.sleep(R("pauses.gestes_etat.poser_etat_1", 0.1))
            if sans_annonce or a_l_etat(cb, etat):
                ctx["mode"] = X("pose", "état {e} posé sur le lanceur par le sort {s} ({c})", e=etat, s=sort, c=cible)
                ctx.setdefault("etats_poses", []).append({"etat": etat, "sort": sort, "cible": cible})
                cb.note(ctx["mode"])
                return essais, True
            essais.append(f"{sort}/{cible} : " + X("pas_annonce", "lancé, état pas annoncé"))
            parti = "parti"
            break           # le sort est parti : un autre sort, pas une autre cible du même
    return essais, parti


def gestes(campagne):
    global C
    C = campagne
    relire()
    return {"poser-etat": (g_poser_etat, "etat")}
