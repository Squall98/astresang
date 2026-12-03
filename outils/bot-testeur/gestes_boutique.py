"""La boutique d'un marchand PNJ (étape D1b-250) : ouvrir « Acheter », lire le catalogue envoyé, acheter un objet et
vérifier en base que le prix est débité (kamas ou monnaie du marchand) et que l'objet arrive au sac.

Geste : `boutique pnj=<n° du PNJ> [action=1|11] [rang=<n>|case=<n>] [acheter=1] [objet=<n°>|moins-cher|premier]
[vide=ko|ok]`
- marche à côté du PNJ de la carte, envoie le clic « Acheter » (iov { f1 action, f2 carte, f3 acteur }) et attend le
  catalogue (kbd : f1 lignes { f1 objet, f3 { f2 prix } }, f2 acteur, f3 monnaie) ; un texte à la place (boutique
  vide ou masquée) = ❌ (vide=ok pour l'attendre) ;
- un prix absent ou à 0 dans le catalogue = ❌ (règle : pas de prix à 0 kama) ; zero=ok le permet (montures de la
  salle de bêta fermée, D1a-49) ;
- acheter=1 : achète 1 exemplaire (kea { f1 objet, f2 1 }) de l'objet le moins cher (ou objet=) ; la monnaie manquante
  est donnée avant par le staff (.item <monnaie> <prix>, .kamas <n>) et notée en aide ; attend ivf / ivj / iua ; puis
  relit la copie des bases : kamas (ou pile de monnaie) baissés du prix exact, objet +1 au sac. Sinon ❌.
- ferme la boutique (kla) à la fin.

Messages lus dans le code de Astresang (V3xx) : NpcHandler.InteractAsync / OpenShopAsync / BuyAsync,
ConnectionProtocol.BuildShop. Réglages et textes : gestes_boutique.json (« reglages », « textes »), sinon le repli du code.
Branché par gestes_plus.gestes() (fichiers gestes_*.py du dossier), sans toucher à campagne.py ni bot.py.
"""
import asyncio
import json
import sqlite3
import time

import carte
import proto
from config import ICI

C = None
GP = None
_FICHIER = ICI / "gestes_boutique.json"
_donnees = {}


def relire():
    global _donnees
    try:
        _donnees = json.loads(_FICHIER.read_text("utf-8"))
    except (OSError, ValueError):
        _donnees = {}


def G(cle, repli):
    return _donnees.get("reglages", {}).get(cle, repli)


def X(cle, repli, **v):
    t = _donnees.get("textes", {}).get(cle, repli)
    try:
        return t.format(**v)
    except (KeyError, IndexError, ValueError):
        return repli.format(**v)


def echec(verdict, cle, repli, **v):
    return C.EchecGeste(verdict, X(cle, repli, **v))


def lire(bot, requete, valeurs=()):
    f = bot.atelier / "bases" / "world.db"
    with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
        return c.execute(requete, valeurs).fetchone()


def perso(bot):
    return int(bot.perso_choisi or bot.perso)


def kamas(bot):
    r = lire(bot, "SELECT Kamas FROM Characters WHERE Id=?", (perso(bot),))
    return int(r[0]) if r else 0


def quantite(bot, gid):
    r = lire(bot, "SELECT COALESCE(SUM(Quantity),0) FROM CharacterItems WHERE CharacterId=? AND Gid=? AND Position=?",
             (perso(bot), int(gid), int(G("position_sac", 63))))
    return int(r[0]) if r else 0


async def relire_jusqua(f, attendu, delai):
    fin = time.monotonic() + delai
    v = f()
    while v != attendu and time.monotonic() < fin:
        await asyncio.sleep(0.25)
        v = f()
    return v


def catalogue(kbd):
    lignes = []
    for e in proto.tous(kbd, 1, 2):
        sous = proto.premier(e, 3, 2, b"")
        lignes.append({"objet": proto.premier(e, 1, 0, 0), "prix": proto.premier(sous, 2, 0, 0)})
    return lignes, proto.premier(kbd, 3, 0, 0)


async def g_boutique(bot, d, ctx):
    pnj = int(d.get("pnj"))
    action = int(d.get("action", 1))
    rang, sur_case = d.get("rang"), d.get("case")
    acteur = GP.pnj_de(bot, pnj, int(rang) if rang is not None else None, int(sur_case) if sur_case is not None else None)
    if acteur is None:
        raise echec(C.KO, "pnj_absent", "PNJ {p} absent de la carte {c} (PNJ vus : {v})", p=pnj, c=bot.carte,
                    v=sorted(set(bot.pnj.values())) or "aucun")
    case = bot.acteurs.get(acteur, -1)
    if case >= 0 and carte.distance(bot.case, case) > 1:
        if await bot.marcher_a_cote(case) is None:
            await bot.marcher_au_plus_pres(case)

    GP.ecouter(bot, "kbd", "ivf", "ivj", "iua", "khd")
    bot.vider_evenements()
    await bot.envoyer("iov", proto.Pb().var(1, action).var(2, int(bot.carte)).var(3, acteur).fin())
    ev = await bot.attendre(lambda e: e[0] in ("kbd", "texte"), float(G("reponse_s", 5)))
    vide_ok = str(d.get("vide", "ko")) == "ok"
    if ev is None:
        raise echec(C.KO, "sans_reponse", "« Acheter » (action {a}) du PNJ {p} : aucune réponse du serveur", a=action, p=pnj)
    if ev[0] == "texte":
        if vide_ok:
            ctx["mode"] = X("mode_vide", "boutique vide, le serveur le dit : {t}", t=ev[1])
            return
        raise echec(C.KO, "catalogue_vide", "« Acheter » (action {a}) du PNJ {p} : pas de catalogue, le serveur dit « {t} »",
                    a=action, p=pnj, t=ev[1])
    lignes, monnaie = catalogue(ev[1])
    info = {"pnj": pnj, "action": action, "acteur": acteur, "objets": len(lignes), "monnaie": monnaie or "kamas",
            "catalogue": lignes[:int(G("lignes_notees", 60))]}
    ctx["boutique"] = info
    if not lignes:
        raise echec(C.KO, "kbd_vide", "PNJ {p} : catalogue envoyé sans aucune ligne", p=pnj)
    zero = [x["objet"] for x in lignes if x["prix"] <= 0]
    if zero and str(d.get("zero", "ko")) != "ok":
        raise echec(C.KO, "prix_zero", "PNJ {p} : {n} objet(s) à 0 au catalogue ({z})", p=pnj, n=len(zero), z=zero[:10])
    resume = X("mode_catalogue", "catalogue de {n} objet(s) payé en {m}", n=len(lignes), m=monnaie or "kamas")
    if zero:
        resume += X("mode_zero", " ({z} à 0, permis par zero=ok)", z=len(zero))

    if str(d.get("acheter", "1")) in ("1", "oui", "true"):
        choix = str(d.get("objet", G("objet", "moins-cher")))
        if choix == "premier":
            ligne = lignes[0]
        elif choix == "moins-cher":
            ligne = min(lignes, key=lambda x: x["prix"])
            if zero:
                info["prix_zero"] = len(zero)
        else:
            ligne = next((x for x in lignes if x["objet"] == int(choix)), None)
            if ligne is None:
                raise echec(C.KO, "objet_absent", "PNJ {p} : l'objet {o} n'est pas au catalogue", p=pnj, o=choix)
        gid, prix = ligne["objet"], ligne["prix"]
        aides = []
        if monnaie:
            avant_m = quantite(bot, monnaie)
            if avant_m < prix:
                await bot.commande(G("commande_objet", ".item {objet} {quantite}").format(objet=monnaie, quantite=prix - avant_m))
                avant_m = await relire_jusqua(lambda: quantite(bot, monnaie), prix, float(G("base_s", 4)))
                aides.append(f"staff : .item {monnaie} {prix}")
                if avant_m < prix:
                    raise echec(C.BOT, "monnaie_pas_donnee", "monnaie {m} pas donnée par le staff ({q}/{p})", m=monnaie, q=avant_m, p=prix)
        else:
            if kamas(bot) < prix:
                await bot.commande(G("commande_kamas", ".kamas {n}").format(n=prix))
                await asyncio.sleep(1.5)
                aides.append(f"staff : .kamas {prix}")
        avant_k, avant_o = kamas(bot), quantite(bot, gid)
        avant_m = quantite(bot, monnaie) if monnaie else None
        bot.vider_evenements()
        await bot.envoyer("kea", proto.Pb().var(1, gid).var(2, 1).fin())
        ev = await bot.attendre(lambda e: e[0] in ("ivf", "ivj", "iua"), float(G("reponse_s", 5)))
        await asyncio.sleep(float(G("apres_achat_s", 0.8)))
        if ev is None:
            raise echec(C.KO, "achat_sans_reponse", "PNJ {p} : achat de l'objet {o} ({x}) sans réponse ; serveur : {t}",
                        p=pnj, o=gid, x=prix, t=" | ".join(bot.messages[-2:]) or "rien")
        apres_o = await relire_jusqua(lambda: quantite(bot, gid), avant_o + 1, float(G("base_s", 4)))
        info["achat"] = {"objet": gid, "prix": prix, "objet_avant": avant_o, "objet_apres": apres_o, "aides": aides}
        if apres_o != avant_o + 1:
            raise echec(C.KO, "objet_pas_au_sac", "PNJ {p} : objet {o} acheté mais sac {a} -> {b}", p=pnj, o=gid, a=avant_o, b=apres_o)
        if monnaie:
            apres_m = await relire_jusqua(lambda: quantite(bot, monnaie), avant_m - prix, float(G("base_s", 4)))
            info["achat"].update({"monnaie_avant": avant_m, "monnaie_apres": apres_m})
            if apres_m != avant_m - prix:
                raise echec(C.KO, "monnaie_pas_debitee", "PNJ {p} : monnaie {m} {a} -> {b} pour un prix de {x}",
                            p=pnj, m=monnaie, a=avant_m, b=apres_m, x=prix)
            paye = f"{prix} × {monnaie} ({avant_m} -> {apres_m})"
        else:
            apres_k = await relire_jusqua(lambda: kamas(bot), avant_k - prix, float(G("base_s", 4)))
            info["achat"].update({"kamas_avant": avant_k, "kamas_apres": apres_k})
            if apres_k != avant_k - prix:
                raise echec(C.KO, "kamas_pas_debites", "PNJ {p} : kamas {a} -> {b} pour un prix de {x}", p=pnj, a=avant_k, b=apres_k, x=prix)
            paye = f"{prix} kamas ({avant_k} -> {apres_k})"
        resume += X("mode_achat", " ; objet {o} acheté pour {x}, sac {a} -> {b}", o=gid, x=paye, a=avant_o, b=apres_o)
        if aides:
            resume += " ; " + ", ".join(aides)
    bot.vider_evenements()
    await bot.envoyer("kla", b"")
    await asyncio.sleep(float(G("apres_fermeture_s", 0.5)))
    ctx["mode"] = resume


def gestes(campagne):
    global C, GP
    import sys
    C = campagne
    GP = sys.modules["gestes_plus"]
    relire()
    return {"boutique": (g_boutique, "pnj")}
