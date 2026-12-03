"""La campagne : joue toutes les fiches de cas d'une catégorie (cas/<catégorie>.json) et rend un
résumé court (D1a-55). Schéma des fiches : cas/SCHEMA.md.

    python ordre.py --bot <atelier> "campagne portes [zone=95] [n=20] [debut=0] [ids=a,b] [echantillon=10] [reprendre=1]"
    python ordre.py --bot <atelier> attendre        -> le résumé (20 lignes au plus)

Le rapport habituel (rapport.html, resultats.json, bot.log, trafic.log, serveur.log) est écrit par
scenarios.lancer ; la campagne y ajoute resume.txt.
"""
import asyncio
import json
import random
import re
import sqlite3
import time
import traceback
from pathlib import Path

import carte
import combat as combat_mod
import config
import personae
import protections
import proto
from config import R, T

OK, KO, BOT, VOIR = "ok", "ko", "bot", "a-voir"
HUMAIN, RETIRE = "humain", "retire"
AUTRE = "autre-moteur"    # D1a-56 : cas que ce moteur ne joue pas (champ « mode »), compté à part
GRAVITE = {OK: 0, VOIR: 1, BOT: 2, KO: 3}
ICONES = {OK: "✅", KO: "❌", BOT: "🤖", VOIR: "👀"}


class EchecGeste(Exception):
    """Un geste n'a pas pu se faire : verdict et explication."""

    def __init__(self, verdict, detail):
        super().__init__(detail)
        self.verdict, self.detail = verdict, detail


# D1a-82 tour 3 (lot 3) : d'autres fichiers de gestes ajoutent des types d'attendus (« http » : gestes_lanceur.py) et des
# choses à faire avant chaque cas (remettre en jeu un jeu laissé sur le choix du serveur) ; remplis par leur gestes(campagne)
AUTRES_ATTENDUS = {}
AVANT_CAS = {}


# ─── la fiche ─────────────────────────────────────────────────────────────────────────

def fichier_fiche(categorie):
    f = Path(categorie)
    if f.suffix == ".json" and f.exists():
        return f
    return config.chemin("chemins.cas", "cas") / f"{categorie}.json"


def lire_fiche(categorie):
    f = fichier_fiche(categorie)
    if not f.exists():
        raise FileNotFoundError(T("campagne.fiche_absente", "fiche {f} absente", f=f))
    return json.loads(f.read_text("utf-8")), f


def choisir(cas, params):
    """Les cas à jouer, d'après les filtres de l'ordre."""
    liste = list(cas)
    if "ids" in params:
        voulus = set(params["ids"].split(","))
        liste = [c for c in liste if c["id"] in voulus]
    if "zone" in params:
        zones = {int(z) for z in params["zone"].split(",")}
        liste = [c for c in liste if c.get("zone") in zones]
    if "carte" in params:
        cartes = {int(z) for z in params["carte"].split(",")}
        liste = [c for c in liste if (c.get("etant_donne") or {}).get("carte") in cartes]
    if "etiquette" in params:
        liste = [c for c in liste if params["etiquette"] in (c.get("etiquettes") or [])]
    if "echantillon" in params:
        # ~N % des cas, tirés avec une graine notée (la même graine redonne le même échantillon)
        part = float(params["echantillon"]) / 100
        graine = int(params.get("graine", 0)) or int(time.time())
        params["graine"] = str(graine)
        hasard = random.Random(graine)
        k = max(1, round(len(liste) * part)) if liste else 0
        garde = set(hasard.sample(range(len(liste)), k))
        liste = [c for i, c in enumerate(liste) if i in garde]
    liste = liste[int(params.get("debut", 0)):]
    if "n" in params:
        liste = liste[:int(params["n"])]
    return liste


# ─── les gestes ───────────────────────────────────────────────────────────────────────

def lire_geste(g):
    """« porte element=1 case=2 » ou {"geste": "porte", "element": 1} -> (nom, {clé: valeur}).
    Une phrase libre rend (None, {"texte": phrase})."""
    if isinstance(g, dict):
        d = dict(g)
        return str(d.pop("geste", "")).lower(), d
    mots = str(g).split()
    nom, reste = (mots[0].lower(), mots[1:]) if mots else ("", [])
    if nom not in GESTES:
        return None, {"texte": str(g)}
    if nom in getattr(_gp, "AVEC_GUILLEMETS", ()):
        # D1a-76 : une valeur entre guillemets peut contenir des espaces (envoyer f2="…", second geste="…")
        d = _gp.lire(str(g))
        if d is None:
            return None, {"texte": str(g)}
        if not d and len(reste) == 1 and "=" not in reste[0]:
            d = {GESTES[nom][1]: reste[0]}
        return nom, d
    if nom == "chat" and not str(g).split(None, 1)[-1].startswith("texte="):
        return nom, {"texte": str(g).split(None, 1)[1] if len(mots) > 1 else ""}
    if nom == "chat":     # D1a-57 : « chat texte=.teleport 123 » : tout ce qui suit texte= (espaces compris)
        return nom, {"texte": str(g).split("texte=", 1)[1].strip().strip('"')}
    if nom == "a-deux" and "geste=" in str(g):
        return nom, {"geste": str(g).split("geste=", 1)[1].split(" decalage=")[0].strip().strip('"'),
                     **({"decalage": str(g).split(" decalage=")[1].split()[0]} if " decalage=" in str(g) else {})}
    if all("=" in m for m in reste):
        return nom, dict(m.split("=", 1) for m in reste)
    if len(reste) == 1:
        return nom, {GESTES[nom][1]: reste[0]}
    return None, {"texte": str(g)}


def entier(d, cle, defaut=None):
    v = d.get(cle, defaut)
    return defaut if v is None else int(v)


async def g_teleport(bot, d, ctx):
    c = entier(d, "carte")
    arrive = await bot.aller(c, bot.delai("teleport_s", 20))
    if not arrive and bot.combat.actif and not ctx:
        await sortir_du_combat(bot)     # D1a-89 : attaqué pendant la préparation du cas : le combat n'est pas le sien
        arrive = await bot.aller(c, bot.delai("teleport_s", 20))
    escale = int(R("campagne.teleport_escale", 88082199) or 0)
    if not arrive and escale and c != escale and not bot.combat.actif:
        # D1b-235 lot 8 (quête 375) : la réponse d'un PNJ a fait entrer au donjon, d'où .teleport vers la carte du PNJ
        # échoue ; comme les fiches (sortie par la carte d'escale), on passe par l'escale puis on réessaie
        if await bot.aller(escale, bot.delai("teleport_s", 20)):
            arrive = await bot.aller(c, bot.delai("teleport_s", 20))
    if not arrive:
        raise EchecGeste(KO, T("campagne.teleport_rate", "téléportation sur la carte {carte} impossible", carte=c))


async def g_marche(bot, d, ctx):
    vers = entier(d, "case")
    ch = await bot.marcher(vers)
    if ch is None:
        raise EchecGeste(KO, T("campagne.marche_sans_chemin", "aucun chemin jusqu'à la case {case} (cartes du serveur)", case=vers))
    if not ch:
        raise EchecGeste(VOIR, T("campagne.marche_refusee", "marche vers la case {case} non confirmée par le serveur", case=vers))


async def g_porte(bot, d, ctx):
    element, case = entier(d, "element"), entier(d, "case", -1)
    habilite = entier(d, "habilite", 0)
    depart = bot.carte
    el = bot.elements.get(element)
    bot.vider_evenements()
    if el and el["actifs"]:
        inst = next((i for i, s in el["actifs"] if s == habilite), el["actifs"][0][0])
        vise = el["case"] if el["case"] >= 0 else case
        ch = await bot.marcher_a_cote(vise)
        loin = ""
        if ch is None and str(d.get("de_loin", "")).lower() == "ok":
            # D1b-82 : porte sans case marchable collée (le jeu s'en approche au plus près, le serveur ne mesure pas
            # la distance d'une porte) : la fiche le sait et le dit par de_loin=ok
            pres = await bot.marcher_au_plus_pres(vise)
            ch = [pres] if pres is not None else None
            if ch:
                loin = T("campagne.porte_de_loin", "porte utilisée depuis la case {depuis}, à {n} cases (aucune case marchable à côté)",
                                depuis=pres, n=carte.distance(pres, vise))
        if ch is None:
            raise EchecGeste(KO, T("campagne.porte_sans_chemin", "aucun chemin jusqu'à côté de la porte (case {case})", case=vise))
        if not ch:
            raise EchecGeste(VOIR, T("campagne.marche_refusee", "marche vers la case {case} non confirmée par le serveur", case=vise))
        ctx["mode"] = T("campagne.mode_clic", "clic sur la porte") + (f" ({loin})" if loin else "")
        await bot.utiliser(element, inst)
    else:
        ch = await bot.marcher(case)
        if ch is None:
            raise EchecGeste(KO, T("campagne.porte_sol_sans_chemin", "aucun chemin jusqu'à la case de la porte ({case})", case=case))
        ctx["mode"] = T("campagne.mode_sol", "passage au sol")
        ev = await bot.attendre(lambda e: e[0] == "jss" and e[1] != depart, bot.delai("porte_jqi_du_jeu_s", 6))
        if ev is None and bot.carte == depart:
            await bot.passage_au_sol()
            ctx["mode"] = T("campagne.mode_sol_bot", "passage au sol (jqi du bot)")
    if not (bot.carte != depart and bot.en_jeu.is_set()):
        await bot.attendre(lambda e: e[0] == "jss" and e[1] != depart, bot.delai("porte_changement_carte_s", 12))
    await asyncio.sleep(bot.delai("apres_arrivee_s", 0.3))


async def g_recolter(bot, d, ctx):
    element = entier(d, "element")
    e = bot.elements.get(element)
    if e is None:
        raise EchecGeste(VOIR, T("campagne.ressource_absente", "ressource {element} absente de la carte envoyée par le serveur", element=element))
    if not e["actifs"]:
        raise EchecGeste(VOIR, T("campagne.ressource_epuisee", "pas récoltable (état {etat} : déjà épuisée, ou niveau)", etat=e["etat"]))
    if e["case"] < 0:
        raise EchecGeste(KO, T("campagne.ressource_sans_case", "ressource sans case sur la carte"))
    ch = await bot.marcher_a_cote(e["case"])
    if not ch:
        proche = await bot.marcher_au_plus_pres(e["case"])
        if proche is None:
            raise EchecGeste(KO, T("campagne.ressource_sans_chemin", "aucun chemin vers la ressource (case {case})", case=e["case"]))
        note = T("campagne.ressource_de_loin",
                 "récoltée à {n} cases : aucune case marchable à côté d'après les cartes du serveur",
                 n=carte.distance(proche, e["case"]))
        # D1b-52 : de_loin=ok quand la fiche sait que la ressource n'a aucune case marchable autour
        # (un quart des ressources du monde) : noté dans le mode, pas en 👀.
        if str(d.get("de_loin", "")).lower() == "ok":
            ctx["mode"] = note
        else:
            ctx["avertissements"].append(note)
    bot.vider_evenements()
    await bot.utiliser(element, e["actifs"][0][0])
    debut = await bot.attendre(lambda ev: ev[0] in ("iwn", "texte"), bot.delai("recolte_debut_s", 4))
    if debut is None or debut[0] == "texte":
        raise EchecGeste(KO, T("campagne.clic_sans_effet", "clic sans effet") + (f" : {debut[1]}" if debut else ""))
    gain = await bot.attendre(lambda ev: ev[0] == "itn", bot.delai("recolte_gain_s", 8))
    if gain is None:
        raise EchecGeste(KO, T("campagne.rien_recu", "geste commencé mais rien reçu"))
    await bot.attendre(lambda ev: ev[0] == "iwf" and ev[1] == element, bot.delai("recolte_etat_s", 2))


async def g_deux_recoltes(bot, d, ctx):
    """D1b-87 : « deux-recoltes element=A puis=B » : clique A, puis B pendant le geste de A (comme un joueur pressé ou
    un jeu modifié qui vide les ressources autour de lui). Le serveur ne doit lancer que A : un iwn de B est un KO.
    A se finit ensuite normalement (l'objet se vérifie par les attendus de la fiche)."""
    a, b = entier(d, "element"), entier(d, "puis")
    ea, eb = bot.elements.get(a), bot.elements.get(b)
    for n, e in ((a, ea), (b, eb)):
        if e is None:
            raise EchecGeste(VOIR, T("campagne.ressource_absente", "ressource {element} absente de la carte envoyée par le serveur", element=n))
        if not e["actifs"]:
            raise EchecGeste(VOIR, T("campagne.ressource_epuisee", "pas récoltable (état {etat} : déjà épuisée, ou niveau)", etat=e["etat"]))
    if not await bot.marcher_a_cote(ea["case"]):
        raise EchecGeste(KO, T("campagne.ressource_sans_chemin", "aucun chemin vers la ressource (case {case})", case=ea["case"]))
    bot.vider_evenements()
    await bot.utiliser(a, ea["actifs"][0][0])
    debut = await bot.attendre(lambda ev: ev[0] in ("iwn", "texte"), bot.delai("recolte_debut_s", 4))
    if debut is None or debut[0] == "texte":
        raise EchecGeste(KO, T("campagne.clic_sans_effet", "clic sans effet") + (f" : {debut[1]}" if debut else ""))
    await bot.utiliser(b, eb["actifs"][0][0])
    second = await bot.attendre(lambda ev: ev[0] == "iwn" and ev[1] == b, bot.delai("deux_recoltes_second_s", 1.5))
    if second is not None:
        raise EchecGeste(KO, T("campagne.deux_recoltes_lancees",
                               "2e récolte (élément {b}) lancée pendant le geste de la 1re (élément {a})", a=a, b=b))
    ctx["mode"] = T("campagne.deux_recoltes_mode", "2e clic (élément {b}) pendant le geste : pas de 2e geste", b=b)
    gain = await bot.attendre(lambda ev: ev[0] == "itn", bot.delai("recolte_gain_s", 8))
    if gain is None:
        raise EchecGeste(KO, T("campagne.rien_recu", "geste commencé mais rien reçu"))
    await bot.attendre(lambda ev: ev[0] == "iwf" and ev[1] == a, bot.delai("recolte_etat_s", 2))


async def g_chat(bot, d, ctx):
    texte = str(d.get("texte", ""))
    annuler = R("commandes.annuler", ".annuler")
    en_combat = bot.combat.actif
    if en_combat and texte.strip().split(" ")[0] == annuler:
        bot.vider_evenements()
    await bot.commande(texte)
    if en_combat and texte.strip().split(" ")[0] == annuler:
        # D1a-82 tour 2 : le staff annule son combat (.annuler tapé par la fiche) : le serveur renvoie le joueur sur sa
        # carte ; le bot l'attend et remet son état de combat à zéro (avant : il se croyait encore en combat, le cas
        # finissait 🤖 « toujours en combat »).
        await bot.attendre(lambda e: e[0] == "jss", bot.delai("retour_carte_s", R("combat.retour_carte_s", 30)))
        bot.combat.remettre()
        ctx["combat_annule"] = True
    await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))


async def g_attendre(bot, d, ctx):
    await asyncio.sleep(float(d.get("s", 1)))


# ─── D1a-57 : le combat ───────────────────────────────────────────────────────────────

async def attendre_mon_tour(bot, delai=None):
    """Attend que ce soit son tour (jzc pour lui puis « à toi », jyj) ; False si le combat finit ou au délai."""
    cb = bot.combat
    fin = time.monotonic() + (delai or bot.delai("tour_max_s", R("combat.tour_max_s", 120)))
    while time.monotonic() < fin:
        if not cb.actif or cb.fini.is_set():
            return False
        if cb.tour_de == cb.moi() and cb.mon_tour.is_set():
            await asyncio.sleep(bot.delai("avant_geste_s", R("combat.avant_geste_s", 0.8)))
            return cb.actif and not cb.fini.is_set()
        await asyncio.sleep(0.1)
    return False


async def attendre_la_relance_initiale(bot, s, d=None):
    """D1b-233 : un sort à relance initiale (InitialCooldown, « attente » de Sorts.niveau) ne part qu'au tour
    attente + 1 du joueur ; avant, le serveur le refuse (« a encore N ronde(s) d'attente ») et le bot notait « refusé
    par le serveur ». Les gestes sort et invoquer passent d'abord ces tours (jxy), comme le joueur de combat
    (tactique.py). attendre=non sur le geste, ou réglage campagne.relance_initiale.attendre = false : pas d'attente.
    À appeler pendant son tour."""
    cb = bot.combat
    if not R("campagne.relance_initiale.attendre", True) or str((d or {}).get("attendre", "oui")) == "non":
        return
    attente = int((s or {}).get("attente") or 0)
    for _ in range(int(R("campagne.relance_initiale.tours_max", 5))):
        if not attente or cb.tours > attente:
            return
        if not cb.actif or cb.fini.is_set():
            raise EchecGeste(BOT, T("campagne.pas_en_combat", "pas en combat"))
        cb.mon_tour.clear()
        await bot.envoyer("jxy")
        cb.note(T("campagne.relance_initiale", "tour {t} passé : relance initiale {a} du sort {s}",
                  t=cb.tours, a=attente, s=s["sort"]))
        await asyncio.sleep(bot.delai("apres_fin_de_tour_s", R("combat.apres_fin_de_tour_s", 0.5)))
        if not await attendre_mon_tour(bot):
            raise EchecGeste(BOT, T("campagne.pas_mon_tour", "le tour du joueur ne vient pas"))


def options_combat(bot, d):
    """Les options d'un geste de combat valent pour le joueur (placement=, soins=0, invoquer=0, invocs=0…)."""
    o = dict(getattr(bot, "options_combat", None) or {})
    o.update({k: str(v) for k, v in d.items()})
    bot.options_combat = o


async def g_combat(bot, d, ctx):
    """combat [monstre=<n°> nombre=1 grade=1] [groupe=petit|grand] [jouer=fin|non] [placement=…] [soins=0] [invoquer=0]
    Pose un groupe (commande du staff, compte admin) ou prend un groupe de la carte, l'attaque comme un joueur, se place
    et se déclare prêt. jouer=fin (défaut) : le joueur de combat le joue jusqu'au bout ; jouer=non : la main revient
    aux gestes suivants (sort, fin-de-tour, finir) au premier tour du joueur."""
    cb = bot.combat
    if cb.actif:
        raise EchecGeste(BOT, T("campagne.deja_en_combat", "déjà en combat"))
    options_combat(bot, {k: v for k, v in d.items() if k not in ("monstre", "nombre", "grade", "groupe", "jouer", "defis",
                                                              "groupe_id", "modele", "essais", "gagner")})
    # D1b-290 : passif=1 : le joueur ne frappe pas (ses invocations et son compagnon jouent quand même)
    cb.passif = str(d.get("passif", "0")) in ("1", "oui", "true")
    monstre = entier(d, "monstre")
    gid = None
    if d.get("groupe_id"):
        gid = int(d["groupe_id"])       # D1a-76 : le groupe choisi par le geste « salle »
    elif d.get("modele"):
        # D1a-76 : le groupe de la carte qui contient ce monstre (chef ou suivant)
        m = int(d["modele"])
        gid = next((g for g, v in bot.groupes.items() if v.get("chef") == m or m in v.get("monstres", [])), None)
        if gid is None:
            raise EchecGeste(KO, T("campagne.modele_absent", "aucun groupe de la carte {c} ne contient le monstre {m}", c=bot.carte, m=m))
    if gid is not None:
        pass
    elif monstre:
        avant = set(bot.groupes)
        bot.vider_evenements()
        await bot.commande(R("commandes.monstre", ".monstre {monstre} {nombre} {grade}").format(
            monstre=monstre, nombre=entier(d, "nombre", 1), grade=entier(d, "grade", 1)))
        await bot.attendre(lambda e: e[0] == "jsn", bot.delai("commande_reponse_s", 5))
        nouveaux = [g for g in bot.groupes if g not in avant]
        if not nouveaux:
            raise EchecGeste(BOT, T("campagne.monstre_pas_pose", "groupe du monstre {m} non posé : {t}", m=monstre,
                                    t=" | ".join(bot.messages[-2:])))
        gid = nouveaux[-1]
    else:
        if not bot.groupes:
            raise EchecGeste(BOT, T("campagne.aucun_groupe", "aucun groupe de monstres sur la carte {c}", c=bot.carte))
        taille = lambda g: len(bot.groupes[g]["monstres"])
        if str(d.get("groupe", "petit")) == "grand":
            gid = max(bot.groupes, key=lambda g: (taille(g), -carte.distance(bot.case, bot.acteurs.get(g, bot.case))))
        else:
            gid = min(bot.groupes, key=lambda g: (taille(g), carte.distance(bot.case, bot.acteurs.get(g, bot.case))))
    case = bot.acteurs.get(gid, -1)
    if case >= 0 and bot.case >= 0 and carte.distance(bot.case, case) > 1:
        await bot.marcher_a_cote(case)
    ctx["combats"] += 1

    async def attaquer(g):
        bot.vider_evenements()
        await bot.envoyer("hqa", proto.Pb().var(1, g).fin())
        ev = await bot.attendre(lambda e: e[:2] == ("combat", "placement"), bot.delai("combat_debut_s", R("combat.debut_s", 20)))
        if ev is None:
            raise EchecGeste(KO, T("campagne.combat_ne_commence_pas", "le combat ne commence pas (pas de placement) : {t}",
                                   t=" | ".join(bot.messages[-2:])))
    await attaquer(gid)
    ctx["mode"] = T("campagne.mode_combat", "combat contre le groupe {g}", g=gid)
    if str(d.get("defis", "")).startswith("choisir:"):
        # D1a-76 : un défi précis. Le serveur tire la paire au hasard (Challenges.Pair) : s'il n'est pas proposé, le
        # combat est annulé (.annuler) et relancé contre le même groupe (reposé s'il venait de .monstre), N fois au plus
        async def relancer():
            g = gid
            if monstre:
                avant_ = set(bot.groupes)
                bot.vider_evenements()
                await bot.commande(R("commandes.monstre", ".monstre {monstre} {nombre} {grade}").format(
                    monstre=monstre, nombre=entier(d, "nombre", 1), grade=entier(d, "grade", 1)))
                await bot.attendre(lambda e: e[0] == "jsn", bot.delai("commande_reponse_s", 5))
                nouveaux_ = [x for x in bot.groupes if x not in avant_]
                g = nouveaux_[-1] if nouveaux_ else gid
            else:
                await asyncio.sleep(R("campagne.gestes_plus.defis.reapparition_s", 2))
                if g not in bot.groupes and bot.groupes:
                    g = min(bot.groupes, key=lambda x: len(bot.groupes[x]["monstres"]))
            case_ = bot.acteurs.get(g, -1)
            if case_ >= 0 and bot.case >= 0 and carte.distance(bot.case, case_) > 1:
                await bot.marcher_a_cote(case_)
            await attaquer(g)
        voulu = int(str(d["defis"]).split(":", 1)[1])
        n = await _gp.choisir_un_defi(bot, voulu, int(d.get("essais", R("campagne.gestes_plus.defis.essais", 20))), relancer, ctx)
        ctx["mode"] += T("campagne.mode_defi", " ; défi {d} choisi (combat n° {n} de la recherche)", d=voulu, n=n)
    elif d.get("defis"):
        await choisir_defi(bot, str(d["defis"]), ctx)
    if str(d.get("gagner", "")) == "placement":
        # D1b-235 lot 7 : un boss qui tue avant le premier tour du joueur (sorts « foudroie ») : .gagner (staff) pendant
        # le placement, avant que le combat commence
        await asyncio.sleep(1.0)
        await bot.commande(".gagner")
        await asyncio.sleep(2.0)
        return
    if str(d.get("jouer", "fin")) == "fin":
        await finir_le_combat(bot, ctx, placer=True)
        return
    await asyncio.sleep(1.0)
    await cb.placer()
    # le bot pilote le combat pendant les gestes de la fiche : avec le jeu, la « fin de tour » que le jeu envoie seul au
    # début d'un tour (bot.py, jxy_du_jeu) est retenue, comme quand le joueur de combat joue
    cb.pilote = True
    if not await attendre_mon_tour(bot, bot.delai("combat_premier_tour_s", R("combat.premier_tour_s", 90))):
        if cb.actif:
            raise EchecGeste(BOT, T("campagne.pas_mon_tour", "le tour du joueur ne vient pas"))


async def choisir_defi(bot, quoi, ctx):
    """defis=ouvrir | marquer:premier|second|<n°> | valider:premier|second|<n°> : pendant le placement, le joueur ouvre le
    panneau des défis (kwr ; le serveur répond kwx et écrit « [Retos] Se ofrecen »), puis marque (kwv) ou valide (kwj)."""
    bot.vider_evenements()
    await bot.envoyer("kwr")
    ev = await bot.attendre(lambda e: e[0] == "defis", bot.delai("commande_reponse_s", 5))
    if ev is None:
        raise EchecGeste(BOT, T("campagne.defis_absents", "aucun défi proposé par le serveur (kwx) à l'ouverture du panneau"))
    offerts = ev[1]
    ctx["defis_offerts"] = offerts
    geste, _, lequel = quoi.partition(":")
    if geste == "ouvrir" or not offerts:
        return
    if lequel in ("", "premier"):
        choisi = offerts[0]
    elif lequel == "second":
        choisi = offerts[min(1, len(offerts) - 1)]
    else:
        choisi = int(lequel)
    await bot.envoyer("kwv", proto.Pb().var(1, choisi).fin())
    if geste == "valider":
        await asyncio.sleep(0.3)
        await bot.envoyer("kwj", proto.Pb().var(1, choisi).fin())
    ctx["defi_choisi"] = {"defi": choisi, "geste": geste}
    await asyncio.sleep(0.5)


async def finir_le_combat(bot, ctx, placer=False):
    """Le joueur de combat joue jusqu'au bout ; note le résultat (perdu = limite du bot si un attendu rate)."""
    cb = bot.combat
    # 2/12 (D1b-275d) : duree_s=<s> dans la ligne « combat » : un délai plus long pour un gardien qui se gagne lentement
    duree = cb.option("duree_s")
    res = await cb.jouer(int(duree) if duree.isdigit() else bot.delai("combat_s", 600), placer=placer)
    ctx["resultat"] = res
    ctx["journal_combat"] = cb.journal[-60:]
    ctx["combat_infos"] = {"tours": cb.tours, "sorts": cb.lances, "soins": cb.soins, "invocations": cb.invocations,
                           "refus": cb.refus, "bloque": getattr(cb, "bloque", False)}
    if res is None:
        ctx["avertissements"].append(T("campagne.combat_pas_fini", "pas de fin de combat après le délai ({n} tours)", n=cb.tours))
        ctx["perdu"] = True
        if R("campagne.apres_delai_combat", "annuler") == "annuler" and cb.actif:
            # D1a-64 : un combat sans fin (boss qui invoque sans arrêt) restait ouvert : le cas suivant, et le
            # « finir » d'après les gestes, rejouaient 600 s de plus. On l'annule (commande du staff, copie).
            await bot.commande(R("commandes.annuler", ".annuler"))
            await bot.attendre(lambda e: e[0] == "jss", bot.delai("retour_carte_s", R("combat.retour_carte_s", 30)))
            cb.remettre()
            ctx["combat_annule"] = True
            ctx["avertissements"].append(T("campagne.combat_annule", "combat annulé après le délai (commande {c})",
                                           c=R("commandes.annuler", ".annuler")))
        return
    if not res.get("gagne"):
        ctx["perdu"] = True
    await bot.attendre(lambda e: e[0] == "jss", bot.delai("retour_carte_s", R("combat.retour_carte_s", 30)))
    await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))


async def g_finir(bot, d, ctx):
    """finir : le joueur de combat joue le combat en cours jusqu'au bout."""
    if not bot.combat.actif:
        return
    options_combat(bot, d)
    await finir_le_combat(bot, ctx, placer=False)


def case_visee(bot, cible, s=None):
    """(id, case) d'une cible : ennemi (le plus proche), ennemi:<modèle>, moi, invocation (la sienne), case:<n>."""
    cb = bot.combat
    ici = cb.ma_case()
    cible = str(cible or "ennemi")
    if cible == "moi":
        return cb.moi(), ici
    if cible.startswith("case:"):
        return 0, int(cible.split(":", 1)[1])
    if cible in ("invocation", "allie"):
        miens = cb.mes_invocations() if cible == "invocation" else             [i for i, f in cb.combattants.items() if f["vivant"] and i != cb.moi() and cb.equipe_de(i) == cb.equipe_de(cb.moi())]
        if not miens:
            return None, -1
        i = min(miens, key=lambda i: combat_mod.dist(ici, cb.combattants[i]["case"]))
        return i, cb.combattants[i]["case"]
    ennemis = cb.ennemis()
    if cible.startswith("ennemi:"):
        m = int(cible.split(":", 1)[1])
        ennemis = [e for e in ennemis if cb.combattants[e].get("modele") == m]
    if not ennemis:
        return None, -1
    e = min(ennemis, key=lambda i: combat_mod.dist(ici, cb.combattants[i]["case"]))
    return e, cb.combattants[e]["case"]


async def g_sort(bot, d, ctx):
    """sort sort=<n°> [cible=ennemi|ennemi:<modèle>|moi|invocation|allie|case:<n>] [fois=1] [attendre=oui|non]
    À son tour : passe d'abord les tours de la relance initiale du sort (D1b-233, sauf attendre=non), marche s'il le
    faut jusqu'à une case d'où le sort porte, puis le lance (jwh)."""
    cb = bot.combat
    if not cb.actif:
        raise EchecGeste(BOT, T("campagne.pas_en_combat", "pas en combat"))
    sort = entier(d, "sort")
    for _ in range(entier(d, "fois", 1)):
        if not await attendre_mon_tour(bot):
            raise EchecGeste(BOT, T("campagne.pas_mon_tour", "le tour du joueur ne vient pas"))
        # le grade de sa barre (jyy) ; un sort appris mais pas dans la barre est essayé à son plus haut grade : le serveur tranche
        grade = next((g for sp, g in cb.barre if sp == sort), None) or int(R("combat.grade_hors_barre", 6))
        s = cb.sorts.niveau(sort, grade)
        if not s:
            raise EchecGeste(BOT, T("campagne.sort_inconnu", "sort {s} absent de SpellLevels", s=sort))
        await attendre_la_relance_initiale(bot, s, d)      # D1b-233
        ident, case = case_visee(bot, d.get("cible"), s)
        if case < 0:
            raise EchecGeste(BOT, T("campagne.cible_absente", "cible « {c} » absente du combat", c=d.get("cible", "ennemi")))
        if not cb.peut_viser(s, cb.ma_case(), case):
            moi = cb.combattants.get(cb.moi(), {})
            vus = cb.atteignables(moi.get("pm", 3))
            bons = [c for c in vus if cb.peut_viser(s, c, case)]
            # D1b-233 : aucune case d'où le sort porte cette fois-ci (sort en diagonale, cible loin) : marcher vers la
            # plus proche, passer, recommencer au tour suivant (campagne.sort_tours_approche tours au plus)
            for _t in range(int(R("campagne.sort_tours_approche", 3)) if not bons else 0):
                loin = cb.atteignables(int(R("campagne.sort_pas_approche", 30)))
                vises = [c for c in loin if cb.peut_viser(s, c, case)]
                if not vises:
                    break
                chemin = cb.chemin_vers(loin, min(vises, key=lambda c: len(cb.chemin_vers(loin, c))))
                await cb.marcher(chemin[:max(1, moi.get("pm", 3)) + 1])
                cb.mon_tour.clear()
                await bot.envoyer("jxy")
                if not await attendre_mon_tour(bot) or not cb.actif:
                    break
                ident, case = case_visee(bot, d.get("cible"), s)
                if cb.peut_viser(s, cb.ma_case(), case):
                    bons, vus = [cb.ma_case()], {cb.ma_case(): None}
                    break
                moi = cb.combattants.get(cb.moi(), {})
                vus = cb.atteignables(moi.get("pm", 3))
                bons = [c for c in vus if cb.peut_viser(s, c, case)]
                if bons:
                    break
            if not bons:
                raise EchecGeste(BOT, T("campagne.hors_portee", "sort {s} : la cible (case {c}) est hors de portée", s=sort, c=case))
            but = min(bons, key=lambda c: len(cb.chemin_vers(vus, c)))
            await cb.marcher(cb.chemin_vers(vus, but))
            ident, case = case_visee(bot, d.get("cible"), s)
        if not await cb.lancer(s, ident, case, quoi=T("campagne.sort_de_la_fiche", "fiche")):
            if not any(sp == sort for sp, _ in cb.barre):
                raise EchecGeste(BOT, T("campagne.sort_absent", "sort {s} refusé : le personnage ne l'a pas dans sa barre ({b})", s=sort,
                                        b=",".join(str(sp) for sp, _ in cb.barre[:12])))
            raise EchecGeste(VOIR, T("campagne.sort_refuse", "sort {s} refusé par le serveur (case {c})", s=sort, c=case))
        ctx["sorts"] = ctx.get("sorts", 0) + 1


async def g_fin_de_tour(bot, d, ctx):
    """fin-de-tour [tours=1] : passe son tour (jxy) ; puis attend que son tour revienne (ou la fin du combat)."""
    cb = bot.combat
    if not cb.actif:
        if ctx.get("combats"):
            return                  # le combat du cas est déjà fini (monstre mort, défaite) : rien à passer
        raise EchecGeste(BOT, T("campagne.pas_en_combat", "pas en combat"))
    for _ in range(entier(d, "tours", 1)):
        if not await attendre_mon_tour(bot):
            return              # le combat est fini (le monstre est mort, par exemple)
        cb.mon_tour.clear()
        await bot.envoyer("jxy")
        cb.note(f"fin du tour {cb.tours} (geste de la fiche)")
        await asyncio.sleep(bot.delai("apres_fin_de_tour_s", R("combat.apres_fin_de_tour_s", 0.5)))
    await attendre_mon_tour(bot)


async def g_abandon(bot, d, ctx):
    """abandon : le joueur abandonne le combat (kme, « Abandonner »), puis attend la fin."""
    cb = bot.combat
    if not cb.actif:
        if ctx.get("combats"):
            return                  # D1a-76 : le combat du cas est déjà fini (gagné ou perdu avant le geste) : rien à abandonner
        raise EchecGeste(BOT, T("campagne.pas_en_combat", "pas en combat"))
    await bot.envoyer("kme")
    cb.note("abandon (geste de la fiche)")
    fin = time.monotonic() + bot.delai("sortie_combat_s", 10)
    while cb.actif and time.monotonic() < fin:
        await asyncio.sleep(0.2)
    ctx["abandon"] = True
    await bot.attendre(lambda e: e[0] == "jss", bot.delai("retour_carte_s", R("combat.retour_carte_s", 30)))


# ─── D1a-64 : choisir la variante d'un sort (hors combat) ─────────────────────────────

async def g_variante(bot, d, ctx):
    """variante sort=<n°> : choisit hors combat la variante d'une paire de sorts, comme le clic droit du jeu sur le sort
    ou son panneau des sorts (message campagne.variante.op = hmt { f1: sort }), puis attend la réponse du serveur
    (campagne.variante.reponse = hng). Depuis V129 (D1b-54), un sort de variante non choisie est refusé (« [Triche] »)."""
    if bot.combat.actif:
        raise EchecGeste(BOT, T("campagne.variante_en_combat", "variante : seulement hors combat"))
    sort = entier(d, "sort")
    op = R("campagne.variante.op", "hmt")
    reponse = R("campagne.variante.reponse", "hng")
    bot.vider_evenements()
    await bot.envoyer(op, proto.Pb().var(1, sort).fin())
    if not await bot.attendre(lambda e: e[0] == reponse, bot.delai("variante_s", R("campagne.variante.attente_s", 5))):
        raise EchecGeste(KO, T("campagne.variante_sans_reponse", "variante {s} : pas de réponse {r} du serveur", s=sort, r=reponse))
    ctx["variantes"] = ctx.get("variantes", []) + [sort]
    await asyncio.sleep(bot.delai("apres_variante_s", R("campagne.variante.apres_s", 0.5)))


# ─── D1a-57 : la déconnexion, et deux joueurs sur le même objet ───────────────────────

async def g_deconnexion(bot, d, ctx):
    """deconnexion [s=2] : la session se coupe (comme un jeu fermé), puis le même personnage revient après s secondes.
    Mode sans jeu seulement. En combat, le serveur propose la reprise (kvd vide) et le bot la prend (kwb)."""
    if getattr(bot, "moteur", "avec-jeu") != "sans-jeu" or not getattr(bot, "client_sans_ecran", None):
        raise EchecGeste(BOT, T("campagne.deconnexion_avec_jeu", "déconnexion : seulement en mode sans jeu"))
    en_combat = bot.combat.actif
    ctx["avant_deconnexion"] = {"carte": bot.carte, "case": bot.case, "combat": en_combat}
    await bot.client_sans_ecran.reconnecter(pause=float(d.get("s", R("personae.deconnexion_s", 2))))
    if not await personae.attendre_en_jeu(bot):
        raise EchecGeste(KO, T("campagne.retour_rate", "pas revenu en jeu après la déconnexion"))
    if en_combat:
        fin = time.monotonic() + bot.delai("reprise_combat_s", R("personae.reprise_combat_s", 10))
        while not bot.combat.actif and time.monotonic() < fin:
            await asyncio.sleep(0.2)
        ctx["reprise_combat"] = bot.combat.actif
        if not bot.combat.actif:
            ctx["avertissements"].append(T("campagne.combat_pas_repris", "le combat n'a pas repris après le retour"))
    ctx["apres_deconnexion"] = {"carte": bot.carte, "case": bot.case}


async def ordre_au_second(bot, ligne, delai=None, qui=None):
    """Un ordre au second bot (--second : nom <atelier>-b, journaux/ports-<nom>.json).
    1/12 après-midi : qui=c|d : un autre bot du groupe (--allie c : nom <atelier>-c), gestes_groupe.py."""
    import json as _json
    nom = (R("personae.second.nom", "{bot}-b") if qui in (None, "", "b") else "{bot}-" + str(qui)).format(bot=bot.nom)
    f = getattr(bot, "sorties", config.ICI) / R("chemins.journaux", "journaux") / f"ports-{nom}.json"
    if not f.exists():
        raise EchecGeste(BOT, T("campagne.second_absent", "second bot « {n} » absent (lancer-bot.cmd … --second)", n=nom))
    port = _json.loads(f.read_text("utf-8"))["controle"]
    try:
        r, w = await asyncio.open_connection("127.0.0.1", port)
    except OSError:
        raise EchecGeste(BOT, T("campagne.second_absent", "second bot « {n} » absent (lancer-bot.cmd … --second)", n=nom))
    w.write((ligne + "\n").encode("utf-8"))
    await w.drain()
    rep_ = await asyncio.wait_for(r.readline(), delai or R("personae.second.delai_s", 60))
    w.close()
    bot.log(f"  second : « {ligne} » -> {rep_.decode('utf-8', 'replace').strip()[:300]}")
    rep = _json.loads(rep_.decode("utf-8"))
    # D1b-253 : un second resté dehors (serveur redémarré par un cas d'avant sans second=1) rentre en jeu, puis
    # l'ordre est refait une fois (avant : 🤖 « pas de session de jeu » sur tous les cas à deux qui suivaient).
    if (R("personae.second.reconnecter_si_dehors", True) and not ligne.startswith("geste reconnecter")
            and "pas de session de jeu" in str(rep.get("erreur", ""))):
        r2 = await ordre_au_second(bot, "geste reconnecter", float(R("personae.second.retour_s", 270)), qui=qui)
        if (r2 or {}).get("verdict") == OK:
            return await ordre_au_second(bot, ligne, delai, qui=qui)
    return rep


async def _groupe_fin(bot, ctx, quoi):
    """1/12 après-midi : fin d'un cas joué en groupe de 3 ou 4 bots (gestes_groupe.py) ; une erreur n'arrête pas le cas."""
    try:
        import gestes_groupe
        await (gestes_groupe.resultats_des_allies if quoi == "resultats" else gestes_groupe.allies_quittent)(bot, ctx)
    except asyncio.CancelledError:
        raise
    except Exception as e:
        bot.log(f"  groupe ({quoi}) : {type(e).__name__}: {e}")


async def jouer_le_geste(bot, nom, d, ctx):
    """D1a-89 : un geste, refait une fois si le serveur l'a arrêté pour le code PIN (« vous pouvez refaire votre
    action »). Un geste qui n'a pas abouti pour une autre raison n'est jamais refait."""
    avant = protections.repere(bot)
    try:
        await GESTES[nom][0](bot, d, ctx)
    except EchecGeste:
        if not await protections.a_refaire(bot, avant):
            raise
        await GESTES[nom][0](bot, d, ctx)
    else:
        if await protections.a_refaire(bot, avant):
            await GESTES[nom][0](bot, d, ctx)


async def geste_seul(bot, texte):
    """L'ordre « geste <geste> » : un geste de fiche joué par ce bot (le second joueur d'un cas à deux)."""
    nom, d = lire_geste(texte)
    if nom is None or nom not in GESTES:
        return {"verdict": BOT, "detail": T("campagne.geste_inconnu", "geste inconnu du bot : « {g} »", g=texte)}
    ctx = {"objets": [], "messages": [], "avertissements": [], "mode": "", "carte_depart": bot.carte, "journal": "",
           "combats": 0}
    bot.registre = ctx
    try:
        await jouer_le_geste(bot, nom, d, ctx)
        return {"verdict": OK, "carte": bot.carte, "case": bot.case, "objets": ctx["objets"], "messages": ctx["messages"]}
    except EchecGeste as e:
        return {"verdict": e.verdict, "detail": e.detail, "carte": bot.carte, "objets": ctx["objets"]}
    finally:
        bot.registre = None


async def g_a_deux(bot, d, ctx):
    """a-deux geste="<geste>" [decalage=0] : le second bot rejoint la carte (et la case voisine), puis les deux jouent le
    même geste en même temps (le second avec `decalage` s de retard). Ce que le second a reçu est noté dans le cas."""
    geste = str(d.get("geste", ""))
    if not geste:
        raise EchecGeste(BOT, T("campagne.a_deux_sans_geste", "a-deux : geste= manquant"))
    r = await ordre_au_second(bot, f"va {bot.carte}")
    if not r.get("arrive"):
        raise EchecGeste(BOT, T("campagne.second_pas_arrive", "le second joueur n'arrive pas sur la carte {c}", c=bot.carte))
    nom, dd = lire_geste(geste)
    if nom is None or nom not in GESTES:
        raise EchecGeste(BOT, T("campagne.geste_inconnu", "geste inconnu du bot : « {g} »", g=geste))
    decalage = float(d.get("decalage", 0))

    async def le_second():
        if decalage:
            await asyncio.sleep(decalage)
        return await ordre_au_second(bot, f"geste {geste}")
    mien = asyncio.ensure_future(GESTES[nom][0](bot, dd, ctx))
    autre = asyncio.ensure_future(le_second())
    res = await asyncio.gather(mien, autre, return_exceptions=True)
    ctx["second"] = res[1] if not isinstance(res[1], Exception) else {"verdict": BOT, "detail": str(res[1])}
    ctx["premier"] = OK if not isinstance(res[0], Exception) else getattr(res[0], "detail", str(res[0]))
    recus = sum(q for (_, q) in (ctx["second"].get("objets") or [])) if isinstance(ctx["second"], dict) else 0
    ctx["second_objets"] = recus
    ctx["mode"] = T("campagne.mode_a_deux", "à deux : moi {a}, le second {b} ({n} objet(s) reçu(s))",
                    a=ctx["premier"], b=ctx["second"].get("verdict") if isinstance(ctx["second"], dict) else "?", n=recus)


# ─── D1b-76 : ouvrir un atelier (établi) et y faire une recette ───────────────────────

async def g_utiliser(bot, d, ctx):
    """utiliser element=<n°> competence=<n°> [recette=<objet>] [case=<n°>] [forcer=1] : marche à côté de l'élément,
    le clique avec la compétence (iwo, instance déclarée par le serveur dans jss), attend l'ouverture de l'atelier
    (campagne.utiliser.ouvert = kgq) ; avec recette= : choisit la recette (kew), fabrique (kep), attend le résultat (kdr)
    puis ferme (kla). Un élément que le serveur ne déclare pas avec cette compétence : un vrai joueur ne peut pas le
    cliquer (KO) ; forcer=1 (mode sans jeu) envoie quand même le clic avec l'instance que le serveur calculerait
    (campagne.utiliser.instance_modulo / instance_base) pour noter sa réponse."""
    u = lambda cle, defaut: R("campagne.utiliser." + cle, defaut)
    element, competence = entier(d, "element"), entier(d, "competence", 0)
    recette, forcer = entier(d, "recette", 0), str(d.get("forcer", "0")) in ("1", "true", "oui")
    e = bot.elements.get(element)
    case = e["case"] if e and e["case"] >= 0 else entier(d, "case", -1)
    offertes = [s for _, s in (e["actifs"] if e else [])]
    inst = next((i for i, s in (e["actifs"] if e else []) if s == competence), None)
    ctx["competences_offertes"] = offertes
    if inst is None:
        if not forcer:
            raise EchecGeste(KO, T("campagne.utiliser_non_offert",
                                   "le serveur ne propose pas la compétence {c} sur l'élément {e} (offertes : {o})",
                                   c=competence, e=element, o=offertes or "aucune"))
        inst = (element % int(u("instance_modulo", 900000))) + int(u("instance_base", 10000))
        ctx["mode"] = T("campagne.utiliser_force", "clic forcé (élément non déclaré avec cette compétence)")
    if case < 0:
        raise EchecGeste(KO, T("campagne.utiliser_sans_case", "élément {e} sans case connue", e=element))
    ch = await bot.marcher_a_cote(case)
    if ch is None:
        proche = await bot.marcher_au_plus_pres(case)
        if proche is None:
            raise EchecGeste(KO, T("campagne.utiliser_sans_chemin", "aucun chemin vers l'élément (case {case})", case=case))
    # D1b-251 : ouvert=<code> (ex. kci : coffre de maison) au lieu de l'atelier (kgq) ; garder=1 : ne pas refermer.
    code_ouvert = str(d.get("ouvert") or u("ouvert", "kgq"))
    # D1b-284 : tout code d'ouverture est écouté (ex. iyj : la fenêtre du puits des Songes), pas seulement ceux de
    # campagne.ops_evenements.
    _gp.ecouter(bot, code_ouvert)
    bot.vider_evenements()
    await bot.utiliser(element, inst)
    ouvert = await bot.attendre(lambda ev: ev[0] == code_ouvert, bot.delai("utiliser_ouverture_s", u("ouverture_s", 4)))
    if ouvert is None:     # clic forcé refusé : le serveur ne connaît pas l'élément, pas un bug (👀)
        raise EchecGeste(VOIR if forcer else KO, T("campagne.utiliser_pas_ouvert", "l'atelier ne s'ouvre pas (élément {e}, compétence {c})",
                               e=element, c=competence))
    ctx["atelier_ouvert"] = True
    if recette:
        await bot.envoyer(u("choisir", "kew"), proto.Pb().var(2, recette).fin())
        await asyncio.sleep(bot.delai("utiliser_apres_choix_s", u("apres_choix_s", 0.5)))
        bot.vider_evenements()
        await bot.envoyer(u("fabriquer", "kep"), proto.Pb().var(1, 1).var(2, 1).fin())
        res = await bot.attendre(lambda ev: ev[0] == u("resultat", "kdr"), bot.delai("utiliser_resultat_s", u("resultat_s", 5)))
        if res is None:
            raise EchecGeste(KO, T("campagne.utiliser_sans_resultat", "recette {r} : aucun résultat du serveur", r=recette))
        if not res[1]:     # kdr vide : « fabrication impossible » (WorkshopProtocol.BuildImpossible)
            raise EchecGeste(KO, T("campagne.utiliser_refuse", "recette {r} : fabrication refusée par le serveur", r=recette))
        ctx["recette"] = recette
        await asyncio.sleep(bot.delai("utiliser_apres_fabrication_s", u("apres_fabrication_s", 1)))
    if str(d.get("garder", "0")) in ("1", "true", "oui"):
        return
    await bot.envoyer(u("fermer", "kla"), b"")
    await asyncio.sleep(bot.delai("utiliser_apres_fermeture_s", u("apres_fermeture_s", 0.3)))


async def g_bord(bot, d, ctx):
    """D1b-52 : quitter la carte par un bord, comme le jeu (marche jusqu'à une case du bord en finissant
    tournée vers la sortie, jqi, puis jqk { f2: la voisine }). case= choisit la case du bord (celle qui
    fait arriver dans la bonne partie de la carte voisine) ; sans elle, la plus proche."""
    bords = R("campagne.bord.cotes", {"droite": ["RightMapId", 13, 0], "gauche": ["LeftMapId", 0, 4],
                                      "haut": ["TopMapId", -1, 6], "bas": ["BottomMapId", -2, 2]})
    cote = str(d.get("cote", "")).lower()
    if cote not in bords:
        raise EchecGeste(BOT, T("campagne.bord_cote_inconnu", "côté inconnu « {cote} » ({cotes})", cote=cote, cotes=", ".join(bords)))
    colonne, repere, sortie = bords[cote]
    # repère : colonne (0 ou 13) pour gauche/droite ; -1 = rangées du haut (< 28), -2 = rangées du bas (>= 532)
    au_bord = (lambda c: c < 28) if repere == -1 else (lambda c: c >= 532) if repere == -2 else (lambda c: c % 14 == repere)
    depart = bot.carte
    # D1b-82 : la voisine que demande le vrai jeu (données du client), sinon MapScrolls (réglage campagne.bord.voisines)
    voisine = None
    for source in R("campagne.bord.voisines", ["client", "MapScrolls"]):
        if source == "client":
            cle = R("campagne.bord.cles_client", {"droite": "right", "gauche": "left", "haut": "top", "bas": "bottom"}).get(cote)
            v = bot.monde.voisines_client(R("campagne.bord.fichier_client", "map_neighbours.json")).get(depart, {}).get(cle)
            voisine = (v,) if v else None
        else:
            with bot.monde._db() as c:
                voisine = c.execute(f"select {colonne} from MapScrolls where MapId=?", (depart,)).fetchone()
        if voisine and voisine[0]:
            break
    if not voisine or not voisine[0]:
        raise EchecGeste(KO, T("campagne.bord_sans_voisine", "pas de carte voisine à {cote} de la carte {carte}", cote=cote, carte=depart))
    pis = bot.monde.pisables.get(depart, set())
    vise = entier(d, "case", -1)
    candidats = [vise] if vise >= 0 else sorted((c for c in pis if au_bord(c)), key=lambda c: carte.distance(bot.case, c))
    ch = None
    for c in candidats[:R("campagne.bord.essais", 8)]:
        ch = carte.chemin(bot.case, c, pis)
        if ch:
            break
    if not ch:
        raise EchecGeste(KO, T("campagne.bord_sans_chemin", "aucun chemin jusqu'au bord {cote} (case {case})",
                               cote=cote, case=vise if vise >= 0 else "?"))
    pas = carte.pas_du_chemin(ch)
    pas[-1] = sortie << 12 | ch[-1]
    bot.vider_evenements()
    await bot.envoyer("jrw", proto.Pb().var(1, depart).paquet(2, pas).fin())
    bot.case = ch[-1]
    ev = await bot.attendre(lambda e: e[0] == "jsq", bot.delai("bord_jsq_base_s", 0.6) + bot.delai("bord_jsq_par_case_s", 0.35) * len(ch))
    if ev is None:
        await bot.passage_au_sol()
        await asyncio.sleep(bot.delai("bord_apres_jqi_s", 0.6))
    await bot.envoyer("jqk", proto.Pb().var(2, voisine[0]).fin())
    # D1b-82 : le serveur peut corriger la voisine demandée (WorldMoveHandler.Neighbour) : toute nouvelle carte compte
    arrivee = await bot.attendre(lambda e: e[0] == "jss" and e[1] != depart, bot.delai("porte_changement_carte_s", 12))
    if arrivee is None and bot.carte == depart:
        raise EchecGeste(KO, T("campagne.bord_refuse", "passage par le bord {cote} vers {carte} refusé", cote=cote, carte=voisine[0]))
    ctx["mode"] = T("campagne.mode_bord", "bord {cote} depuis la case {case}", cote=cote, case=ch[-1])
    await asyncio.sleep(bot.delai("apres_arrivee_s", 0.3))


# nom -> (fonction, clé quand le geste a une seule valeur sans « clé= »)
async def g_cliquer(bot, d, ctx):
    """D1b-235 : cliquer element=<n°> [competence=<n°>] [s=1] : un clic de joueur sur un élément de quête (autel,
    stèle…) : marche à côté, clique avec la compétence que le serveur déclare sur l'élément (la première, ou celle
    demandée), attend s secondes. Élément non déclaré par le serveur = KO (un vrai joueur ne peut pas le cliquer)."""
    element, competence = entier(d, "element"), entier(d, "competence", 0)
    e = bot.elements.get(element)
    actifs = e["actifs"] if e else []
    inst = next((i for i, s in actifs if not competence or s == competence), None)
    if inst is None:
        raise EchecGeste(KO, T("campagne.cliquer_non_offert", "le serveur ne déclare pas l'élément {e} cliquable sur cette carte",
                               e=element))
    case = e["case"]
    if case >= 0 and await bot.marcher_a_cote(case) is None and await bot.marcher_au_plus_pres(case) is None:
        raise EchecGeste(KO, T("campagne.utiliser_sans_chemin", "aucun chemin vers l'élément (case {case})", case=case))
    bot.vider_evenements()
    await bot.utiliser(element, inst)
    await asyncio.sleep(float(d.get("s", 1)))


GESTES = {"teleport": (g_teleport, "carte"), "cliquer": (g_cliquer, "element"), "marche": (g_marche, "case"), "porte": (g_porte, "element"),
          "recolter": (g_recolter, "element"), "chat": (g_chat, "texte"), "attendre": (g_attendre, "s"),
          # D1a-57
          "combat": (g_combat, "monstre"), "sort": (g_sort, "sort"), "fin-de-tour": (g_fin_de_tour, "tours"),
          "finir": (g_finir, "jouer"), "abandon": (g_abandon, "s"), "deconnexion": (g_deconnexion, "s"), "a-deux": (g_a_deux, "geste"),
          # D1a-64
          "variante": (g_variante, "sort"),
          # D1b-87
          "deux-recoltes": (g_deux_recoltes, "element"),
          # D1b-76
          "utiliser": (g_utiliser, "element"),
          # D1b-52
          "bord": (g_bord, "cote")}

# D1a-76 : les gestes qui manquaient (gestes_plus.py : parler, repondre, banque, deposer, utiliser-objet, envoyer, second,
# echange, groupe, second-combat, salle) ; relu à chaque « recharger »
import importlib as _importlib
import gestes_plus as _gp
_gp = _importlib.reload(_gp)
GESTES.update(_gp.gestes(__import__(__name__)))
# D1a-78 : ce qui se voit à l'écran (ecran.py : gestes ecran, ecran-verifier ; attendu « ecran »)
import ecran as _ec
_ec = _importlib.reload(_ec)
GESTES.update(_ec.gestes(__import__(__name__)))


# ─── état de départ ───────────────────────────────────────────────────────────────────

async def sortir_du_combat(bot):
    """D1a-56 : un cas précédent a lancé un combat (porte vers une salle à monstres, agression) : sans ça, toutes
    les téléportations suivantes échouent. La commande staff « commandes.gagner » le termine (réglage
    « campagne.sortir_combat ») ; toujours en combat après le délai : 🤖, le cas n'est pas joué."""
    if not (bot.combat.actif and R("campagne.sortir_combat", True)):
        return
    # D1a-82 tour 4 : .annuler d'abord (ni gagnant ni gain) : un .gagner inscrivait les défis encore en cours comme
    # faits (CharacterChallenges), et la salle ne les imposait plus au cas suivant. Puis .gagner si le combat tient.
    cmds = R("campagne.sortir_combat_commandes", None) or [R("commandes.annuler", ".annuler"), R("commandes.gagner", ".gagner")]
    sans_droit = personae.bot_persona(bot)[0] == "neuf"
    if sans_droit:
        cmds = [T("campagne.abandon_du_joueur", "abandon")]
    pas_en_combat = R("motifs.pas_en_combat", "pas en combat")
    bot.log(T("campagne.combat_sortie", "En combat au début du cas : {c}.", c=cmds[0]))
    for c in cmds:
        if not bot.combat.actif:
            break
        bot.vider_evenements()
        if sans_droit:
            await bot.envoyer("kme")        # D1a-89 : un joueur n'a pas de commande : il abandonne
        else:
            await bot.commande(c)
        fin = time.time() + bot.delai("sortie_combat_s", 10)
        while bot.combat.actif and time.time() < fin:
            ev = await bot.attendre(lambda e: e[0] == "texte", 0.3)
            if ev and re.search(R("motifs.combat_annule", r"Combat (?:#|n°)\d+ annulé"), ev[1]):
                # D1a-89 : annulé = fini (pas de jyg) ; attendre ici 10 s laissait un groupe agressif réattaquer
                bot.combat.remettre()
                await bot.attendre(lambda e: e[0] == "jss", R("pauses.campagne.retour_annule_attente", 5))
                break
            if ev and pas_en_combat in ev[1]:
                # D1a-76 : le serveur dit qu'il n'est pas en combat : l'état du bot est périmé, il est remis à zéro
                bot.log(T("campagne.combat_perime", "Le serveur dit : pas en combat ; état de combat du bot remis à zéro."))
                bot.combat.remettre()
                break
    if bot.combat.actif:
        raise EchecGeste(BOT, T("campagne.combat_coince", "toujours en combat après {c}", c=" puis ".join(cmds)))
    await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))


async def ranger_l_ecran(bot):
    """D1a-82 tour 2 : avec le jeu, au début de chaque cas, les fenêtres qu'un cas d'avant a laissées ouvertes (menu du
    clic droit, HDV, coffres, ensembles…) sont fermées par leur croix (sinon par le mod) : elles couvraient les boutons
    des cas suivants (« PlayerInventory pas ouverte après le clic sur btn_bag »). Réglage campagne.ranger_au_debut."""
    noms = R("campagne.ranger_au_debut", ["contextMenuRoot", "popup", "AuctionHouse", "SalesHistory", "drjf", "GuildChest",
                                          "Bank", "Craft", "SmithMagic", "FightResult", "LevelUp", "CharacterPresets",
                                          "CharacterPresetList", "TagEditor", "OutfitList", "Appearance", "FriendsUI",
                                          "PlayerInventory"])
    if not noms or getattr(bot, "moteur", "avec-jeu") != "avec-jeu" or not getattr(bot, "client", None):
        return
    try:
        releve = await _ec.demander(bot, None)
        ouvertes = [f.get("nom") for f in (releve or {}).get("fenetres", []) if f.get("affichee") and f.get("nom") in noms]
        ouvertes.reverse()      # la plus haute d'abord (le relevé va du fond vers le dessus) : sa croix n'est pas couverte
        if not ouvertes:
            return
        bot.log(T("campagne.rangement", "  rangement de l'écran : {f}", f=", ".join(ouvertes)))
        import gestes_ecran
        try:      # « __aucune__ » : au moins deux noms = rangement (une croix couverte est fermée par le mod)
            await gestes_ecran.g_fermer(bot, {"fenetre": "|".join(ouvertes + ["__aucune__"])}, {"_cas_id": "rangement"})
        except EchecGeste:
            cachables = R("campagne.gestes_ecran.cachables_par_le_mod", ["contextMenuRoot", "popup", "FightResult", "LevelUp",
                                                                          "Bank", "GuildChest", "Craft", "SmithMagic", "drjf"])
            await _ec.demander(bot, None, fermer=[f for f in ouvertes if f in cachables])
    except Exception as e:      # le rangement ne juge jamais un cas
        bot.log(f"  rangement de l'écran raté : {type(e).__name__}: {e}")


async def preparer(bot, cas, seance):
    for f in list(AVANT_CAS.values()):
        await f(bot)
    await sortir_du_combat(bot)
    ed = cas.get("etant_donne") or {}
    # D1a-89 : visé par un groupe agressif, on part avant de ranger l'écran (6 s) : l'attaque vient en 10 s
    await protections.s_eloigner(bot, ed.get("carte"), personae.bot_persona(bot)[0] != "neuf")
    await ranger_l_ecran(bot)
    # D1a-57 : le personnage du cas (personae.py) : admin, admin d'une classe, neuf (sans triche)
    try:
        p = await personae.assurer(bot, ed.get("personnage", "admin"), seance)
    except personae.ErreurPersona as e:
        raise EchecGeste(e.verdict, e.detail)
    neuf = p["type"] == "neuf"
    if neuf and (ed.get("objets") or ed.get("metiers") or ed.get("quete")):
        raise EchecGeste(BOT, T("campagne.neuf_sans_triche", "un personnage neuf n'a ni objets donnés, ni métiers, ni quête posée (pas de commande du staff)"))
    if neuf and ed.get("carte") and bot.carte != ed["carte"] and R("personae.neuf.a_pied", True) and "voyager" in GESTES:
        await GESTES["voyager"][0](bot, {"carte": ed["carte"]}, {})     # D1a-89 : il y va à pied, comme un joueur
    if neuf and ed.get("carte") and bot.carte != ed["carte"]:
        raise EchecGeste(BOT, T("campagne.neuf_ne_se_teleporte_pas", "un personnage neuf ne se téléporte pas : il est sur la carte {c}, le cas part de {v}",
                                c=bot.carte, v=ed["carte"]))
    if ed.get("quete"):
        await poser_quete(bot, ed["quete"])
    if not neuf and R("personae.admin.soigner_avant_combat", True) and any(lire_geste(g)[0] == "combat" for g in cas.get("quand") or []):
        # D1a-57 : une défaite laisse le personnage blessé (la vie remonte lentement) : soigné avant un cas de combat
        bot.vider_evenements()
        await bot.commande(R("commandes.soigner", ".soigner"))
        await bot.attendre(lambda e: e[0] == "texte", bot.delai("commande_reponse_s", 5))
    niveau = ed.get("metiers")
    if niveau and seance.get("metiers") != niveau:
        bot.vider_evenements()
        await bot.commande(R("commandes.metiers", ".oficios {niveau}").format(niveau=niveau))
        await bot.attendre(lambda e: e[0] == "texte", bot.delai("commande_reponse_s", 5))
        seance["metiers"] = niveau
    if ed.get("carte") and not neuf:        # D1a-89 : un joueur normal n'a pas de .teleport
        if bot.carte == ed["carte"] and R("campagne.reteleporter_meme_carte", True):
            # D1b-82 : déjà sur la carte (le cas d'avant y a fini) mais peut-être dans une autre partie que celle où
            # .teleport pose : la fiche compte sur la case du .teleport, on la refait
            bot.vider_evenements()
            await bot.commande(R("commandes.teleport", ".teleport {carte}").format(carte=ed["carte"]))
            await bot.attendre(lambda e: e[0] == "jss" and e[1] == ed["carte"], bot.delai("teleport_s", 20))
            await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))
        else:
            await g_teleport(bot, {"carte": ed["carte"]}, {})
    for o in ed.get("objets") or []:
        if isinstance(o, (int, str)) and str(o).isdigit():
            o = {"objet": int(o)}
        if not isinstance(o, dict) or "objet" not in o:
            # D1a-82 tour 2 : un objet écrit en phrase (« une arme équipée ») n'est pas un objet à donner : limite de la
            # fiche, pas une erreur Python (boss-0020)
            raise EchecGeste(BOT, T("campagne.objet_en_phrase", "objet de départ en phrase, pas un n° d'objet : « {o} »", o=o))
        await bot.commande(R("commandes.objet", ".item {objet} {quantite}").format(objet=o["objet"], quantite=o.get("quantite", 1)))
        await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))
    if ed.get("case") is not None:
        await g_marche(bot, {"case": ed["case"]}, {})


async def poser_quete(bot, q):
    """D1a-57 : l'état de quête de départ, par les commandes du staff (copie) : la quête effacée puis donnée
    (« .quete zero », « .quete donner »), puis ses étapes validées une à une jusqu'à l'étape voulue (« .quete finir »,
    `etapes_a_finir` fois, ou jusqu'à ce que la base dise l'étape voulue)."""
    if isinstance(q, (int, str)):
        q = {"quete": int(q)}
    qid = int(q["quete"])
    for cle in ("zero", "donner"):
        bot.vider_evenements()
        await bot.commande(R(f"commandes.quete_{cle}", ".quete " + cle + " {quete}").format(quete=qid))
        await bot.attendre(lambda e: e[0] == "texte", bot.delai("commande_reponse_s", 5))
    voulue = q.get("etape")
    for _ in range(int(q.get("etapes_a_finir", R("campagne.quete_etapes_max", 10) if voulue else 0))):
        v = lire_base(bot, "SELECT StepId FROM CharacterQuests WHERE CharacterId = :perso AND QuestId = %d" % qid, "world",
                      {"perso": bot.perso_choisi})
        if voulue is not None and str(v) == str(voulue):
            break
        bot.vider_evenements()
        await bot.commande(R("commandes.quete_finir", ".quete finir {quete}").format(quete=qid))
        await bot.attendre(lambda e: e[0] == "texte", bot.delai("commande_reponse_s", 5))
    if voulue is not None:
        v = lire_base(bot, "SELECT StepId FROM CharacterQuests WHERE CharacterId = :perso AND QuestId = %d" % qid, "world",
                      {"perso": bot.perso_choisi})
        if str(v) != str(voulue):
            raise EchecGeste(BOT, T("campagne.quete_pas_posee", "quête {q} : étape {v} au lieu de {e} après les commandes du staff",
                                    q=qid, v=v, e=voulue))


# ─── les attendus ─────────────────────────────────────────────────────────────────────

def requete_de(a):
    """La requête SQL d'un attendu (les raccourcis xp, quete, kamas en donnent une)."""
    t = a["type"]
    if t == "base":
        return a["requete"], a.get("base", "world")
    if t == "xp":
        if a.get("metier") is not None:
            return f"SELECT COALESCE(MAX(Experience), 0) FROM CharacterJobs WHERE CharacterId = :perso AND JobId = {int(a['metier'])}", "world"
        return "SELECT Experience FROM Characters WHERE Id = :perso", "world"
    if t == "kamas":
        return "SELECT Kamas FROM Characters WHERE Id = :perso", "world"
    if t == "quete":
        q = int(a["quete"])
        if a.get("finie"):
            return f"SELECT COALESCE(MAX(Completed), 0) FROM CharacterQuests WHERE CharacterId = :perso AND QuestId = {q}", "world"
        return f"SELECT StepId FROM CharacterQuests WHERE CharacterId = :perso AND QuestId = {q}", "world"
    return None, None


def requete_objet(o):
    """30/11 nuit : la quantité d'un objet dans le sac du personnage (mode sans jeu : le bot ne voit pas le butin)."""
    return f"SELECT COALESCE(SUM(Quantity), 0) FROM CharacterItems WHERE CharacterId = :perso AND Gid = {int(o)}"


def lire_base(bot, requete, base, valeurs):
    """Lecture seule de la copie des bases de l'atelier (jamais les vraies : le bot refuse de tourner dessus)."""
    f = bot.atelier / "bases" / f"{base}.db"
    with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
        r = c.execute(requete, {k: v for k, v in valeurs.items() if f":{k}" in requete}).fetchone()
    return None if r is None else r[0]


def journal_depuis(bot, depart):
    f = bot.atelier / R("chemins.journal_serveur", "logs/emulator_console.log")
    if not f.exists():
        return ""
    with open(f, "rb") as h:
        h.seek(depart)
        return h.read().decode("utf-8", "replace")


def debut_du_demarrage(bot):
    """D1a-82 tour 2 : où commence, dans le journal du serveur (écrit à la suite d'un démarrage à l'autre), le dernier
    démarrage : la dernière ligne qui contient la marque `campagne.journal_marque_demarrage` (0 si aucune)."""
    f = bot.atelier / R("chemins.journal_serveur", "logs/emulator_console.log")
    if not f.exists():
        return 0
    marque = R("campagne.journal_marque_demarrage", "ASTRESANG — SERVEUR").encode("utf-8")
    donnees = f.read_bytes()
    i = donnees.rfind(marque)
    if i < 0:
        return 0
    j = donnees.rfind(b"\n", 0, i)
    j = donnees.rfind(b"\n", 0, j) if j > 0 else j     # la ligne de « ===== » au-dessus de la marque
    return max(j + 1, 0)


def taille_journal(bot):
    f = bot.atelier / R("chemins.journal_serveur", "logs/emulator_console.log")
    return f.stat().st_size if f.exists() else 0


def attendu_attendu(a):
    """Ce que l'attendu demande, en mots (pour le détail)."""
    if "attendu" in a:
        return f"= {a['attendu']}"
    if a.get("hausse"):
        return T("campagne.en_hausse", "en hausse")
    if "difference" in a:
        return f"+{a['difference']}"
    if a.get("finie"):
        return T("campagne.finie", "finie")
    if "etape" in a:
        return f"= {a['etape']}"
    return "?"


async def verifier(bot, a, ctx, valeurs, avant):
    """Rend (bon, détail)."""
    t = a.get("type")
    if t == "carte":
        bon = bot.carte == int(a["egal"])
        if bon:
            return True, T("campagne.carte_ok", "carte {c}", c=bot.carte)
        if bot.carte == ctx["carte_depart"]:
            return False, T("campagne.carte_rien", "{mode} : rien ne se passe (toujours sur la carte {c})", mode=ctx.get("mode", ""), c=bot.carte)
        return False, T("campagne.carte_ko", "{mode} : arrivé sur {c} au lieu de {v}", mode=ctx.get("mode", ""), c=bot.carte, v=a["egal"])
    if t == "case":
        case = bot.case
        pis = bot.monde.pisables.get(bot.carte, set())
        if a.get("marchable", True) and case not in pis:
            return False, T("campagne.case_non_marchable", "case {case} non marchable", case=case) + "#ko"
        vise = int(a.get("pres_de", -1))
        ecart = carte.distance(case, vise) if 0 <= vise < carte.CASES and case >= 0 else 0
        if ecart > int(a.get("ecart_max", R("seuils.porte_ecart_max_cases", 3))):
            return False, T("campagne.case_loin", "case {case} à {n} cases de {v}", case=case, n=ecart, v=vise)
        return True, T("campagne.case_ok", "case {case}", case=case)
    if t == "objet":
        o, mini = int(a["objet"]), int(a.get("min", 1))
        recu = sum(q for (ob, q) in ctx["objets"] if ob == o)
        autres = sorted({ob for (ob, q) in ctx["objets"] if ob != o})
        if recu < mini and id(a) in avant:
            # 30/11 nuit : sans jeu, le bot ne voit pas les objets gagnés en fin de combat : la hausse en base les compte
            # (comme anomalies-rotation-0002 : CharacterItems du personnage)
            fin = time.monotonic() + R("campagne.base_attente_s", 3)
            while True:
                v = lire_base(bot, requete_objet(o), "world", valeurs)
                gagne = (v or 0) - (avant[id(a)] or 0)
                if gagne >= mini or time.monotonic() > fin:
                    break
                await asyncio.sleep(R("campagne.base_pas_s", 0.3))
            if gagne >= mini:
                return True, T("campagne.objet_ok_base", "{q} × objet {o} (en base)", q=gagne, o=o)
        if recu >= mini:
            return True, T("campagne.objet_ok", "{q} × objet {o}", q=recu, o=o)
        return False, T("campagne.objet_ko", "objet {o} : {q} reçu(s) (attendu {m} au moins)", o=o, q=recu, m=mini) + \
            (T("campagne.objet_autres", " ; reçu à la place : {a}", a=autres) if autres else "")
    if t == "message":
        texte = " | ".join(ctx["messages"])
        return (a["contient"] in texte), T("campagne.message", "message « {m} »", m=a["contient"])
    if t == "ecran":
        return await _ec.verifier(bot, a, ctx)      # D1a-78
    if t == "journal":
        texte = ctx.get("journal_cas", ctx["journal"]) if a.get("_auto") else ctx["journal"]
        if "motif" in a and R("campagne.motif_ids_negatifs", True):
            # D1a-82 tour 2 : un n° de groupe de monstres est négatif (« Le groupe #-3 disparaît ») : « #\d+ » d'une
            # fiche prend aussi le signe moins
            a = {**a, "motif": a["motif"].replace(r"#\d+", r"#-?\d+")}
        if "absent" in a:
            if a.get("_auto"):
                # D1a-82 tour 3 (lot 3) : lignes que le bot provoque lui-même (le jeu qu'il ferme coupe le Zaap : « TTransportException »)
                sauf = R("campagne.journal_absent_sauf", ["[Zaap] Erreur de traitement Thrift : TTransportException"])
                texte = "\n".join(l for l in texte.splitlines() if not any(x in l for x in sauf))
            vus = [m for m in a["absent"] if m in texte]
            if vus:
                ligne = next((l for l in texte.splitlines() if any(m in l for m in vus)), "")
                return False, T("campagne.journal_erreur", "journal du serveur : {l}", l=ligne.strip()[:160])
            return True, ""
        if "nombre_max" in a:
            vu = len(re.findall(a["motif"], texte)) if "motif" in a else texte.count(a["contient"])
            return vu <= int(a["nombre_max"]), T("campagne.journal_nombre_max", "journal « {m} » : {v} fois (au plus {n})",
                                                 m=a.get("motif") or a.get("contient"), v=vu, n=a["nombre_max"])
        if "nombre" in a:
            # D1a-57 : la ligne doit apparaître exactement « nombre » fois (deux joueurs sur le même objet : une seule récolte)
            vu = len(re.findall(a["motif"], texte)) if "motif" in a else texte.count(a["contient"])
            return vu == int(a["nombre"]), T("campagne.journal_nombre", "journal « {m} » : {v} fois (attendu {n})",
                                             m=a.get("motif") or a.get("contient"), v=vu, n=a["nombre"])
        if "motif" in a:
            return bool(re.search(a["motif"], texte)), T("campagne.journal_motif", "journal « {m} »", m=a["motif"])
        return (a["contient"] in texte), T("campagne.journal_contient", "journal « {m} »", m=a["contient"])
    if t in AUTRES_ATTENDUS:
        return await AUTRES_ATTENDUS[t](bot, a, ctx)
    requete, base = requete_de(a)
    if requete is None:
        return False, T("campagne.type_inconnu", "type d'attendu inconnu : {t}", t=t) + "#bot"
    fin = time.monotonic() + R("campagne.base_attente_s", 3)
    while True:
        v = lire_base(bot, requete, base, valeurs)
        a0 = avant.get(id(a))
        if "attendu" in a:
            bon = str(v) == str(a["attendu"])
        elif a.get("hausse"):
            bon = v is not None and (a0 is None or v > a0)
        elif "difference" in a:
            bon = v is not None and a0 is not None and v - a0 == a["difference"]
        elif a.get("finie"):
            bon = bool(v)
        elif "etape" in a:
            bon = str(v) == str(a["etape"])
        else:
            bon = v is not None
        if bon or time.monotonic() > fin:
            break
        await asyncio.sleep(R("campagne.base_pas_s", 0.3))
    quoi = T("campagne.base_nom", "base ({t})", t=t)
    return bon, f"{quoi} : {a0 if a0 is not None else ''}{' → ' if a0 is not None else ''}{v} ({T('campagne.attendu', 'attendu')} {attendu_attendu(a)})"


# ─── le moteur (D1a-56) ───────────────────────────────────────────────────────────────

def moteur_joue(bot, cas, seance):
    """Ce moteur (bot.moteur : avec-jeu ou sans-jeu) joue-t-il ce cas ? D'après son « mode » et
    campagne.moteurs de reglages.json ; « tous_modes=1 » dans l'ordre joue tout (comparaison)."""
    params = seance.get("params") or {}
    if params.get("tous_modes") == "1":
        return True
    moteur = getattr(bot, "moteur", "avec-jeu")
    mode = cas.get("mode") or "avec-jeu"
    regle = R(f"campagne.moteurs.{moteur}", {}) or {}
    if mode in regle.get("modes", ["avec-jeu", "sans-jeu"] if moteur == "avec-jeu" else ["sans-jeu"]):
        return True
    return mode == "avec-jeu" and seance.get("categorie") in (regle.get("categories_validees") or [])


# ─── un cas ───────────────────────────────────────────────────────────────────────────

async def un_cas(bot, cas, seance):
    ligne = {"id": cas["id"], "quoi": f"{cas['id']} · {cas.get('titre', '')}", "mode": "", "verdict": OK, "detail": ""}
    if cas.get("actif") is False:
        return {**ligne, "verdict": RETIRE, "detail": T("campagne.retire", "cas retiré (actif: false)")}
    if cas.get("mode") == "humain":
        return {**ligne, "verdict": HUMAIN, "detail": T("campagne.humain", "seul un humain peut juger : pas joué")}
    if cas.get("mode") and cas["mode"] not in R("campagne.modes_joues", ["avec-jeu", "sans-jeu"]):
        return {**ligne, "verdict": BOT, "detail": T("campagne.mode_inconnu", "mode « {m} » inconnu", m=cas["mode"])}
    if not moteur_joue(bot, cas, seance):
        return {**ligne, "verdict": AUTRE, "detail": T("campagne.autre_moteur", "mode « {m} » : pas joué par le moteur {moteur}",
                                                         m=cas.get("mode") or "avec-jeu", moteur=getattr(bot, "moteur", "avec-jeu"))}
    ctx = {"objets": [], "messages": [], "avertissements": [], "mode": "", "carte_depart": 0, "journal": "",
           "combats": 0, "perdu": False, "_cas_id": cas.get("id", "cas")}
    t0 = time.monotonic()
    combat_avant = combat_mod.dernier_combat(bot)
    journal_preparation = taille_journal(bot)
    try:
        await preparer(bot, cas, seance)
        bot.presse = personae.comportement(cas) == "presse"      # D1a-57 : le joueur pressé
        ctx["carte_depart"] = bot.carte
        valeurs = {"perso": bot.perso_choisi, "compte": bot.compte_id, "carte": (cas.get("etant_donne") or {}).get("carte")}
        attendus = list(cas.get("alors") or [])
        if not cas.get("journal_libre"):
            attendus.append({"type": "journal", "absent": R("campagne.journal_absent", ["Exception"]),
                             "si_echec": R("campagne.journal_absent_si_echec", VOIR), "_auto": True})
        # valeurs « avant » pour les attendus en hausse ou en différence
        avant = {}
        for a in attendus:
            requete, base = requete_de(a)
            if requete and (a.get("hausse") or "difference" in a):
                avant[id(a)] = lire_base(bot, requete, base, valeurs)
            elif a.get("type") == "objet" and getattr(bot, "moteur", "avec-jeu") == "sans-jeu":
                # 30/11 nuit : sans jeu, l'objet gagné se lit en base (verifier, type « objet »)
                avant[id(a)] = lire_base(bot, requete_objet(int(a["objet"])), "world", valeurs)
        # D1a-57 : « journal_depuis »: "preparation" juge aussi ce que le serveur a écrit pendant la préparation (création d'un personnage)
        debut_du_cas = taille_journal(bot)
        depart_journal = journal_preparation if cas.get("journal_depuis") == "preparation" else debut_du_cas
        if cas.get("journal_depuis") == "demarrage":     # D1a-82 tour 2 : depuis le dernier démarrage du serveur
            depart_journal = debut_du_demarrage(bot)
        ctx["_journal_depart"] = depart_journal
        bot.registre = ctx
        for g in cas.get("quand") or []:
            nom, d = lire_geste(g)
            if nom is None or nom not in GESTES:
                raise EchecGeste(BOT, T("campagne.geste_inconnu", "geste inconnu du bot : « {g} »", g=d.get("texte", g)))
            await jouer_le_geste(bot, nom, d, ctx)
        if bot.combat.actif and ctx["combats"] and not ctx.get("combat_annule"):
            # D1a-57 : un combat lancé par le cas et pas fini par ses gestes : le joueur de combat le finit
            if R("campagne.combat_a_la_fin", "jouer") == "jouer":
                await finir_le_combat(bot, ctx, placer=False)
        if ctx.get("_second_combat"):
            await _gp.resultat_du_second(bot, ctx)      # D1a-76 : le combat joué par le second (groupe à deux)
        if ctx.get("_allies_combat"):
            await _groupe_fin(bot, ctx, "resultats")    # 1/12 après-midi : les combats des alliés c, d (gestes_groupe.py)
        if ctx.get("groupe") and not ctx["groupe"].get("quitte") and R("campagne.gestes_plus.groupe.quitter_a_la_fin", True)                 and not cas.get("garder_groupe"):     # D1a-82 tour 2 : « garder_groupe »: true = le cas suivant le reprend
            await _gp.g_quitter_groupe(bot, {}, ctx)    # D1a-76 : le groupe du cas ne suit pas les cas suivants
        if ctx["combats"] and bot.combat.resultat is not None and not bot.combat.resultat.get("gagne") and not ctx.get("abandon"):
            ctx["perdu"] = True             # D1a-57 : défaite pendant les gestes (le monstre a tué le joueur)
        if bot.presse:
            await asyncio.sleep(R("personae.presse.attente_finale_s", 3))
            bot.presse = False
        await asyncio.sleep(bot.delai("journal_attente_s", R("campagne.journal_attente_s", 1.0)))
        bot.registre = None
        ctx["journal"] = journal_depuis(bot, depart_journal)
        # D1a-82 tour 2 : le contrôle automatique des erreurs (« Exception ») ne juge que les lignes écrites pendant le
        # cas, même quand les attendus lisent depuis le démarrage (journal_depuis) : une erreur d'avant n'est pas à lui
        ctx["journal_cas"] = journal_depuis(bot, debut_du_cas) if depart_journal < debut_du_cas else ctx["journal"]
        pire, details, bons = OK, [], []
        for a in attendus:
            bon, detail = await verifier(bot, a, ctx, valeurs, avant)
            if bon:
                if detail and not a.get("_auto"):
                    bons.append(detail)
                continue
            v = a.get("si_echec", KO)
            if detail.endswith("#ko") or detail.endswith("#bot") or detail.endswith("#" + VOIR):   # D1a-78 : #a-voir
                detail, v = detail.rsplit("#", 1)
            details.append(detail)
            if GRAVITE[v] > GRAVITE[pire]:
                pire = v
        if cas.get("humain_reste"):
            # D1a-89 : le bot a joué les gestes, ses attendus ne prouvent pas tout le titre : jamais OK tout seul
            ctx["avertissements"].append(T("campagne.humain_reste", "reste à l'œil : {q}", q=cas["humain_reste"]))
        if pire == OK and ctx["avertissements"]:
            pire = VOIR
        if pire in (KO, VOIR) and ctx["perdu"]:
            # D1a-57 : combat perdu (ou pas fini) par le joueur simple et un attendu raté : limite du bot, pas KO
            pire = BOT
            details.insert(0, T("campagne.combat_perdu", "combat perdu ou pas fini par le joueur de combat"))
        texte = " ; ".join(details + ctx["avertissements"]) if pire != OK else " ; ".join(bons)
        ligne.update({"verdict": pire, "detail": texte})
    except EchecGeste as e:
        ligne.update({"verdict": e.verdict, "detail": e.detail})
    except asyncio.CancelledError:
        raise
    except Exception as e:  # une erreur du bot n'est jamais un KO du serveur
        bot.log("  erreur du bot : " + traceback.format_exc().strip().replace("\n", " / ")[-400:])
        ligne.update({"verdict": BOT, "detail": T("campagne.erreur_bot", "erreur du bot : {e}", e=f"{type(e).__name__}: {e}")})
    finally:
        bot.registre = None
        bot.presse = False
    if ctx.get("allies"):
        await _groupe_fin(bot, ctx, "quitter")          # 1/12 après-midi : les alliés c, d quittent le groupe du cas
    # D1a-79 : un geste raté (🤖, ❌) ne laisse pas le groupe du cas formé : sinon, au cas suivant, le second est
    # « déjà dans un groupe » et le geste groupe donne un faux ❌ (vu par D1a-78, combat)
    if ctx.get("groupe") and not ctx["groupe"].get("quitte") and R("campagne.gestes_plus.groupe.quitter_a_la_fin", True):
        try:
            await _gp.g_quitter_groupe(bot, {}, ctx)
        except asyncio.CancelledError:
            raise
        except Exception as e:
            bot.log("  " + T("campagne.groupe_pas_quitte", "groupe du cas pas quitté : {e}", e=f"{type(e).__name__}: {e}"))
    # D1a-57 : la graine de chaque combat du cas (bases\combats.db de l'atelier), rejouable par Astresang Rejeu
    if ctx.get("combats") or bot.combat.actif or combat_mod.dernier_combat(bot) > combat_avant:
        graines = await combat_mod.graines_apres(bot, combat_avant, bot.perso_choisi)
        if graines:
            ligne["combats"] = graines
            ligne["graine"] = graines[0]["graine"]
            ligne["detail"] = (ligne["detail"] or "") + combat_mod.texte_graines(graines)
            # D1b-236 : une victoire exigée (journal « … : victoire ») doit être celle du personnage du bot : le journal
            # du serveur est commun à tous les bots de l'atelier, la victoire d'un autre suffisait (faux OK vus le 30/11).
            if (ligne.get("verdict") == OK and R("campagne.victoire_du_perso", True)
                    and any(a.get("type") == "journal" and "victoire" in str(a.get("motif", "")) for a in cas.get("alors", []))):
                gagnes = [combat_mod.perso_gagne(bot, x["numero"], bot.perso_choisi) for x in graines]
                gagne_n = [x["numero"] for x, ok_ in zip(graines, gagnes) if ok_]
                if gagne_n and R("campagne.victoire_controle_rapide", True):
                    # D1b-236 (DV.209) : le boss doit avoir joué (3 rondes au moins, un sort au moins)
                    boss_ = {int(b) for q in cas.get("quand", []) for m in re.findall(r"\bboss=([\d,]+)", str(q)) for b in m.split(",") if b}
                    trop = combat_mod.victoire_trop_rapide(bot, gagne_n[-1], boss_)
                    if trop:
                        ligne["verdict"] = BOT
                        ligne["trop_rapide"] = True
                        ligne["detail"] = trop + " ; " + (ligne["detail"] or "")
                if True not in gagnes:        # 30/11 : sans combat du personnage gagné et lu dans combats.db, pas de victoire
                    ligne["verdict"] = BOT
                    ligne["detail"] = T("campagne.victoire_autre", "aucun combat du personnage gagné dans combats.db (la victoire du journal peut être celle d'un autre bot)") + " ; " + (ligne["detail"] or "")
    if (ligne.get("verdict") == OK and not ligne.get("combats") and R("campagne.victoire_du_perso", True)
            and any(a.get("type") == "journal" and "victoire" in str(a.get("motif", "")) for a in cas.get("alors", []))):
        ligne["verdict"] = BOT
        ligne["detail"] = T("campagne.victoire_sans_combat", "victoire exigée, mais aucun combat du personnage dans combats.db") + " ; " + (ligne["detail"] or "")
    for k in ("combat_infos", "journal_combat", "second", "avant_deconnexion", "apres_deconnexion", "reprise_combat",
              "dialogue", "depots", "objets_utilises", "seconds", "groupe", "echange", "second_combat", "second_resultat", "allies", "allies_resultats",
              "defi_choisi", "envoyes", "ecrans"):
        if ctx.get(k) is not None:
            ligne[k] = ctx[k]
    ligne["personnage"] = personae.nom_lisible(personae.lire_cle(personae.bot_persona(bot)))
    ligne["mode"] = ctx.get("mode", "")
    ligne["moteur"] = getattr(bot, "moteur", "avec-jeu")
    ligne["duree_s"] = round(time.monotonic() - t0, 1)
    return ligne


# ─── la campagne ──────────────────────────────────────────────────────────────────────

def fichier_reprise(bot, categorie):
    return getattr(bot, "sorties", config.ICI) / R("chemins.journaux", "journaux") / f"campagne-{bot.nom}-{Path(categorie).stem}.json"


async def jouer(bot, params, lignes):
    categorie = params.get("categorie", "")
    fiche, f = lire_fiche(categorie)
    tous = fiche.get("cas", [])
    liste = choisir(tous, params)
    reprise = fichier_reprise(bot, categorie)
    # D1a-64 : le journal de reprise garde toujours les cas déjà notés (avant : une campagne sans reprendre=1 le
    # réécrivait avec ses seuls cas) ; reprendre=1 décide seulement si un cas déjà noté est sauté.
    faits = json.loads(reprise.read_text("utf-8")).get("faits", {}) if reprise.exists() else {}
    sauter = faits if params.get("reprendre") == "1" else {}
    bot.etat_scenario.update({"total": len(liste), "categorie": fiche.get("categorie", categorie),
                              "fiche": str(f), "cas_dans_la_fiche": len(tous)})
    bot.log(T("campagne.debut", "Campagne {c} : {n} cas à jouer sur {t} dans la fiche.", c=fiche.get("categorie"), n=len(liste), t=len(tous)))
    seance = {"params": params, "categorie": fiche.get("categorie", Path(categorie).stem)}
    bot.etat_scenario["moteur"] = getattr(bot, "moteur", "avec-jeu")
    for i, cas in enumerate(liste, 1):
        bot.etat_scenario["fait"] = i - 1
        if cas["id"] in sauter:
            lignes.append(sauter[cas["id"]])
            continue
        l = await un_cas(bot, cas, seance)
        lignes.append(l)
        faits[cas["id"]] = l
        reprise.write_text(json.dumps({"categorie": categorie, "faits": faits}, ensure_ascii=False), "utf-8")
        bot.log(f"[{i}/{len(liste)}] {ICONES.get(l['verdict'], '·')} {l['quoi']} — {l['detail']}")
        await asyncio.sleep(bot.delai("pause_entre_cas_s", R("campagne.pause_entre_cas_s", 0.2)))
    bot.etat_scenario["fait"] = len(liste)
    return T("campagne.titre", "Campagne {c} ({n} cas)", c=fiche.get("titre") or fiche.get("categorie"), n=len(liste))


def resumer(res, dossier):
    """Le résumé : 20 lignes au plus (campagne.resume_lignes_max). C'est le seul texte à lire."""
    lignes = res["lignes"]
    p = res.get("params", {})
    n = {v: sum(1 for l in lignes if l["verdict"] == v) for v in (OK, KO, BOT, VOIR, HUMAIN, RETIRE, AUTRE)}
    joues = n[OK] + n[KO] + n[BOT] + n[VOIR]
    filtres = " ".join(f"{k}={v}" for k, v in p.items() if k != "categorie")
    duree = res.get("duree_s", 0)
    moteurs = sorted({l.get("moteur") for l in lignes if l.get("moteur")})
    out = [T("campagne.resume_titre", "Campagne {c} : {j} cas joués{f}, {m} min {s} s.",
             c=p.get("categorie", "?"), j=joues, f=f" ({filtres})" if filtres else "", m=duree // 60, s=duree % 60)
           + (T("campagne.resume_moteur", " Moteur : {m}.", m=", ".join(moteurs)) if moteurs else ""),
           T("campagne.resume_compte", "✅ {ok} OK · ❌ {ko} KO serveur · 🤖 {bot} limite du bot · 👀 {voir} À voir",
             ok=n[OK], ko=n[KO], bot=n[BOT], voir=n[VOIR])
           + (T("campagne.resume_humains", " · {h} humain(s) et {r} retiré(s) non joués", h=n[HUMAIN], r=n[RETIRE]) if n[HUMAIN] or n[RETIRE] else "")
           + (T("campagne.resume_autre_moteur", " · {a} pour l'autre moteur (mode), non joués", a=n[AUTRE]) if n[AUTRE] else "")]
    maxi = int(R("campagne.resume_lignes_max", 20))
    a_lister = [l for l in lignes if l["verdict"] == KO] + [l for l in lignes if l["verdict"] == BOT] + \
               [l for l in lignes if l["verdict"] == VOIR]
    place = maxi - len(out) - 1
    for l in a_lister[:place if len(a_lister) <= place else place - 1]:
        out.append(f"{ICONES[l['verdict']]} {l['id']} : {l['detail']}"[:220])
    if len(a_lister) > place:
        out.append(T("campagne.resume_reste", "… et {n} autre(s) : voir le rapport.", n=len(a_lister) - (place - 1)))
    out.append(T("campagne.resume_rapport", "Rapport : {d}", d=Path(dossier) / "rapport.html"))
    return "\n".join(out[:maxi])
