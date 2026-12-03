"""Le bot en groupe de 3 ou 4 (1/12 après-midi, D1b-236) : en plus du premier bot et du second (--second, nom <atelier>-b),
un ou deux alliés lancés avec --allie c / --allie d (comptes Testeur3 / Testeur4, noms <atelier>-c / <atelier>-d). Chacun
peut prendre une autre classe (geste « personnage ») et un rôle au combat (role=tank|soin|degats, tactique.py).

Gestes de fiche (tous éteints tant qu'une fiche ne les écrit pas) :
  personnage valeur=admin:<classe>        ce bot passe sur le personnage de cette classe (personae.py, sans jeu)
  allie qui=c[,d] geste="<geste>"         l'allié c (puis d) joue seul ce geste de fiche (comme « second geste= »)
  groupe-allies qui=c[,d] [ici=1]         ils viennent sur la carte du premier, qui les invite dans son groupe
  allie-combat qui=c [role=soin] [opts]   l'allié entre dans le combat que le premier lance et y joue (comme
                                          « second-combat », à mettre AVANT le geste de combat du premier)
À la fin du cas (campagne._groupe_fin) : résultat du combat de chaque allié, puis chacun quitte le groupe.
Lancer un allié : lancer-bot.cmd <atelier> --sans-jeu --allie c (aucun lancé par ce fichier).
"""
import asyncio
import time

import proto
import gestes_plus as gp
from config import R

C = None      # le module campagne, donné par gestes()


def G(cle, repli):
    return R("campagne.gestes_groupe." + cle, repli)


def qui_de(d):
    """« c,d » -> ["c", "d"] (lettres de bots alliés ; b = le second)."""
    out = [q.strip().lower() for q in str(d.get("qui", "c")).replace(";", ",").split(",") if q.strip()]
    for q in out:
        if len(q) != 1 or not q.isalpha() or q == "a":
            raise gp.echec(C.BOT, "allie_inconnu", "allié « {q} » : une lettre de b à z", q=q)
    return out


async def ordre(bot, q, ligne, delai=None):
    return await C.ordre_au_second(bot, ligne, delai or G("delai_s", 60), qui=q)


async def g_personnage(bot, d, ctx):
    """personnage valeur=admin:<classe> : ce bot passe sur ce personnage (reconnexion, mode sans jeu)."""
    import personae
    valeur = d.get("valeur") or d.get("classe")
    if not valeur:
        raise gp.echec(C.BOT, "personnage_sans_valeur", "personnage : valeur= manquante (ex. admin:eniripsa)")
    if ":" not in valeur and valeur != "admin":
        valeur = "admin:" + valeur
    seance = bot.__dict__.setdefault("_seance_groupe", {})
    try:
        p = await personae.assurer(bot, valeur, seance)
    except personae.ErreurPersona as e:
        raise C.EchecGeste(e.verdict, e.detail)
    ctx["mode"] = "personnage " + personae.nom_lisible(p)


async def g_allie(bot, d, ctx):
    """allie qui=c[,d] geste="<geste>" [verdict=suivre|ignorer] : chaque allié joue seul ce geste de fiche."""
    geste = d.get("geste")
    if not geste:
        raise gp.echec(C.BOT, "allie_sans_geste", "allie : geste= manquant")
    for q in qui_de(d):
        r = await ordre(bot, q, f"geste {geste}", G("geste_s", 300))
        ctx.setdefault("allies", {}).setdefault(q, {}).setdefault("gestes", []).append(
            {"geste": geste, **({k: r.get(k) for k in ("verdict", "detail")} if isinstance(r, dict) else {})})
        v = (r or {}).get("verdict") if isinstance(r, dict) else None
        if v != C.OK and d.get("verdict", "suivre") != "ignorer":
            raise C.EchecGeste(v if v in C.GRAVITE else C.BOT,
                               f"allié {q}, « {geste} » : {(r or {}).get('detail') or (r or {}).get('erreur')}")


async def g_groupe_allies(bot, d, ctx):
    """groupe-allies qui=c[,d] [ici=1] : chaque allié vient sur la carte du premier (ici=0 : il reste où il est), le
    premier l'invite (ime, par son nom), l'allié accepte (ijx) ; le groupe se voit chez le premier."""
    for q in qui_de(d):
        if gp.oui(d.get("ici", "1")):
            r = await ordre(bot, q, f"va {bot.carte}", G("va_s", 60))
            if not (r or {}).get("arrive"):
                raise gp.echec(C.BOT, "allie_pas_arrive", "l'allié {q} n'arrive pas sur la carte {c}", q=q, c=bot.carte)
        e = await ordre(bot, q, "etat", G("etat_s", 20))
        nom = (e or {}).get("nom")
        if not nom:
            raise gp.echec(C.BOT, "allie_sans_nom", "nom du personnage de l'allié {q} inconnu", q=q)
        await asyncio.sleep(G("apres_arrivee_s", 1.0))
        avant = len(bot.groupe)
        tache = asyncio.ensure_future(ordre(bot, q, f"accepter-groupe {G('accepter_s', 15)}", G("accepter_s", 15) + 15))
        await asyncio.sleep(G("avant_invitation_s", 0.5))
        await bot.envoyer(R("campagne.gestes_plus.groupe.inviter", "ime"),
                          proto.Pb().msg(1, proto.Pb().msg(4, proto.Pb().octets(1, nom))).fin())
        r = await tache
        if not (r or {}).get("accepte"):
            raise gp.echec(C.KO, "allie_groupe_refuse", "l'allié {q} n'a reçu aucune invitation de groupe ({e})", q=q,
                           e=(r or {}).get("erreur"))
        fin = time.monotonic() + G("vu_s", 5)
        while len(bot.groupe) == avant and time.monotonic() < fin:
            await asyncio.sleep(0.2)
        ctx.setdefault("allies", {}).setdefault(q, {}).update(
            {"nom": nom, "perso": (e or {}).get("perso"), "groupe": (r.get("accepte") or {}).get("groupe"),
             "vu": len(bot.groupe) > avant})
    ctx["mode"] = "groupe avec " + ", ".join(v.get("nom", k) for k, v in sorted(ctx.get("allies", {}).items()))


def options_combat(d):
    """Les options de combat passées à l'allié (celles du second, plus les gestes du joueur tactique)."""
    garde = ("passif", "abandon", "placement", "soins", "invoquer", "fin", "joueur", "priorite", "epargner") \
        + tuple(gp.GESTES_PLACEMENT)
    return " ".join(f"{k}={v}" for k, v in d.items() if k in garde)


async def g_allie_combat(bot, d, ctx):
    """allie-combat qui=c[,d] [role=…] [options du joueur] : l'allié coche « rejoindre les combats du groupe » (ilf)
    puis attend le combat que le premier lance et y joue (ordre « jouer-combat »). Avant le geste de combat du premier."""
    opts = options_combat(d)
    for q in qui_de(d):
        if gp.oui(d.get("auto", "1")):
            await ordre(bot, q, f"geste envoyer op={R('campagne.gestes_plus.second_combat.cocher_auto', 'ilf')}", 30)
        attente = G("combat_attente_s", 40)
        ctx.setdefault("_allies_combat", {})[q] = asyncio.ensure_future(
            ordre(bot, q, f"jouer-combat {attente} {opts}".strip(), attente + 10))
        ctx.setdefault("allies", {}).setdefault(q, {})["options"] = opts
    await asyncio.sleep(G("avant_combat_s", 0.3))


async def resultats_des_allies(bot, ctx):
    """Fin du cas : le résultat du combat de chaque allié (s'il y est entré)."""
    taches = ctx.pop("_allies_combat", None) or {}
    out = ctx.setdefault("allies_resultats", {})
    for q, t in sorted(taches.items()):
        try:
            r = await asyncio.wait_for(t, G("combat_attente_s", 40) + 10)
        except Exception as e:
            r = {"erreur": f"{type(e).__name__}: {e}"}
        out[q] = {"combat": r}
        if (r or {}).get("combat") == "commencé":
            try:
                out[q]["resultat"] = await ordre(bot, q, "combat-resultat 600", 620)
            except Exception as e:
                out[q]["resultat"] = {"erreur": f"{type(e).__name__}: {e}"}


async def allies_quittent(bot, ctx):
    """Fin du cas : chaque allié quitte le groupe (inh { f2: groupe }), pour ne pas suivre les cas suivants."""
    for q, v in sorted((ctx.get("allies") or {}).items()):
        gid = v.get("groupe")
        if not gid or v.get("quitte"):
            continue
        await ordre(bot, q, f"geste envoyer op={R('campagne.gestes_plus.groupe.quitter', 'inh')} f2={gid}", 30)
        v["quitte"] = True
    await asyncio.sleep(G("apres_quitter_s", 1.0))


def gestes(campagne):
    """Branché par gestes_plus.autres_gestes (fichiers gestes_*.py)."""
    global C
    C = campagne
    gp.AVEC_GUILLEMETS.add("allie")
    return {"personnage": (g_personnage, "valeur"), "allie": (g_allie, "geste"),
            "groupe-allies": (g_groupe_allies, "qui"), "allie-combat": (g_allie_combat, "qui")}
