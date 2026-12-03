"""Jouer en compte normal, sans une commande du staff (étape D1a-89, lot J20) : le personnage neuf se déplace et se bat
comme un joueur qui vient de créer son personnage.

    voyager carte=<n> [cartes_max=<n>]                va à pied jusqu'à la carte, bord après bord (carte voisine du client)
    chasser [combats=1] [cartes_max=<n>] [marge=<r>] [<options du joueur de combat>]
                                                      cherche autour de lui un groupe qu'il peut battre (somme des
                                                      niveaux <= son niveau × marge + marge_fixe), l'attaque, le joue

- `voyager` : un bord refusé ou sans chemin est rayé et l'itinéraire refait ; arrivé nulle part : 🤖 (le bot n'a pas
  trouvé), jamais ❌ (les attendus de la fiche jugent le serveur).
- `chasser` : une carte sans groupe à sa portée mène à une voisine pas encore vue ; une défaite est 🤖.
- Le joueur de combat est « tactique » (option joueur= pour un autre) ; entre deux combats il se repose comme un joueur.

Branché par `autres_gestes` de gestes_plus.py. Réglages et textes : `gestes_neuf.json` à côté (« reglages »,
« textes »), puis reglages.json `campagne.gestes_neuf.*`, puis la valeur de repli du code.
"""
import asyncio
import json
import sqlite3
from collections import deque

from config import ICI, R, T

C = None            # le module campagne, donné par gestes()
_FICHIER = ICI / "gestes_neuf.json"
_donnees = {}


def relire():
    global _donnees
    try:
        _donnees = json.loads(_FICHIER.read_text("utf-8"))
    except (OSError, ValueError):
        _donnees = {}


def G(cle, repli):
    v = _donnees.get("reglages", {}).get(cle)
    return R("campagne.gestes_neuf." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _donnees.get("textes", {}).get(cle)
    if not isinstance(v, str):
        return T("gestes_neuf." + cle, repli, **valeurs)
    try:
        return v.format(**valeurs) if valeurs else v
    except (KeyError, IndexError, ValueError):
        return v


def voisines(bot, ici):
    d = bot.monde.voisines_client(R("campagne.bord.fichier_client", "map_neighbours.json")).get(ici, {})
    cles = R("campagne.bord.cles_client", {"droite": "right", "gauche": "left", "haut": "top", "bas": "bottom"})
    return [(cote, d[cle]) for cote, cle in cles.items() if d.get(cle)]


def itineraire(bot, depart, but, raye, limite):
    vus, file = {depart: []}, deque([depart])
    while file:
        c = file.popleft()
        if c == but:
            return vus[c]
        if len(vus[c]) >= limite:
            continue
        for cote, v in voisines(bot, c):
            if v not in vus and (c, cote) not in raye:
                vus[v] = vus[c] + [(cote, v)]
                file.append(v)
    return None


async def passer(bot, cote):
    """Un bord franchi comme un joueur ; vrai si la carte a changé."""
    avant = bot.carte
    try:
        await C.GESTES["bord"][0](bot, {"cote": cote}, {})
    except C.EchecGeste as e:
        bot.log("  " + X("bord_rate", "bord {c} de la carte {k} : {e}", c=cote, k=avant, e=e.detail))
        if bot.combat.actif:
            raise C.EchecGeste(C.BOT, X("attaque_en_route", "attaqué en route sur la carte {k}", k=avant))
    return bot.carte != avant


async def g_voyager(bot, d, ctx):
    but = C.entier(d, "carte")
    if not but:
        raise C.EchecGeste(C.BOT, X("sans_carte", "voyager : carte= manquant"))
    limite = int(d.get("cartes_max", G("cartes_max", 25)))
    raye, faits, depart = set(), 0, bot.carte
    while bot.carte != but:
        route = itineraire(bot, bot.carte, but, raye, limite)
        if route is None or faits >= limite * 2:
            raise C.EchecGeste(C.BOT, X("sans_route", "pas de route à pied de la carte {d} à {b} (arrêté sur {k})",
                                        d=depart, b=but, k=bot.carte))
        ici, (cote, _) = bot.carte, route[0]
        faits += 1
        if not await passer(bot, cote):
            raye.add((ici, cote))
        await asyncio.sleep(R("pauses.gestes_neuf.voyager_1", 0.3))
    ctx["mode"] = X("mode_voyager", "à pied de {d} à {b} en {n} bord(s)", d=depart, b=but, n=faits)
    bot.log("  " + ctx["mode"])


def niveau_du_groupe(bot, g):
    membres = [g.get("chef")] + list(g.get("monstres") or [])
    total = 0
    c = sqlite3.connect(f"file:{(bot.atelier / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True, timeout=5)
    try:
        for m in membres:
            r = c.execute("select Grades from Monsters where Id=?", (m,)).fetchone()
            niveaux = [x.get("level", 999) for x in json.loads(r[0])["Array"]] if r and r[0] else [999]
            total += sum(niveaux) / len(niveaux)
    except (ValueError, KeyError, TypeError):
        total = 999999
    finally:
        c.close()
    return total


def mon_niveau(bot):
    c = sqlite3.connect(f"file:{(bot.atelier / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True, timeout=5)
    try:
        r = c.execute("select Level from Characters where Id=?", (bot.perso_choisi,)).fetchone()
        return r[0] if r else 1
    finally:
        c.close()


async def g_chasser(bot, d, ctx):
    voulus = int(d.get("combats", 1))
    limite = int(d.get("cartes_max", G("chasse_cartes_max", 10)))
    marge = float(d.get("marge", G("marge", 1.5)))
    options = {k: v for k, v in d.items() if k not in ("combats", "cartes_max", "marge", "texte")}
    options.setdefault("joueur", G("joueur", "tactique"))
    gagnes, vues, rates, chemin = 0, {bot.carte}, set(), []
    while gagnes < voulus:
        plafond = mon_niveau(bot) * marge + float(G("marge_fixe", 2))
        lisibles = [(niveau_du_groupe(bot, v), g) for g, v in bot.groupes.items() if g not in rates]
        bons = sorted(x for x in lisibles if x[0] <= plafond)
        if not bons:
            if len(vues) > limite:
                raise C.EchecGeste(C.BOT, X("pas_de_proie", "aucun groupe de niveau {p} au plus sur {n} cartes",
                                            p=round(plafond), n=len(vues)))
            suite = [(cote, v) for cote, v in voisines(bot, bot.carte) if v not in vues]
            if suite:
                cote, v = suite[0]
                vues.add(v)
                avant = bot.carte
                if await passer(bot, cote):
                    chemin.append(avant)
                    vues.add(bot.carte)
            elif chemin:
                retour = chemin.pop()
                cote = next((c for c, v in voisines(bot, bot.carte) if v == retour), None)
                if cote is None or not await passer(bot, cote):
                    raise C.EchecGeste(C.BOT, X("coince", "plus de chemin depuis la carte {k}", k=bot.carte))
            else:
                raise C.EchecGeste(C.BOT, X("coince", "plus de chemin depuis la carte {k}", k=bot.carte))
            continue
        _, gid = bons[0]
        try:
            await C.GESTES["combat"][0](bot, {**options, "groupe_id": gid}, ctx)
        except C.EchecGeste as e:
            if bot.combat.actif:
                raise
            bot.log("  " + X("groupe_rate", "groupe {g} : {e}", g=gid, e=e.detail))
            rates.add(gid)
            continue
        res = bot.combat.resultat
        if not res or not res.get("gagne"):
            raise C.EchecGeste(C.BOT, X("perdu", "combat {n} perdu ou pas fini contre le groupe {g}", n=gagnes + 1, g=gid))
        gagnes += 1
        bot.log("  " + X("gagne", "combat {n}/{v} gagné sur la carte {k} : XP +{x}", n=gagnes, v=voulus, k=bot.carte,
                         x=res.get("xp", 0)))
        if gagnes < voulus and bot.vie_max and bot.vie < bot.vie_max:
            await asyncio.sleep(min(R("seuils.repos_max_s", 300),
                                    (bot.vie_max - bot.vie) * R("seuils.repos_s_par_point", 0.5) + 2))
    ctx["mode"] = X("mode_chasser", "{n} combat(s) gagné(s) sans commande, sur {k} carte(s)", n=gagnes, k=len(vues))


def gestes(campagne):
    global C
    C = campagne
    relire()
    return {"voyager": (g_voyager, "carte"), "chasser": (g_chasser, "combats")}
