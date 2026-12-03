"""Les scénarios du bot (portes, recolte, groupes, donjon, trajet, quete, sorts, percepteur, double,
duo) et la campagne de fiches de cas (campagne.py, D1a-55). Chacun laisse un rapport dans
rapports/<date>-<scénario>/ : rapport.html, resultats.json, bot.log, trafic.log, serveur.log
(+ resume.txt pour une campagne).

Verdicts (D1a-55) : ok ✅, ko ❌ (KO serveur), bot 🤖 (limite du bot), a-voir 👀.
"""
import asyncio
import datetime as dt
import html
import json
import sqlite3
import time
from pathlib import Path

import campagne
import combat as combat_graine
import carte
import proto
from config import R, T

ICI = Path(__file__).resolve().parent
TOUS = ("portes", "recolte", "groupes", "donjon", "trajet", "double", "quete", "sorts", "percepteur", "duo")

OK, KO, BOT, VOIR = "ok", "ko", "bot", "a-voir"
VERDICTS = (OK, KO, BOT, VOIR, campagne.HUMAIN, campagne.RETIRE, campagne.AUTRE)


async def lancer(bot, nom, params):
    debut = dt.datetime.now()
    suffixe = nom + (f"-{Path(params['categorie']).stem}" if nom == "campagne" and params.get("categorie") else "")
    if R("rapports_avec_nom_du_bot", True) and getattr(bot, "nom", None):
        suffixe += f"-{bot.nom}"      # D1a-79 : plusieurs bots lancés la même seconde n'écrivent plus dans le même dossier
    dossier = getattr(bot, "sorties", ICI) / R("chemins.rapports", "rapports") / f"{debut:%Y-%m-%d_%H-%M-%S}-{suffixe}"
    dossier.mkdir(parents=True, exist_ok=True)
    console = bot.atelier / R("chemins.journal_serveur", "logs/emulator_console.log")
    depart_console = console.stat().st_size if console.exists() else 0
    bot.scenario = {"log": open(dossier / "bot.log", "w", encoding="utf-8"),
                    "trafic": open(dossier / "trafic.log", "w", encoding="utf-8")}
    lignes = []
    # D1b-45 : les options du combat (invocs=0, priorite=, distance=, glyphes=0, bon_glyphe=) valent pour
    # tous les scénarios qui se battent (combat.Combat.option).
    bot.options_combat = dict(params)
    bot.etat_scenario = {"nom": nom, "params": params, "fait": 0, "total": 0, "dossier": str(dossier)}
    titre = nom
    try:
        if nom == "campagne":
            titre = await campagne.jouer(bot, params, lignes)
        elif nom == "portes":
            titre = await portes(bot, params, lignes)
        elif nom == "groupes":
            titre = await groupes(bot, params, lignes)
        elif nom == "donjon":
            titre = await donjon(bot, params, lignes)
        elif nom == "trajet":
            titre = await trajet(bot, params, lignes)
        elif nom == "double":
            titre = await double(bot, params, lignes)
        elif nom == "quete":
            titre = await quete(bot, params, lignes)
        elif nom == "sorts":
            titre = await sorts(bot, params, lignes)
        elif nom == "percepteur":
            titre = await percepteur(bot, params, lignes)
        elif nom == "duo":
            titre = await duo(bot, params, lignes)
        else:
            titre = await recolte(bot, params, lignes)
    except asyncio.CancelledError:
        bot.log("Scénario arrêté.")
    except Exception as e:
        # D1a-55 : une erreur Python du bot est une limite du bot, jamais un KO du serveur
        bot.log(f"Scénario interrompu : {type(e).__name__}: {e}")
        lignes.append({"verdict": BOT, "quoi": T("rapport.scenario", "scénario"),
                       "detail": T("rapport.interrompu", "interrompu (erreur du bot) : {e}", e=f"{type(e).__name__}: {e}")})
    fin = dt.datetime.now()
    compte = {v: sum(1 for l in lignes if l["verdict"] == v) for v in VERDICTS}
    res = {"scenario": nom, "titre": titre, "params": params, "debut": debut.isoformat(timespec="seconds"),
           "fin": fin.isoformat(timespec="seconds"), "duree_s": round((fin - debut).total_seconds()),
           "compte": compte, "lignes": lignes}
    (dossier / "resultats.json").write_text(json.dumps(res, ensure_ascii=False, indent=1), "utf-8")
    if console.exists():
        with open(console, "rb") as f:
            f.seek(depart_console)
            (dossier / "serveur.log").write_bytes(f.read())
    (dossier / "rapport.html").write_text(page(res), "utf-8")
    for f in ("log", "trafic"):
        bot.scenario[f].close()
    bot.scenario = None
    bot.etat_scenario.update({"fini": True, "compte": compte, "rapport": str(dossier / "rapport.html")})
    if nom == "campagne":
        resume = campagne.resumer(res, dossier)
        (dossier / "resume.txt").write_text(resume + "\n", "utf-8")
        bot.etat_scenario["resume"] = resume
    bot.log(f"Rapport : {dossier / 'rapport.html'} ({compte[OK]} ok, {compte[KO]} ko, {compte[BOT]} bot, {compte[VOIR]} à voir).")
    return res


# ─── portes ─────────────────────────────────────────────────────────────────────────

def choisir_portes(bot, params):
    toutes = bot.monde.portes()
    if "cartes" in params:
        voulues = {int(x) for x in params["cartes"].split(",")}
        toutes = [p for p in toutes if p["carte"] in voulues]
    if "zone" in params:
        zones = {int(x) for x in params["zone"].split(",")}
        toutes = [p for p in toutes if (bot.monde.position(p["carte"]) or (0, 0, -1))[2] in zones]
    if "type" in params:     # type d'interactif : -1 pour les passages sans élément déclaré
        types = {int(x) for x in params["type"].split(",")}
        toutes = [p for p in toutes if p["type"] in types]
    toutes = toutes[int(params.get("debut", 0)):]
    return toutes[:int(params.get("n", R("defauts.portes_n", 20)))]


async def portes(bot, params, lignes):
    liste = choisir_portes(bot, params)
    bot.etat_scenario["total"] = len(liste)
    bot.log(f"Portes : {len(liste)} à essayer.")
    toutes = bot.monde.portes() if params.get("retour") == "1" else []
    for i, p in enumerate(liste, 1):
        bot.etat_scenario["fait"] = i - 1
        lignes.append(await une_porte(bot, p))
        l = lignes[-1]
        bot.log(f"[{i}/{len(liste)}] {l['verdict'].upper()} {l['quoi']} — {l['detail']}")
        if toutes and l["verdict"] != KO:
            # La porte de retour : sur la carte d'arrivée, un passage qui ramène à la carte de départ.
            retour = [r for r in toutes if r["carte"] == p["vers_carte"] and r["vers_carte"] == p["carte"]]
            if not retour:
                lignes.append({"verdict": VOIR, "quoi": f"retour de {p['vers_carte']} vers {p['carte']}",
                               "detail": "aucune porte de retour dans les données (sens unique ?)"})
            else:
                retour.sort(key=lambda r: carte.distance(bot.case, r["case"]) if bot.case >= 0 else 0)
                r = await une_porte(bot, retour[0])
                r["quoi"] = "retour : " + r["quoi"]
                lignes.append(r)
                bot.log(f"      {r['verdict'].upper()} {r['quoi']} — {r['detail']}")
    bot.etat_scenario["fait"] = len(liste)
    return f"Portes ({len(liste)})"


async def une_porte(bot, p):
    quoi = f"carte {p['carte']} élément {p['element']} (case {p['case']}) → {p['vers_carte']}"
    ligne = {"quoi": quoi, "porte": p}
    if not await bot.aller(p["carte"]):
        return {**ligne, "verdict": KO, "detail": "téléportation sur la carte de départ impossible"}
    el = bot.elements.get(p["element"])
    bot.vider_evenements()
    if el and el["actifs"]:
        inst = next((i for i, s in el["actifs"] if s == p["habilite"]), el["actifs"][0][0])
        vise = el["case"] if el["case"] >= 0 else p["case"]
        if await bot.marcher_a_cote(vise) is None:
            return {**ligne, "verdict": KO, "detail": f"aucun chemin jusqu'à côté de la porte (case {vise})"}
        await bot.utiliser(p["element"], inst)
        mode = "clic sur la porte"
    else:
        if await bot.marcher(p["case"]) is None:
            return {**ligne, "verdict": KO, "detail": f"aucun chemin jusqu'à la case de la porte ({p['case']})",
                    "mode": "passage au sol"}
        # Le jeu suit la marche et, arrivé, demande lui-même à passer (jqi) : on attend ça d'abord.
        mode = "passage au sol"
        ev = await bot.attendre(lambda e: e[0] == "jss" and e[1] != p["carte"], R("delais.porte_jqi_du_jeu_s", 6))
        if ev is None and bot.carte == p["carte"]:
            await bot.passage_au_sol()
            mode = "passage au sol (jqi du bot)"
    ligne["mode"] = mode
    ev = (bot.carte != p["carte"] and bot.en_jeu.is_set()) or \
        await bot.attendre(lambda e: e[0] == "jss" and e[1] != p["carte"], R("delais.porte_changement_carte_s", 12))
    if ev is None:
        return {**ligne, "verdict": KO, "detail": f"{mode} : rien ne se passe (pas de changement de carte)",
                "messages": bot.messages[-3:]}
    await asyncio.sleep(R("delais.apres_arrivee_s", 0.3))
    arrivee, case = bot.carte, bot.case
    ligne.update({"arrivee": arrivee, "case_arrivee": case})
    if arrivee != p["vers_carte"]:
        return {**ligne, "verdict": KO, "detail": f"{mode} : arrivé sur {arrivee} au lieu de {p['vers_carte']}"}
    pisable = case in bot.monde.pisables.get(arrivee, set())
    ecart = carte.distance(case, p["vers_case"]) if 0 <= p["vers_case"] < carte.CASES and case >= 0 else 0
    if not pisable:
        return {**ligne, "verdict": KO, "detail": f"{mode} : bonne carte, mais case {case} non marchable"}
    if ecart > R("seuils.porte_ecart_max_cases", 3):
        return {**ligne, "verdict": VOIR, "detail": f"{mode} : bonne carte, case {case} à {ecart} cases de {p['vers_case']}"}
    return {**ligne, "verdict": OK, "detail": f"{mode} : arrivé sur {arrivee}, case {case}"}


# ─── récolte ────────────────────────────────────────────────────────────────────────

async def recolte(bot, params, lignes):
    if "cartes" in params:
        cartes = [int(x) for x in params["cartes"].split(",")]
        nom = "cartes choisies"
    else:
        zone = int(params.get("zone", R("defauts.recolte_zone", 445)))
        cartes = bot.monde.cartes_de_sous_zone(zone)
        nom = f"sous-zone {zone}"
    attendues = bot.monde.ressources_attendues
    niveau = int(params.get("oficios", R("seuils.metiers_niveau", 200)))
    if niveau:
        bot.vider_evenements()
        await bot.commande(R("commandes.metiers", ".oficios {niveau}").format(niveau=niveau))
        await bot.attendre(lambda e: e[0] == "texte", R("delais.commande_reponse_s", 5))
    bot.etat_scenario["total"] = len(cartes)
    bot.log(f"Récolte de la {nom} : {len(cartes)} cartes.")
    for i, m in enumerate(cartes, 1):
        bot.etat_scenario["fait"] = i - 1
        prevues = attendues(m)
        if not await bot.aller(m):
            lignes.append({"verdict": KO, "quoi": f"carte {m}", "carte": m,
                           "detail": "téléportation impossible", "prevues": len(prevues)})
            continue
        res = [(el, e) for el, e in bot.elements.items() if e["type"] in bot.monde.types_recolte]
        vus = {el for el, _ in res}
        manquantes = [e for e in prevues if e not in vus]
        bot.log(f"Carte {m} : {len(res)} ressources déclarées, {len(prevues)} prévues par les données.")
        if manquantes:
            lignes.append({"verdict": VOIR, "quoi": f"carte {m}", "carte": m,
                           "detail": f"{len(manquantes)} ressource(s) des données absente(s) de la carte : {manquantes[:8]}"})
        res.sort(key=lambda x: carte.distance(bot.case, x[1]["case"]) if x[1]["case"] >= 0 else 99)
        for el, e in res:
            lignes.append(await une_ressource(bot, m, el, e))
            l = lignes[-1]
            bot.log(f"  {l['verdict'].upper()} {l['quoi']} — {l['detail']}")
        if not res and not prevues:
            lignes.append({"verdict": OK, "quoi": f"carte {m}", "carte": m, "detail": "aucune ressource sur cette carte"})
    bot.etat_scenario["fait"] = len(cartes)
    return f"Récolte, {nom}"


async def une_ressource(bot, m, el, e):
    info = bot.monde.types_recolte[e["type"]]
    quoi = f"carte {m} élément {el} (objet {info['objeto']}, case {e['case']})"
    base = {"quoi": quoi, "carte": m, "element": el, "objet": info["objeto"]}
    if not e["actifs"]:
        return {**base, "verdict": VOIR, "detail": f"pas récoltable (état {e['etat']}, déjà épuisée ou niveau)"}
    if e["case"] < 0:
        return {**base, "verdict": KO, "detail": "ressource sans case sur la carte"}
    de_loin = None
    if await bot.marcher_a_cote(e["case"]) is None:
        # Aucune case marchable à côté d'après les données du serveur : on s'approche au plus
        # près et on clique quand même, pour savoir si le serveur la donne malgré tout.
        proche = await bot.marcher_au_plus_pres(e["case"])
        if proche is None:
            return {**base, "verdict": KO, "detail": f"aucun chemin vers la ressource (case {e['case']})"}
        de_loin = carte.distance(proche, e["case"])
    bot.vider_evenements()
    t0 = time.monotonic()
    await bot.utiliser(el, e["actifs"][0][0])
    debut = await bot.attendre(lambda ev: ev[0] in ("iwn", "texte"), R("delais.recolte_debut_s", 4))
    if debut is None or debut[0] == "texte":
        return {**base, "verdict": KO, "detail": "clic sans effet" + (f" : {debut[1]}" if debut else "")}
    gain = await bot.attendre(lambda ev: ev[0] == "itn", R("delais.recolte_gain_s", 8))
    if gain is None:
        return {**base, "verdict": KO, "detail": "geste commencé mais rien reçu"}
    duree = time.monotonic() - t0
    await bot.attendre(lambda ev: ev[0] == "iwf" and ev[1] == el, R("delais.recolte_etat_s", 2))
    if gain[1] != info["objeto"]:
        return {**base, "verdict": KO, "detail": f"objet {gain[1]} reçu au lieu de {info['objeto']}"}
    if de_loin is not None:
        return {**base, "verdict": VOIR, "quantite": gain[2],
                "detail": f"{gain[2]} × objet {gain[1]}, mais récoltée à {de_loin} cases : aucune case "
                          f"marchable à côté d'après les cartes du serveur (données de cases ou ressource mal placée ?)"}
    return {**base, "verdict": OK, "quantite": gain[2], "detail": f"{gain[2]} × objet {gain[1]} en {duree:.1f} s"}


# ─── combats ────────────────────────────────────────────────────────────────────────

async def mettre_niveau(bot, params):
    """niveau=N : .level N (copie) ; vita=1 : tout le capital en vitalité, comme le ferait un joueur
    dans sa fiche (krc { f4: points de vitalité }, StatsHandler : la répartition complète)."""
    niveau = int(params.get("niveau", 0))
    if niveau:
        bot.vider_evenements()
        await bot.commande(R("commandes.niveau", ".level {niveau}").format(niveau=niveau))
        motif = R("motifs.points_disponibles", r"Points disponibles : (\d+)/(\d+)")
        import re
        ev = await bot.attendre(lambda e: e[0] == "texte" and re.search(motif, e[1]), R("delais.commande_reponse_s", 5))
        await asyncio.sleep(R("pauses.scenarios.mettre_niveau_1", 1))
        if ev and params.get("vita", "1") == "1":
            m = re.search(motif, ev[1])
            if m:
                await bot.envoyer("krc", proto.Pb().var(4, int(m.group(2))).fin())
                await asyncio.sleep(R("pauses.scenarios.mettre_niveau_2", 1))
                bot.log(T("niveau.capital_mis_en_vitalite", "Capital mis en vitalité : {v} points.", v=m.group(2)))


async def un_combat(bot, gid, quoi, delai=None):
    """Attaque le groupe gid de la carte comme un joueur (marche à côté, clic), joue le combat,
    attend le retour sur la carte. Rend une ligne du rapport."""
    g = bot.groupes.get(gid, {})
    base = {"quoi": quoi, "carte": bot.carte, "groupe": gid, "monstres": g.get("monstres", [])}
    case = bot.acteurs.get(gid, -1)
    if case >= 0:
        await bot.marcher_a_cote(case)
    t0 = time.monotonic()
    combat_avant = combat_graine.dernier_combat(bot)      # D1a-57 : la graine du combat, notée au rapport
    bot.vider_evenements()
    await bot.envoyer("hqa", proto.Pb().var(1, gid).fin())
    ev = await bot.attendre(lambda e: e[:2] == ("combat", "placement"), R("pauses.scenarios.un_combat_attente_1", 20))
    if ev is None:
        return {**base, "verdict": KO, "pas_de_placement": True, "detail": T("combat_simple.le_combat_ne_commence", "le combat ne commence pas (pas de placement)"),
                "messages": bot.messages[-3:]}
    cb = bot.combat
    cb.essai_ligne = getattr(bot, "essai_ligne", False)
    res = await cb.jouer(delai or R("delais.combat_s", 600))
    if cb.resultat_essai:
        bot.essai_ligne = False
        bot.resultats_essais = getattr(bot, "resultats_essais", []) + [cb.resultat_essai]
    duree = time.monotonic() - t0
    retour = True
    if res is not None:
        retour = await bot.attendre(lambda e: e[0] == "jss", R("pauses.scenarios.un_combat_attente_3", 30))
    await asyncio.sleep(R("pauses.scenarios.un_combat_2", 1.0))
    graines = await combat_graine.graines_apres(bot, combat_avant, bot.perso_choisi)
    infos = {"duree_s": round(duree), "tours": cb.tours, "sorts": cb.lances, "refus": cb.refus,
             "jxy_du_jeu": cb.jxy_du_jeu, "soins": getattr(cb, "soins", 0), "invocations": getattr(cb, "invocations", 0),
             "degats": cb.degats_faits, "journal": cb.journal[-80:], "resultat": res,
             "combats": graines, "graine": graines[0]["graine"] if graines else None}
    if res is None and getattr(cb, "fantome", None) is not None:
        # D1a-89 : ce n'est pas une limite du bot : un mort qui rejoue empêche tout joueur de finir le combat
        return {**base, **infos, "verdict": KO,
                "detail": T("combat_simple.fantome", "le serveur fait jouer le combattant {q}, qu'il a annoncé mort : le "
                            "combat ne peut pas finir ({tours} tours)", q=cb.fantome, tours=cb.tours)
                + combat_graine.texte_graines(graines)}
    if res is None:
        # D1a-57 : un combat pas fini par le joueur simple est une limite du bot (règle de la campagne), pas un KO
        return {**base, **infos, "verdict": BOT, "detail": T("combat_simple.pas_de_fin_de", "pas de fin de combat après {round_duree} s ({tours} tours)", round_duree=round(duree), tours=cb.tours)
                + combat_graine.texte_graines(graines)}
    butin = ", ".join(T("combat_simple.q_objet_o", "{q} × objet {o}", q=q, o=o) for o, q in res["objets"]) or T("combat_simple.rien", "rien")
    texte = (T("combat_simple.v_en_round_duree", "{v} en {round_duree} s, {tours} tours, {lances} sorts ({degats_faits} dommages), XP +{xp}, {kamas} kamas, butin : {butin}", v='gagné' if res['gagne'] else 'PERDU', round_duree=round(duree), tours=cb.tours, lances=cb.lances, degats_faits=cb.degats_faits, xp=res['xp'], kamas=res['kamas'], butin=butin))
    if cb.refus:
        texte += T("combat_simple.refus_geste_s_refuse", " ; {refus} geste(s) refusé(s) par le serveur", refus=cb.refus)
    if cb.tours_prives:
        texte += T("combat_simple.tours_prives_tour_s", " ; {tours_prives} tour(s) sans rien pouvoir faire (PA, PM ou portée retirés)", tours_prives=cb.tours_prives)
    if getattr(cb, "pris_glyphe", 0):
        texte += T("combat_simple.pris_glyphe_glyphe_s", " ; {pris_glyphe} glyphe(s) ennemi(s) déclenché(s) sur le bot", pris_glyphe=cb.pris_glyphe)
    if getattr(cb, "bloque", False):
        texte += T("combat_simple.bloque_six_tours_sans", " ; BLOQUÉ (six tours sans rien pouvoir faire), le bot a abandonné")
    if cb.jxy_du_jeu:
        texte += T("combat_simple.le_jeu_a_voulu", " ; le jeu a voulu passer seul {jxy_du_jeu} tour(s) du joueur (retenu par le bot)", jxy_du_jeu=cb.jxy_du_jeu)
    if retour is None:
        texte += T("combat_simple.pas_revenu_sur_la", " ; pas revenu sur la carte après le combat")
    texte += combat_graine.texte_graines(graines)
    # D1a-33 : un personnage d'essai renforcé (plus de 100 000 PV) ne se repose que sous 20 % de sa vie :
    # sinon, 5 minutes perdues après chaque combat pour une vie dont il n'a pas besoin.
    renforce, part = R("seuils.repos_vie_renforce", 100000), R("seuils.repos_part_renforce", 0.2)
    if res["gagne"] and retour is not None and bot.vie_max and bot.vie < bot.vie_max:
        objet = cb.option("manger", "") or R("combat.manger.objet", "")
        if str(objet).isdigit() and int(objet):
            mange = await manger(bot, int(objet))
            if mange:
                texte += T("combat_simple.mange", " ; mange {n} × objet {o}", n=mange, o=objet)
    if res["gagne"] and bot.vie_max and bot.vie < bot.vie_max and (bot.vie_max <= renforce or bot.vie < bot.vie_max * part):
        # comme un joueur : attendre que la vie remonte (1 point par demi-seconde, ConnectionProtocol)
        repos = min(R("seuils.repos_max_s", 300), (bot.vie_max - bot.vie) * R("seuils.repos_s_par_point", 0.5) + 2)
        texte += T("combat_simple.vie_vie_vie_max", " ; vie {vie}/{vie_max}, repos {round_repos} s", vie=bot.vie, vie_max=bot.vie_max, round_repos=round(repos))
        await asyncio.sleep(repos)
    verdict = OK if res["gagne"] and retour is not None else KO
    if res["gagne"] and cb.refus:
        verdict = VOIR
    if not res["gagne"]:
        # D1a-55 : un combat perdu ou abandonné par le joueur simple est d'abord une limite du bot
        # (il ne soigne pas, n'invoque pas, abandonne après six tours bloqués) : 🤖, pas ❌.
        verdict = BOT
    return {**base, **infos, "verdict": verdict, "detail": texte}


async def manger(bot, objet):
    """D1a-89 : comme un joueur entre deux salles, des doubles clics sur ce qui rend de la vie (effet 110, lu dans la
    copie). Le sac est garni par commandes.objet, comme la clef du donjon ; le serveur, lui, soigne et retire l'objet
    comme pour n'importe qui. Rend combien d'objets mangés (0 : rien ne rend de vie, on se repose)."""
    import math
    base = bot.atelier / "bases" / "world.db"

    def lire(sql, *valeurs):
        c = sqlite3.connect(f"file:{base.as_posix()}?mode=ro", uri=True, timeout=5)
        try:
            return c.execute(sql, valeurs).fetchone()
        finally:
            c.close()
    r = lire("select coalesce(max(e.DiceNum), 0) from ItemTemplates t, json_each(t.Data, '$.possibleEffects.Array') j "
             "join ItemEffects e on e.Rid = json_extract(j.value, '$.rid') where t.Id=? and e.EffectId=110", objet)
    if not r or not r[0]:
        return 0
    n = min(int(R("combat.manger.fois_max", 60)), math.ceil((bot.vie_max - bot.vie) / r[0]))
    sql = "select Uid from CharacterItems where CharacterId=? and Gid=? and Position=? order by Uid limit 1"
    sac = int(R("campagne.gestes_plus.position_sac", 63))
    a = lire("select coalesce(sum(Quantity), 0) from CharacterItems where CharacterId=? and Gid=?", bot.perso_choisi, objet)
    if a[0] < n:
        bot.vider_evenements()
        await bot.commande(R("commandes.objet", ".item {objet} {quantite}").format(objet=objet, quantite=n - a[0]))
        await bot.attendre(lambda e: e[0] in ("texte", "itn"), R("pauses.scenarios.manger_attente_1", 5))
        await asyncio.sleep(R("pauses.scenarios.manger_1", 0.5))
    faits = 0
    for _ in range(n):
        uid = lire(sql, bot.perso_choisi, objet, sac)
        if not uid:
            break
        bot.vider_evenements()
        await bot.envoyer(R("campagne.gestes_plus.utiliser_objet.op", "iuu"),
                          proto.Pb().var(R("campagne.gestes_plus.utiliser_objet.champ_uid", 3), uid[0]).fin())
        if not await bot.attendre(lambda e: e[0] in ("ium", "ivj", "iua", "itc"), R("pauses.scenarios.manger_attente_2", 3)):
            break
        faits += 1
        await asyncio.sleep(R("pauses.scenarios.manger_2", 0.25))
    if faits:
        bot.vie = min(bot.vie_max, bot.vie + faits * r[0])
    return faits


def combats_de_quete(atelier):
    """Les combats à vagues des quêtes, lus comme le serveur : la fiche, puis complements.json."""
    dossier = Path(atelier) / "datos" / "meca-donjon" / "quetes"
    plus = json.loads((dossier / "complements.json").read_text("utf-8"))["combats"]
    out = {}
    for f in dossier.glob("*-[0-9]*.json"):
        d = json.loads(f.read_text("utf-8"))
        for c in d["combats"]:
            cle = f"{d['quete']['id']}/{c['id']}"
            l, co = c.get("lancement") or {}, plus.get(cle, {})
            out[cle] = {"pnj": l.get("pnj") or co.get("pnj"), "reponse": l.get("reponse"), "type": l.get("type", "pnj"),
                        "carte": l.get("carte") or co.get("carte"), "nom": c.get("nom")}
    return out


async def trouver_pnj(bot, pnj, delai=15):
    fin = time.monotonic() + delai
    while time.monotonic() < fin:
        for ident, modele in bot.pnj.items():
            if modele == pnj:
                return ident
        await asyncio.sleep(R("pauses.scenarios.trouver_pnj_1", 0.3))
    return None


async def parler_au_pnj(bot, pnj):
    ident = await trouver_pnj(bot, pnj)
    if ident is None:
        return None, None
    case = bot.acteurs.get(ident, -1)
    if case >= 0:
        await bot.marcher_a_cote(case)
    bot.vider_evenements()
    await bot.parler(ident)
    return ident, await bot.attendre(lambda e: e[0] == "ios", 10)


def chemin_de_reponse(arbre, reponse):
    """Les réponses à donner, depuis la première phrase, pour arriver à celle qui offre `reponse`."""
    phrases = {l["message"]: l for l in arbre["lines"]}
    a_voir, vus = [(arbre.get("opening") or arbre["lines"][0]["message"], [])], set()
    while a_voir:
        message, chemin = a_voir.pop(0)
        if message in vus or message not in phrases:
            continue
        vus.add(message)
        for choix in phrases[message]["choices"]:
            if choix["reply"] == reponse:
                return chemin
            if choix.get("next"):
                a_voir.append((choix["next"], chemin + [choix["reply"]]))
    return None


async def suivre_reponses(bot, chemin):
    """Donne ces réponses l'une après l'autre ; rend la dernière question reçue, ou None."""
    ev = None
    for reponse in chemin:
        await bot.repondre(reponse)
        ev = await bot.attendre(lambda e: e[0] == "ios", 6)
        if ev is None:
            return None
    return ev


async def sorts(bot, params, lignes):
    """Les sorts appris auprès d'un PNJ (D1a-53), de datos/sorts_apprenables.json : va au PNJ, suit
    la conversation, vérifie qu'un sort à coût reste caché sans les objets, les donne (.item, copie),
    l'apprend, puis lit la base de l'atelier. seul=<sort> : un seul sort."""
    fiches = json.loads((bot.atelier / "datos" / "sorts_apprenables.json").read_text("utf-8"))["sorts"]
    arbres = json.loads((bot.atelier / "content" / "npcs" / "dialogues.json").read_text("utf-8"))["dialogues"]
    if params.get("seul"):
        fiches = [f for f in fiches if str(f["sort"]) == str(params["seul"])]
    bot.etat_scenario["total"] = len(fiches)
    params.setdefault("niveau", "200")
    await mettre_niveau(bot, params)

    def appris(sort):
        c = sqlite3.connect(f"file:{bot.atelier / 'bases' / 'world.db'}?mode=ro", uri=True)
        try:
            return c.execute("select count(*) from CharacterSpellChoices where PairId=? and SpellId=?",
                             (-sort, sort)).fetchone()[0] > 0
        finally:
            c.close()

    for fiche in fiches:
        sort, nom, reponse = fiche["sort"], fiche["nom"], fiche["reponse"]
        arbre = next(a for a in arbres if a["npc"] == fiche["pnj"] and a.get("map"))
        chemin = chemin_de_reponse(arbre, reponse)
        if not await bot.aller(arbre["map"]):
            lignes.append({"verdict": KO, "quoi": nom, "detail": T("sorts.carte_map_inaccessible", "carte {map} inaccessible", map=arbre['map'])})
            continue
        await asyncio.sleep(R("pauses.scenarios.sorts_1", 1))
        ident, ev = await parler_au_pnj(bot, fiche["pnj"])
        if ident is None or ev is None:
            lignes.append({"verdict": KO, "quoi": nom, "detail": T("sorts.pnj_pnj_absent_ou", "PNJ {pnj} absent ou muet sur {map}", pnj=fiche['pnj'], map=arbre['map'])})
            continue
        if fiche["cout"] and chemin is not None:
            fin = await suivre_reponses(bot, chemin) if chemin else ev
            cachee = fin is not None and reponse not in fin[2]
            lignes.append({"verdict": OK if cachee else KO, "quoi": T("sorts.nom_sans_les_objets", "{nom} : sans les objets", nom=nom),
                           "detail": T("sorts.reponses_offertes_v_attendu", "réponses offertes {v}, attendu sans {reponse}", v=fin[2] if fin else None, reponse=reponse)})
            await bot.envoyer("kla", b"")
            await bot.attendre(lambda e: e[0] == "kld", R("pauses.scenarios.sorts_attente_6", 5))
            for cout in fiche["cout"]:
                bot.vider_evenements()
                await bot.commande(R("commandes.objet", ".item {objet} {quantite}").format(objet=cout['objet'], quantite=cout['quantite']))
                await bot.attendre(lambda e: e[0] in ("texte", "itn"), R("pauses.scenarios.sorts_attente_8", 5))
            ident, ev = await parler_au_pnj(bot, fiche["pnj"])
        ev = (await suivre_reponses(bot, chemin) if chemin else ev) if ev else None
        if ev is None or reponse not in ev[2]:
            lignes.append({"verdict": KO, "quoi": nom, "detail": T("sorts.reponse_reponse_pas_offerte", "réponse {reponse} pas offerte : {ev}", reponse=reponse, ev=ev)})
            continue
        bot.vider_evenements()
        await bot.repondre(reponse)
        suite = await bot.attendre(lambda e: e[0] in ("ios", "kld"), R("pauses.scenarios.sorts_attente_2", 6))
        while suite is not None and suite[0] == "ios" and suite[2]:
            await bot.repondre(suite[2][0])
            suite = await bot.attendre(lambda e: e[0] in ("ios", "kld"), R("pauses.scenarios.sorts_attente_7", 6))
        await asyncio.sleep(R("pauses.scenarios.sorts_3", 0.5))
        ok = appris(sort)
        lignes.append({"verdict": OK if ok else KO, "quoi": T("sorts.nom_sort_appris_aupres", "{nom} ({sort}) appris auprès du PNJ {pnj}", nom=nom, sort=sort, pnj=fiche['pnj']),
                       "detail": T("sorts.carte_map_base_v", "carte {map}, base {v}, messages {v2}", map=arbre['map'], v='écrite' if ok else 'sans ligne', v2=bot.messages[-2:])})
        bot.etat_scenario["fait"] += 1
    if params.get("sortie") and await bot.aller(R("ids.carte_nid_kwakwa", 64754688)):   # l'organisateur fait sortir
        await asyncio.sleep(R("pauses.scenarios.sorts_4", 1))
        _, ev = await parler_au_pnj(bot, R("ids.pnj_organisateur_kwakwa", 1404))
        await bot.repondre(R("ids.reponse_sortie_kwakwa", 8555))
        arrivee = await bot.attendre(lambda e: e[0] == "jss", R("pauses.scenarios.sorts_attente_5", 8))
        lignes.append({"verdict": OK if arrivee and bot.carte == R("ids.carte_sortie_nid_kwakwa", 185861122) else KO, "quoi": T("sorts.sortie_du_nid_du", "sortie du Nid du Kwakwa"),
                       "detail": T("sorts.question_ev_carte_carte", "question {ev}, carte {carte}", ev=ev, carte=bot.carte)})
    return T("sorts.sorts_appris_aupres_d", "Sorts appris auprès d'un PNJ : {len_fiches}", len_fiches=len(fiches))


async def quete(bot, params, lignes):
    """Les combats à vagues d'une quête, le personnage y étant déjà (D1a-35, D1a-35b) :
    « quete combats=2414/SOS-C1,2414/SOS-C2 [parler=<pnj>@<carte>] ». Va sur la carte du combat, le lance
    comme sa fiche le dit (parler au PNJ, cliquer un élément, ou rien : agression à l'arrivée), le joue, note."""
    combats = combats_de_quete(bot.atelier)
    voulus = [c for c in params.get("combats", "").split(",") if c]
    # sans=12750,… : des sorts à ne pas lancer (une zone qui toucherait l'allié qu'il faut garder en vie).
    bot.combat.sans_sorts = {int(s) for s in params.get("sans", "").split(",") if s}
    await mettre_niveau(bot, params)
    bot.etat_scenario["total"] = len(voulus)
    # prendre=<pnj>@<carte> (D1b-43) : la quête se prend d'abord chez son donneur, par la réponse que
    # datos/meca-donjon/quetes/prise.json lui donne (sinon la première offerte).
    if params.get("prendre"):
        pnj, carte_d = (int(x) for x in params["prendre"].split("@"))
        prises = bot.atelier / "datos" / "meca-donjon" / "quetes" / "prise.json"
        voulue = 0
        quetes_voulues = {c.split("/")[0] for c in voulus}
        if prises.exists():
            for num, q in json.loads(prises.read_text("utf-8")).get("quetes", {}).items():
                if quetes_voulues and num not in quetes_voulues:
                    continue
                for d in q.get("donneurs", []):
                    if d["pnj"] == pnj and d["carte"] == carte_d and not voulue:
                        voulue = d["reponse"]
        ok = await bot.aller(carte_d)
        await asyncio.sleep(R("pauses.scenarios.quete_1", 1.5))
        ident, ev = await parler_au_pnj(bot, pnj) if ok else (None, None)
        offertes = ev[2] if ev else []
        choisie = voulue if voulue in offertes else (offertes[0] if offertes else 0)
        bot.log(T("quete.prendre_la_quete_chez", "Prendre la quête chez {pnj} sur {carte_d} : question {v}, réponses {offertes}, je choisis {choisie}.", pnj=pnj, carte_d=carte_d, v=ev[1] if ev else None, offertes=offertes, choisie=choisie))
        lignes.append({"quoi": T("quete.prendre_la_quete_chez_2", "prendre la quête chez le PNJ {pnj} sur {carte_d}", pnj=pnj, carte_d=carte_d),
                       "verdict": OK if ev and voulue and voulue in offertes else KO,
                       "detail": T("quete.reponses_offertes_offertes_reponse", "réponses offertes {offertes}, réponse de la quête {voulue}", offertes=offertes, voulue=voulue)})
        if choisie:
            bot.vider_evenements()
            await bot.repondre(choisie)
            await bot.attendre(lambda e: e[0] == "kld", R("pauses.scenarios.quete_attente_5", 5))
            await asyncio.sleep(R("pauses.scenarios.quete_6", 1))
    for n, cle in enumerate(voulus):
        c = combats[cle]
        bot.etat_scenario["fait"] = n
        base = {"quoi": T("quete.cle_nom_type_v", "{cle_} « {nom} » : {type} {v} sur {carte}", cle_=cle, nom=c['nom'], type=c['type'], v=c['pnj'] or '', carte=c['carte']), "carte": c["carte"]}
        bot.vider_evenements()
        ok_aller = await bot.aller(c["carte"])
        reponse = None
        if c["type"] == "agression":
            ev = await bot.attendre(lambda e: e[:2] == ("combat", "placement"), R("pauses.scenarios.quete_attente_7", 25))
        else:
            if not ok_aller:
                lignes.append({**base, "verdict": KO, "detail": T("quete.teleportation_ratee", "téléportation ratée")})
                continue
            await asyncio.sleep(R("pauses.scenarios.quete_8", 1.5))
            if c["type"] == "element":
                el = next(iter(bot.elements.items()), None)
                if el is None:
                    lignes.append({**base, "verdict": KO, "detail": T("quete.aucun_element_sur_la", "aucun élément sur la carte")})
                    continue
                if el[1].get("case", -1) >= 0:
                    await bot.marcher_a_cote(el[1]["case"])
                bot.vider_evenements()
                await bot.utiliser(el[0], el[1]["actifs"][0][0] if el[1].get("actifs") else 0)
            else:
                ident, ev = await parler_au_pnj(bot, c["pnj"])
                if ident is None:
                    lignes.append({**base, "verdict": KO, "detail": T("quete.pnj_absent_de_la", "PNJ absent de la carte (vus : {pnj})", pnj=bot.pnj)})
                    continue
                if ev is None:
                    lignes.append({**base, "verdict": KO, "detail": T("quete.le_pnj_ne_repond", "le PNJ ne répond pas")})
                    continue
                offertes = ev[2]
                reponse = c["reponse"] or (offertes[0] if offertes else 0)
                bot.log(T("quete.cle_question_v_reponses", "{cle_} : question {v}, réponses {offertes}, je choisis {reponse}.", cle_=cle, v=ev[1], offertes=offertes, reponse=reponse))
                bot.vider_evenements()
                await bot.repondre(reponse)
            ev = await bot.attendre(lambda e: e[:2] == ("combat", "placement"), R("pauses.scenarios.quete_attente_9", 25))
        if ev is None:
            lignes.append({**base, "verdict": KO, "detail": T("quete.le_combat_ne_commence", "le combat ne commence pas (réponse {reponse})", reponse=reponse),
                           "messages": bot.messages[-3:]})
            continue
        cb = bot.combat
        t0 = time.monotonic()
        res = await cb.jouer(int(params.get("delai", 900)))
        duree = round(time.monotonic() - t0)
        if res is None:
            lignes.append({**base, "verdict": KO, "detail": T("quete.pas_de_fin_apres", "pas de fin après {duree} s ({tours} tours)", duree=duree, tours=cb.tours),
                           "journal": cb.journal[-40:]})
            continue
        await bot.attendre(lambda e: e[0] == "jss", R("pauses.scenarios.quete_attente_2", 30))
        await asyncio.sleep(R("pauses.scenarios.quete_3", 1.5))
        allies = sum(1 for i, f in cb.combattants.items() if f.get("monstre") and cb.equipe_de(i) == 0)
        texte = (T("quete.v_en_duree_s", "{v} en {duree} s, {tours} tours, {lances} sorts, {degats_faits} dommages, {allies} allié(s)", v='gagné' if res['gagne'] else 'PERDU', duree=duree, tours=cb.tours, lances=cb.lances, degats_faits=cb.degats_faits, allies=allies) + (T("quete.reponse_reponse", ", réponse {reponse}", reponse=reponse) if reponse else ""))
        lignes.append({**base, "verdict": OK if res["gagne"] else KO, "detail": texte, "resultat": res,
                       "journal": cb.journal[-40:]})
        bot.log(f"{cle} : {texte}")
    if params.get("parler"):
        pnj, carte = params["parler"].split("@")
        ok = await bot.aller(int(carte))
        await asyncio.sleep(R("pauses.scenarios.quete_4", 1.5))
        ident, ev = await parler_au_pnj(bot, int(pnj))
        lignes.append({"quoi": T("quete.reparler_au_pnj_pnj", "reparler au PNJ {pnj} sur {carte}", pnj=pnj, carte=carte), "verdict": OK if ok and ev else KO,
                       "detail": T("quete.reponses_offertes_v", "réponses offertes {v}", v=ev[2] if ev else None)})
        if ev and ev[2]:
            bot.vider_evenements()
            await bot.repondre(ev[2][-1])
            await bot.attendre(lambda e: e[0] == "kld", R("pauses.scenarios.quete_attente_10", 5))
    bot.etat_scenario["fait"] = len(voulus)
    return T("quete.quetes_a_vagues_v", "Quêtes à vagues : {v}", v=', '.join(voulus))


async def groupes(bot, params, lignes):
    """Tuer N groupes de monstres dans une sous-zone (ou sur des cartes données)."""
    if "cartes" in params:
        cartes = [int(x) for x in params["cartes"].split(",")]
        nom = T("groupes.cartes_choisies", "cartes choisies")
    else:
        zone = int(params.get("zone", R("defauts.groupes_zone", 445)))
        cartes = bot.monde.cartes_de_sous_zone(zone)
        nom = T("groupes.sous_zone_zone", "sous-zone {zone}", zone=zone)
    n = int(params.get("n", R("defauts.groupes_n", 5)))
    await mettre_niveau(bot, params)
    bot.essai_ligne = params.get("triche") == "ligne"
    # D1a-29 : « ouverture=13774:pres,13803:moi passif=1 » (voir combat.jouer_ouverture).
    bot.combat.ouverture = [tuple(o.split(":")) for o in params.get("ouverture", "").split(",") if o]
    bot.combat.ouverture = [(int(s), q) for s, q in bot.combat.ouverture]
    bot.combat.passif = params.get("passif") == "1"
    bot.etat_scenario["total"] = n
    bot.log(T("groupes.groupes_n_combats_dans", "Groupes : {n} combats dans la {nom} ({len_cartes} cartes).", n=n, nom=nom, len_cartes=len(cartes)))
    faits, essais = 0, 0
    while faits < n and essais < len(cartes) * 3:
        m = cartes[essais % len(cartes)]
        essais += 1
        if not await bot.aller(m):
            continue
        await asyncio.sleep(R("pauses.scenarios.groupes_1", 0.5))
        if not bot.groupes:
            continue
        gid = min(bot.groupes, key=lambda g: (len(bot.groupes[g]["monstres"]),
                                              carte.distance(bot.case, bot.acteurs.get(g, bot.case))))
        bot.etat_scenario["fait"] = faits
        l = await un_combat(bot, gid, T("groupes.combat_v_carte_m", "combat {v} : carte {m}, groupe {gid} ({v2} monstres)", v=faits + 1, m=m, gid=gid, v2=len(bot.groupes.get(gid, {}).get('monstres', [])) + 1))
        lignes.append(l)
        bot.log(f"[{faits + 1}/{n}] {l['verdict'].upper()} {l['quoi']} — {l['detail']}")
        if l["verdict"] == KO and l.get("pas_de_placement"):
            continue
        faits += 1
    if faits < n:
        lignes.append({"verdict": KO, "quoi": "groupes", "detail": T("groupes.seulement_faits_combats_trouves", "seulement {faits} combats trouvés sur {n}", faits=faits, n=n)})
    for e in getattr(bot, "resultats_essais", []):
        lignes.append({"verdict": KO if e["accepte"] else OK, "quoi": T("groupes.triche_sort_en_ligne", "triche : sort « en ligne » {sort} hors ligne", sort=e['sort']),
                       "detail": T("groupes.de_la_case_de", "de la case {de} vers la case {vers} : ", de=e['de'], vers=e['vers'])
                                 + (T("groupes.accepte_par_le_serveur", "ACCEPTÉ par le serveur") if e["accepte"] else T("groupes.refuse_par_le_serveur", "refusé par le serveur"))})
    bot.resultats_essais = []
    bot.etat_scenario["fait"] = faits
    return T("groupes.groupes_de_monstres_nom", "Groupes de monstres, {nom}", nom=nom)


async def percepteur(bot, params, lignes):
    """D1b-19 : attaque le percepteur de la carte comme un joueur (menu « Attaquer » = hkc, vide ;
    cmd=1 : la commande .percepteur attaquer), attend que le combat commence (la guilde a le temps de
    venir défendre), le joue et note gagné ou perdu. carte=<id> pour y aller d'abord, niveau=N,
    attente=<s> (délai max avant le combat, 120 par défaut), refus=1 : l'attaque doit être refusée
    (on note le texte du serveur)."""
    await mettre_niveau(bot, params)
    if "carte" in params:
        await bot.aller(int(params["carte"]))
        await asyncio.sleep(R("pauses.scenarios.percepteur_2", 1.0))
    bot.etat_scenario["total"] = 1
    quoi = T("percepteur.attaque_du_percepteur_carte", "attaque du percepteur, carte {carte}", carte=bot.carte)
    bot.vider_evenements()
    t0 = time.monotonic()
    if params.get("cmd") == "1":
        await bot.commande(R("commandes.percepteur_attaquer", ".percepteur attaquer"))
    else:
        await bot.envoyer("hkc", b"")
    if params.get("refus") == "1":
        ev = await bot.attendre(lambda e: e[0] == "texte", R("pauses.scenarios.percepteur_attente_3", 8))
        lignes.append({"quoi": quoi + T("percepteur.doit_etre_refusee", " (doit être refusée)"), "verdict": OK if ev else KO,
                       "detail": T("percepteur.reponse_du_serveur_v", "réponse du serveur : {v}", v=ev[1] if ev else 'aucune')})
        return T("percepteur.percepteur_attaque_refusee", "Percepteur : attaque refusée")
    ev = await bot.attendre(lambda e: e[:2] == ("combat", "placement"), int(params.get("attente", 120)))
    if ev is None:
        lignes.append({"quoi": quoi, "verdict": KO, "detail": T("percepteur.le_combat_ne_commence", "le combat ne commence pas"), "messages": bot.messages[-5:]})
        return T("percepteur.percepteur_pas_de_combat", "Percepteur : pas de combat")
    attente = round(time.monotonic() - t0)
    cb = bot.combat
    res = await cb.jouer(600)
    retour = await bot.attendre(lambda e: e[0] == "jss", R("pauses.scenarios.percepteur_attente_4", 30)) if res is not None else None
    await asyncio.sleep(R("pauses.scenarios.percepteur_1", 1.0))
    if res is None:
        lignes.append({"quoi": quoi, "verdict": KO, "detail": T("percepteur.pas_de_fin_de", "pas de fin de combat ({tours} tours)", tours=cb.tours), "journal": cb.journal[-80:]})
        return T("percepteur.percepteur_combat_sans_fin", "Percepteur : combat sans fin")
    butin = ", ".join(T("percepteur.q_objet_o", "{q} × objet {o}", q=q, o=o) for o, q in res["objets"]) or T("combat_simple.rien", "rien")
    texte = (T("percepteur.combat_commence_attente_s", "combat commencé {attente} s après l'attaque ; {v} en {round_v} s, {tours} tours, {lances} sorts ({degats_faits} dommages), {kamas} kamas, butin : {butin}", attente=attente, v='GAGNÉ' if res['gagne'] else 'PERDU', round_v=round(time.monotonic() - t0 - attente), tours=cb.tours, lances=cb.lances, degats_faits=cb.degats_faits, kamas=res['kamas'], butin=butin) + ("" if retour else T("percepteur.pas_revenu_sur_la", " ; pas revenu sur la carte")))
    attendu = params.get("attendu", "")
    ok = (attendu == "" or (attendu == "gagne") == bool(res["gagne"])) and retour is not None
    lignes.append({"quoi": quoi + (T("percepteur.attendu_attendu", " (attendu : {attendu})", attendu=attendu) if attendu else ""), "verdict": OK if ok else KO,
                   "detail": texte, "journal": cb.journal[-80:], "resultat": res})
    bot.log(T("percepteur.percepteur_texte", "Percepteur : {texte}", texte=texte))
    bot.etat_scenario["fait"] = 1
    return T("percepteur.percepteur_attaque_et_combat", "Percepteur : attaque et combat")


def lire_parcours(bot):
    """datos/meca-donjon/parcours.json de l'atelier (D1a-38), vide s'il n'existe pas."""
    f = bot.atelier / "datos" / "meca-donjon" / "parcours.json"
    return json.loads(f.read_text("utf-8")) if f.exists() else {}


async def traverser(bot, parcours, cible, lignes):
    """Du couloir où l'on est jusqu'à la carte cible, par les passages et les leviers du parcours
    (le plus court chemin, donc sans tomber dans les trous). Rend True si on y est."""
    aretes = {}
    for p in parcours.get("passages", []):
        if not p.get("ferme"):
            aretes.setdefault(p["carte"], []).append((p.get("element", 0), p["case"], p["vers"]))
    for l in parcours.get("leviers", []):
        if l.get("genre") == "dalles":
            aretes.setdefault(l["carte"], []).append((l["element"], l["case"], l["vers"]))
    chemin, file, vus = None, [(bot.carte, [])], {bot.carte}
    while file and chemin is None:
        ici, fait = file.pop(0)
        if ici == cible:
            chemin = fait
            break
        for arete in aretes.get(ici, []):
            if arete[2] not in vus:
                vus.add(arete[2])
                file.append((arete[2], fait + [arete]))
    if chemin is None:
        lignes.append({"verdict": KO, "quoi": T("donjon.couloir_carte", "couloir {carte}", carte=bot.carte), "detail": T("donjon.aucun_chemin_connu_vers", "aucun chemin connu vers {cible}", cible=cible)})
        return False
    for el, case, vers in chemin:
        depart = bot.carte
        await asyncio.sleep(R("pauses.scenarios.traverser_1", 1))
        bot.vider_evenements()
        if el and el in bot.elements and bot.elements[el]["actifs"]:
            await bot.marcher_a_cote(case)
            bot.vider_evenements()
            await bot.utiliser(el, bot.elements[el]["actifs"][0][0])
            geste = T("donjon.element_el", "élément {el}", el=el)
        else:
            await bot.marcher(case)
            ev = await bot.attendre(lambda x: x[0] == "jss" and x[1] != depart, R("pauses.scenarios.traverser_attente_3", 6))
            if ev is None and bot.carte == depart:
                await bot.passage_au_sol()
            geste = T("donjon.sol_case_case", "sol, case {case}", case=case)
        await bot.attendre(lambda x: x[0] == "jss" and x[1] == vers, R("pauses.scenarios.traverser_attente_2", 12))
        ok = bot.carte == vers
        lignes.append({"verdict": OK if ok else KO, "quoi": T("donjon.couloir_depart_vers", "couloir {depart} -> {vers}", depart=depart, vers=vers),
                       "detail": T("donjon.geste_sur_la_carte", "{geste} : sur la carte {carte}, case {case}", geste=geste, carte=bot.carte, case=bot.case)})
        bot.log(T("donjon.couloir_v_depart_vers", "[couloir] {v} {depart} -> {vers} par {geste}, sur {carte}", v='OK' if ok else 'KO', depart=depart, vers=vers, geste=geste, carte=bot.carte))
        if not ok:
            return False
    return True


async def donjon(bot, params, lignes):
    """Faire un donjon de bout en bout : clé, gardien, chaque salle, sortie.
    perdre=N : abandonne exprès le combat de la salle N (défaite) et s'arrête là ;
    Le gardien peut ramener dans une salle plus loin que la première (salle gardée, D1a-23) : on
    reprend de là (d'office depuis D1b-45 ; reprise=0 exige la salle 1).
    Un donjon de parcours.json (D1a-38) suit ses combats et traverse ses couloirs."""
    ident = str(params.get("id", 90))
    d = json.loads((bot.atelier / "datos" / "dungeons.json").read_text("utf-8"))[ident]
    salles, entree, sortie = d["rooms"], d["entrance"], d["exit"]
    parcours = lire_parcours(bot)
    fiche = parcours.get("donjons", {}).get(ident, {})
    salles = fiche.get("combats", salles)
    entree = fiche.get("entree", entree)
    d["required"] = fiche.get("clef", d.get("required"))[:1] if fiche.get("clef") else d.get("required")
    bot.parcours = parcours if fiche else {}
    bot.combat.frapper_chef = params.get("chef") == "1"
    bot.combat.pantin = params.get("pantin", "")
    bot.fiche_parcours = fiche
    titre = T("donjon.donjon_name_len_salles", "Donjon {name} ({len_salles} salles)", name=d['name'], len_salles=len(salles))
    bot.etat_scenario["total"] = len(salles)
    await mettre_niveau(bot, params)
    if d.get("required") and params.get("cle", "1") != "0":
        for objet, qte in d["required"]:
            bot.vider_evenements()
            await bot.commande(R("commandes.objet", ".item {objet} {quantite}").format(objet=objet, quantite=qte))
            await bot.attendre(lambda e: e[0] in ("texte", "itn"), R("pauses.scenarios.donjon_attente_3", 5))
        bot.log(T("donjon.cle_donnee_copie_required", "Clé donnée (copie) : {required}", required=d['required']))
    t0 = time.monotonic()
    if not await bot.aller(entree):
        lignes.append({"verdict": KO, "quoi": T("donjon.entree_entree", "entrée {entree}", entree=entree), "detail": T("donjon.teleportation_impossible", "téléportation impossible")})
        return titre
    await asyncio.sleep(R("pauses.scenarios.donjon_1", 1))
    porte = next((l for l in parcours.get("leviers", []) if fiche and l.get("genre") == "porte"
                  and str(l.get("donjon")) == ident), None)
    if porte:
        # D1a-38 : une grille à clef sur la carte d'entrée, sans gardien (Larves).
        await bot.marcher_a_cote(porte["case"])
        bot.vider_evenements()
        await bot.utiliser(porte["element"], bot.elements[porte["element"]]["actifs"][0][0])
        await bot.attendre(lambda e: e[0] == "jss" and e[1] == salles[0], R("pauses.scenarios.donjon_attente_2", 10))
        entre = bot.carte == salles[0]
        lignes.append({"verdict": OK if entre else KO, "quoi": T("donjon.entree_par_la_grille", "entrée par la grille {element}", element=porte['element']),
                       "detail": T("donjon.sur_la_carte_carte", "sur la carte {carte} ; {v}", carte=bot.carte, v=bot.messages[-1:])})
    elif not bot.pnj:
        # D1a-33 : pas de gardien (Breuil du Vénérable, entrée par un portail qu'on ne sait pas encore
        # prendre) : on le note « À voir », et on va droit dans la première salle pour jouer le donjon.
        lignes.append({"verdict": VOIR, "quoi": T("donjon.entree_entree", "entrée {entree}", entree=entree),
                       "detail": T("donjon.aucun_gardien_sur_la", "aucun gardien sur la carte d'entrée : téléportation directe en salle 1 ({v})", v=salles[0])})
        if not await bot.aller(salles[0]):
            lignes.append({"verdict": KO, "quoi": T("donjon.salle_v", "salle 1 ({v})", v=salles[0]), "detail": T("donjon.teleportation_impossible", "téléportation impossible")})
            return titre
        await asyncio.sleep(R("pauses.scenarios.donjon_4", 1))
        entre = True
    else:
        entre = await passer_le_gardien(bot, params, salles, entree, lignes)
    if not entre:
        return titre
    if fiche.get("arrivee") and bot.carte == fiche["arrivee"] and not await traverser(bot, parcours, salles[0], lignes):
        return titre
    return await jouer_les_salles(bot, params, salles, entree, sortie, t0, titre, lignes)


async def passer_le_gardien(bot, params, salles, entree, lignes):
    """Parle au gardien de l'entrée et essaie ses réponses, jusqu'à la première salle. Rend True si on y est."""
    gardien = next(iter(bot.pnj))
    # D1b-228 : une carte d'entrée peut porter plusieurs PNJ (Cave du Toxoliath : 2555 puis le gardien 2445) ; prendre
    # celui que le serveur déclare gardien de ce donjon (datos\entrees_donjons.json de l'atelier), sinon le premier.
    try:
        voulu = json.loads((bot.atelier / "datos" / "entrees_donjons.json").read_text("utf-8"))             .get("donjons", {}).get(str(params.get("id", "")), {}).get("gardien", {}).get("pnj")
        gardien = next((a for a, m in bot.pnj.items() if voulu is not None and int(m) == int(voulu)), gardien)
    except Exception:
        pass
    case = bot.acteurs.get(gardien, -1)
    if case >= 0:
        await bot.marcher_a_cote(case)
    # Les réponses du gardien ne disent pas laquelle ouvre la porte (DungeonDoor les reconnaît à
    # leur texte) : comme un joueur, on les essaie l'une après l'autre.
    entre, essayees, offertes, relances = False, [], None, 0
    while not entre:
        bot.vider_evenements()
        await bot.parler(gardien)
        ev = await bot.attendre(lambda e: e[0] == "ios", R("pauses.scenarios.passer_le_gardien_attente_1", 6))
        if ev is None and essayees and relances < R("scenarios.gardien_relances", 2):
            # D1b-236 : la réponse « trousseau » en recharge laisse le gardien muet (le serveur le dit et ne prend
            # pas la clef à sa place, D1a-23) : le joueur repasse par la carte d'entrée et lui reparle, pour
            # essayer la réponse suivante (la clef). Avant : abandon après la première réponse.
            relances += 1
            await bot.aller(entree)
            case = bot.acteurs.get(gardien, -1)
            if case >= 0:
                await bot.marcher_a_cote(case)
            continue
        if ev is None:
            break
        offertes = offertes or ev[2]
        reste = [r for r in ev[2] if r not in essayees]
        # D1b-236 : un gardien de deux donjons (Bibiblop : Clos des Blops et Antre du Blop Multicolore Royal) ;
        # les réponses déclarées pour CE donjon (entrees_donjons.json : clef, puis reprise, puis trousseau) d'abord.
        try:
            rep = json.loads((bot.atelier / "datos" / "entrees_donjons.json").read_text("utf-8"))                 .get("donjons", {}).get(str(params.get("id", "")), {}).get("gardien", {}).get("repliques", {})
            voulues = [rep[k] for k in ("clef", "reprise", "trousseau") if rep.get(k)]
            reste = [r for r in voulues if r in reste] + [r for r in reste if r not in voulues]
        except Exception:
            pass
        if not reste:
            break
        essayees.append(reste[0])
        await bot.repondre(reste[0])
        ev = await bot.attendre(lambda e: e[0] in ("jss", "ios"), R("pauses.scenarios.passer_le_gardien_attente_2", 6))
        while ev is not None and ev[0] == "ios" and ev[2]:     # une question de plus : on suit
            await bot.repondre(ev[2][0])
            ev = await bot.attendre(lambda e: e[0] in ("jss", "ios"), R("pauses.scenarios.passer_le_gardien_attente_4", 6))
        entre = ev is not None and ev[0] == "jss" and (
            ev[1] == salles[0] or ev[1] == getattr(bot, "fiche_parcours", {}).get("arrivee")
            # D1b-45 : la reprise est permise d'office : après une défaite, le gardien propose la salle
            # atteinte (salle 5 de Kardorim, D1a-41) ; reprise=0 exige la salle 1.
            or (params.get("reprise", "1") == "1" and ev[1] in salles))
        await asyncio.sleep(R("pauses.scenarios.passer_le_gardien_3", 0.5))
    lignes.append({"verdict": OK if entre else KO, "quoi": T("donjon.entree_gardien_v_sur", "entrée (gardien {v} sur {entree})", v=bot.pnj.get(gardien, '?'), entree=entree),
                   "detail": (T("donjon.dans_la_salle_v", "dans la salle {v} ({carte})", v=salles.index(bot.carte) + 1, carte=bot.carte)
                              + (T("donjon.reprise_la_ou_le", " : reprise là où le donjon s'était arrêté") if bot.carte != salles[0] else "")
                              if entre and bot.carte in salles
                              else T("donjon.pas_entre_v", "pas entré : {v}", v=bot.messages[-2:]))
                             + T("donjon.reponses_offertes_offertes_essayees", " ; réponses offertes {offertes}, essayées {essayees}", offertes=offertes, essayees=essayees)})
    return entre


async def jouer_les_salles(bot, params, salles, entree, sortie, t0, titre, lignes):
    """Gagne chaque salle, à partir de celle où l'on est, jusqu'à la sortie."""
    perdre = int(params.get("perdre", 0))
    depart = salles.index(bot.carte) + 1 if bot.carte in salles else 1
    for i, salle in enumerate(salles, 1):
        if i < depart:
            continue
        bot.etat_scenario["fait"] = i - 1
        if bot.carte != salle:
            lignes.append({"verdict": KO, "quoi": T("donjon.salle_i", "salle {i}", i=i), "detail": T("donjon.sur_la_carte_carte_2", "sur la carte {carte} au lieu de {salle}", carte=bot.carte, salle=salle)})
            return titre
        await asyncio.sleep(R("pauses.scenarios.jouer_les_salles_1", 1))
        if not bot.groupes:
            await bot.attendre(lambda e: e[0] == "jss", R("pauses.scenarios.jouer_les_salles_attente_2", 5))
        if not bot.groupes:
            lignes.append({"verdict": KO, "quoi": T("donjon.salle_i_salle", "salle {i} ({salle})", i=i, salle=salle), "detail": T("donjon.aucun_groupe_de_monstres", "aucun groupe de monstres")})
            return titre
        gid = next(iter(bot.groupes))
        if i == perdre:
            bot.combat.abandonner = True
            l = await un_combat(bot, gid, T("donjon.salle_i_salle_defaite", "salle {i} ({salle}) : défaite voulue", i=i, salle=salle))
            if bot.carte != entree:
                await bot.attendre(lambda e: e[0] == "jss" and e[1] == entree, R("pauses.scenarios.jouer_les_salles_attente_4", 15))
            perdu = l.get("resultat") and not l["resultat"]["gagne"]
            l["verdict"] = OK if perdu and bot.carte == entree else KO
            l["detail"] += T("donjon.puis_carte_carte_entree", " ; puis carte {carte} (entrée attendue {entree})", carte=bot.carte, entree=entree)
            lignes.append(l)
            bot.log(T("donjon.salle_i_len_salles_2", "[salle {i}/{len_salles}] défaite voulue : {v} — {detail}", i=i, len_salles=len(salles), v=l['verdict'].upper(), detail=l['detail']))
            return titre
        suivante = salles[i] if i < len(salles) else sortie
        couloir = getattr(bot, "fiche_parcours", {}).get("apres", {}).get(str(salle))
        attendue = couloir or suivante
        l = await un_combat(bot, gid, T("donjon.salle_i_salle_groupe", "salle {i} ({salle}) : groupe {gid} ({v} monstres{v2})", i=i, salle=salle, gid=gid, v=len(bot.groupes.get(gid, {}).get('monstres', [])) + 1, v2=', le boss' if i == len(salles) else ''))
        if bot.carte != attendue:
            await bot.attendre(lambda e: e[0] == "jss" and e[1] == attendue, R("pauses.scenarios.jouer_les_salles_attente_3", 15))
        l["detail"] += T("donjon.puis_carte_carte", " ; puis carte {carte}", carte=bot.carte) + ("" if bot.carte == attendue else T("donjon.attendu_attendue", " (attendu {attendue})", attendue=attendue))
        if bot.carte != attendue and l["verdict"] == OK:
            l["verdict"] = KO
        lignes.append(l)
        bot.log(T("donjon.salle_i_len_salles", "[salle {i}/{len_salles}] {v} — {detail}", i=i, len_salles=len(salles), v=l['verdict'].upper(), detail=l['detail']))
        if l["verdict"] == KO:
            return titre
        if couloir and not await traverser(bot, bot.parcours, suivante, lignes):
            return titre
    bot.etat_scenario["fait"] = len(salles)
    lignes.append({"verdict": OK if bot.carte == sortie else KO, "quoi": "sortie",
                   "detail": T("donjon.donjon_fini_en_round", "donjon fini en {round_v} s, sorti sur la carte {carte}", round_v=round(time.monotonic() - t0), carte=bot.carte)})
    return titre


# ─── trajets écrits à la main ───────────────────────────────────────────────────────

BORDS = {"droite": ("RightMapId", lambda c: c % 14 == 13), "gauche": ("LeftMapId", lambda c: c % 14 == 0),
         "haut": ("TopMapId", lambda c: c < 28), "bas": ("BottomMapId", lambda c: c >= 532)}


def lire_trajet(texte):
    """Une étape par ligne : « carte -> action [arguments] -> sortie » (# pour un commentaire).
    La sortie « = » veut dire : rester sur la même carte."""
    etapes = []
    for n, ligne in enumerate(texte.splitlines(), 1):
        ligne = ligne.split("#", 1)[0].strip()
        if not ligne:
            continue
        morceaux = [m.strip() for m in ligne.replace("→", "->").split("->")]
        if len(morceaux) != 3:
            raise ValueError(f"ligne {n} : il faut « carte -> action -> sortie » ({ligne})")
        depart, action, sortie = morceaux
        mots = action.split()
        etapes.append({"ligne": n, "carte": int(depart), "action": mots[0].lower(), "args": mots[1:],
                       "sortie": int(depart) if sortie == "=" else int(sortie), "texte": ligne})
    return etapes


async def changer_par_le_bord(bot, cote):
    colonne, est_au_bord = BORDS[cote]
    with bot.monde._db() as c:
        voisine = c.execute(f"select {colonne} from MapScrolls where MapId=?", (bot.carte,)).fetchone()
    if not voisine or not voisine[0]:
        return None, T("trajet.pas_de_carte_voisine", "pas de carte voisine à {cote}", cote=cote)
    pis = bot.monde.pisables.get(bot.carte, set())
    bord = sorted((c for c in pis if est_au_bord(c)), key=lambda c: carte.distance(bot.case, c))
    # Comme le jeu (WorldMoveHandler) : marcher jusqu'au bord en finissant tourné vers la sortie,
    # le jeu demande alors à passer (jqi), le serveur dit oui (jsq), puis jqk { f2: la carte voulue }.
    sortie = {"droite": 0, "bas": 2, "gauche": 4, "haut": 6}[cote]
    ch = None
    for c in bord[:8]:
        ch = carte.chemin(bot.case, c, pis)
        if ch:
            break
    if not ch:
        return None, T("trajet.aucune_case_du_bord", "aucune case du bord {cote} atteignable", cote=cote)
    pas = carte.pas_du_chemin(ch)
    pas[-1] = sortie << 12 | ch[-1]
    bot.vider_evenements()
    await bot.envoyer("jrw", proto.Pb().var(1, bot.carte).paquet(2, pas).fin())
    bot.case = ch[-1]
    ev = await bot.attendre(lambda e: e[0] == "jsq", 0.6 + 0.35 * len(ch))
    if ev is None:
        await bot.passage_au_sol()
        await asyncio.sleep(R("pauses.scenarios.changer_par_le_bord_1", 0.6))
    await bot.envoyer("jqk", proto.Pb().var(2, voisine[0]).fin())
    return voisine[0], T("trajet.bord_cote_depuis_la", "bord {cote} depuis la case {case}", cote=cote, case=bot.case)


async def prendre_zaapi(bot, destination):
    reseaux = json.loads((bot.atelier / "datos" / "zaapis_3.6.10.10.json").read_text("utf-8"))
    gfx = {v["gfx"] for k, v in reseaux.items() if isinstance(v, dict) and "gfx" in v}
    elements = json.loads((bot.atelier / "datos" / "interactive_elements.json").read_text("utf-8"))
    ici = [e["e"] for e in elements.get(str(bot.carte), []) if e["g"] in gfx]
    el = next((e for e in ici if e in bot.elements and bot.elements[e]["actifs"]), None)
    if el is None:
        return T("trajet.aucun_zaapi_utilisable_sur", "aucun zaapi utilisable sur la carte (éléments {ici})", ici=ici)
    e = bot.elements[el]
    vise = e["case"] if e["case"] >= 0 else bot.monde.case_element(bot.carte, el)
    if vise >= 0:
        await bot.marcher_a_cote(vise)
    bot.vider_evenements()
    await bot.utiliser(el, e["actifs"][0][0])
    ev = await bot.attendre(lambda x: x[0] == "hjj", R("pauses.scenarios.prendre_zaapi_attente_1", 6))
    if ev is None:
        return T("trajet.zaapi_el_clique_mais", "zaapi {el} cliqué, mais pas de liste de destinations", el=el)
    await asyncio.sleep(R("pauses.scenarios.prendre_zaapi_2", 0.8))
    # hjc { f2: l'onglet du zaapi, f3: la carte }. L'onglet vaut 1 (Zaapis.Kind du serveur, relevé dans les
    # captures du vrai jeu) ; le « tipo » 10 de zaapis_*.json est autre chose : le serveur le prenait pour un
    # zaap et refusait (« que no tiene zaap »). Corrigé par D1a-41 (04/11/2026).
    genre = 1
    await bot.envoyer("hjc", proto.Pb().var(2, genre).var(3, destination).fin())
    return T("trajet.zaapi_el_destination", "zaapi {el} → {destination}", el=el, destination=destination)


async def trajet(bot, params, lignes):
    nom = params.get("fichier", "exemple")
    chemin = Path(nom) if Path(nom).is_absolute() else ICI / R("chemins.trajets", "trajets") / (nom if nom.endswith(".txt") else nom + ".txt")
    etapes = lire_trajet(chemin.read_text("utf-8"))
    bot.etat_scenario["total"] = len(etapes)
    bot.log(T("trajet.trajet_name_len_etapes", "Trajet {name} : {len_etapes} étapes.", name=chemin.name, len_etapes=len(etapes)))
    for i, et in enumerate(etapes, 1):
        bot.etat_scenario["fait"] = i - 1
        quoi = f"[{et['ligne']}] {et['texte']}"
        base = {"quoi": quoi, "etape": et}
        if bot.carte != et["carte"]:
            if i == 1 or params.get("recoller") == "1":
                await bot.aller(et["carte"])
            if bot.carte != et["carte"]:
                lignes.append({**base, "verdict": KO, "detail": T("trajet.pas_sur_la_carte", "pas sur la carte de départ (sur {carte})", carte=bot.carte)})
                if params.get("continuer") != "1":
                    break
                continue
        a, args, mode = et["action"], et["args"], et["action"]
        bot.vider_evenements()
        if a == "porte":
            el = int(args[0])
            e = bot.elements.get(el)
            if not e or not e["actifs"]:
                lignes.append({**base, "verdict": KO, "detail": T("trajet.element_el_absent_ou", "élément {el} absent ou sans action sur la carte", el=el)})
                continue
            vise = e["case"] if e["case"] >= 0 else bot.monde.case_element(bot.carte, el)
            if vise >= 0:
                await bot.marcher_a_cote(vise)
            bot.vider_evenements()
            await bot.utiliser(el, e["actifs"][0][0])
        elif a == "sol":
            await bot.marcher(int(args[0]))
            ev = await bot.attendre(lambda x: x[0] == "jss" and x[1] != et["carte"], R("pauses.scenarios.trajet_attente_3", 6))
            if ev is None and bot.carte == et["carte"]:
                await bot.passage_au_sol()
                mode = T("trajet.sol_jqi_du_bot", "sol (jqi du bot)")
        elif a == "bord":
            voisine, mode = await changer_par_le_bord(bot, args[0].lower())
            if voisine is None:
                lignes.append({**base, "verdict": KO, "detail": mode})
                continue
        elif a == "zaapi":
            mode = await prendre_zaapi(bot, int(args[0]))
        elif a == "combat":
            if not bot.groupes:
                await bot.attendre(lambda x: x[0] == "jss", R("pauses.scenarios.trajet_attente_4", 4))
            if not bot.groupes:
                lignes.append({**base, "verdict": KO, "detail": T("trajet.aucun_groupe_de_monstres", "aucun groupe de monstres sur la carte")})
                continue
            l = await un_combat(bot, next(iter(bot.groupes)), quoi)
            lignes.append({**l, "etape": et})
            continue
        elif a == "teleport":
            await bot.aller(et["sortie"])
        else:
            lignes.append({**base, "verdict": KO, "detail": T("trajet.action_inconnue_a_porte", "action inconnue « {a} » (porte, sol, bord, zaapi, combat, teleport)", a=a)})
            continue
        if et["sortie"] != et["carte"]:
            await bot.attendre(lambda x: x[0] == "jss" and x[1] == et["sortie"], R("pauses.scenarios.trajet_attente_2", 12))
        await asyncio.sleep(R("pauses.scenarios.trajet_1", 0.4))
        ok = bot.carte == et["sortie"] and bot.en_jeu.is_set()
        pisable = bot.case in bot.monde.pisables.get(bot.carte, set())
        detail = T("trajet.mode_sur_la_carte", "{mode} : sur la carte {carte}, case {case}", mode=mode, carte=bot.carte, case=bot.case)
        verdict = OK if ok and pisable else (VOIR if ok else KO)
        if ok and not pisable:
            detail += T("trajet.case_non_marchable", " (case non marchable)")
        if not ok:
            detail += T("trajet.au_lieu_de_sortie", " au lieu de {sortie}", sortie=et['sortie']) + (f" ; {bot.messages[-1]}" if bot.messages else "")
        lignes.append({**base, "verdict": verdict, "mode": a, "detail": detail})
        bot.log(f"  {verdict.upper()} {quoi} — {detail}")
        if verdict == KO and params.get("continuer") != "1":
            break
    bot.etat_scenario["fait"] = len(etapes)
    return T("trajet.trajet_stem", "Trajet {stem}", stem=chemin.stem)


# ─── deux clients, même personnage ──────────────────────────────────────────────────

async def double(bot, params, lignes):
    """Ouvre un second jeu sur le même compte et le même personnage, comme un joueur qui se
    connecte d'un autre PC (le launcher, lui, refuse déjà un second lancement). Attendu
    (ControleConnexion, étape D1a-43) : la nouvelle connexion l'emporte, l'ancienne est fermée."""
    console = bot.atelier / R("chemins.journal_serveur", "logs/emulator_console.log")
    depart = console.stat().st_size if console.exists() else 0
    ancien, liaison0 = bot.dofus, bot.amont
    t0 = time.monotonic()
    try:
        # la même session de lancement que le premier jeu (un jeton neuf écrit dans la base n'est
        # pas connu du serveur tant qu'on ne s'est pas connecté avec le mot de passe)
        await asyncio.to_thread(bot.lancer_jeu, bot.jeton)
    except SystemExit as e:
        # lancer_jeu lève SystemExit quand le serveur refuse le lancement : c'est un refus attendu
        lignes.append({"verdict": OK, "quoi": T("double.second_lancement_du_meme", "second lancement du même compte"),
                       "detail": T("double.refuse_par_le_serveur", "refusé par le serveur avant le jeu : {e}", e=e)})
        return T("double.deux_jeux_meme_personnage", "Deux jeux, même personnage")
    except Exception as e:
        # D1a-55 : une autre erreur vient du bot (fichier, réseau local) : jamais un OK
        lignes.append({"verdict": BOT, "quoi": T("double.second_lancement_du_meme", "second lancement du même compte"),
                       "detail": T("double.le_bot_n_a", "le bot n'a pas pu lancer le second jeu : {name}: {e}", name=type(e).__name__, e=e)})
        return T("double.deux_jeux_meme_personnage", "Deux jeux, même personnage")
    bot.log(T("double.second_jeu_lance_sur", "Second jeu lancé sur le même personnage."))
    ferme, nouveau, vu = False, False, ""
    delai = int(params.get("delai", 420))
    while time.monotonic() - t0 < delai:
        await asyncio.sleep(R("pauses.scenarios.double_1", 1))
        if console.exists():
            with open(console, "rb") as f:
                f.seek(depart)
                texte = f.read().decode("utf-8", "replace")
            for l in texte.splitlines():
                if "[Connexion]" in l and not vu:
                    vu = l.strip()
        ferme = ferme or (liaison0 is not None and liaison0["sw"].is_closing())
        nouveau = bot.amont is not None and bot.amont is not liaison0 and bot.en_jeu.is_set()
        if ferme and nouveau:
            break
    duree = round(time.monotonic() - t0)
    lignes.append({"verdict": OK if vu else KO, "quoi": T("double.le_serveur_voit_le", "le serveur voit le même personnage deux fois"),
                   "detail": vu or T("double.aucune_ligne_connexion_dans", "aucune ligne « [Connexion] » dans le journal du serveur")})
    lignes.append({"verdict": OK if ferme else KO, "quoi": T("double.l_ancienne_connexion_est", "l'ancienne connexion est fermée"),
                   "detail": T("double.fermee_par_le_serveur", "fermée par le serveur") if ferme else T("double.toujours_ouverte", "toujours ouverte")})
    lignes.append({"verdict": OK if nouveau else KO, "quoi": T("double.le_second_jeu_entre", "le second jeu entre en jeu"),
                   "detail": T("double.en_jeu_sur_la", "en jeu sur la carte {carte} après {duree} s", carte=bot.carte, duree=duree) if nouveau else T("double.pas_en_jeu_apres", "pas en jeu après {duree} s", duree=duree)})
    if ancien and ancien.poll() is None and params.get("garder") != "1":
        ancien.terminate()     # le premier jeu, déconnecté, est fermé comme le ferait le joueur
        bot.log(T("double.premier_jeu_deconnecte_ferme", "Premier jeu (déconnecté) fermé."))
    return T("double.deux_jeux_meme_personnage", "Deux jeux, même personnage")


# ─── duo : deux bots sur le même serveur (D1b-45) ──────────────────────────────────

async def ordre_autre(bot, nom, ligne, delai=700):
    """Un ordre au second bot par sa porte de contrôle (journaux/ports-<nom>.json) ; rend sa réponse."""
    f = getattr(bot, "sorties", ICI) / "journaux" / f"ports-{nom}.json"
    if not f.exists():
        f = ICI / "journaux" / f"ports-{nom}.json"
    port = json.loads(f.read_text("utf-8"))["controle"]
    r, w = await asyncio.open_connection("127.0.0.1", port)
    w.write((ligne + "\n").encode("utf-8"))
    await w.drain()
    rep = await asyncio.wait_for(r.readline(), delai)
    w.close()
    bot.log(T("duo.duo_ligne_v", "  duo : « {ligne} » -> {v}", ligne=ligne, v=rep.decode('utf-8', 'replace').strip()[:300]))
    return json.loads(rep.decode("utf-8"))


async def duo(bot, params, lignes):
    """Deux bots sur le même serveur (D1b-45). Ce bot (A) mène, l'autre (B, lancé avec --second) obéit
    par sa porte de contrôle : autre=<nom de B> (défaut : <atelier>-b).
      quoi=groupe,chat,duel (défaut : les trois) ; niveau=N : les deux au niveau N avant le duel.
    groupe : A invite B, B accepte (ijx), A voit B entrer (ink) ;
    chat   : A écrit dans le canal du groupe, B reçoit la ligne (kti canal 4), puis l'inverse ;
    duel   : A défie B (hph), B accepte (hpu), les deux jouent le combat, l'un gagne, l'autre perd."""
    autre = params.get("autre", bot.nom + "-b")
    quoi = params.get("quoi", "groupe,chat,duel").split(",")
    b = await ordre_autre(bot, autre, "etat")
    if not b.get("en_jeu"):
        lignes.append({"verdict": KO, "quoi": T("duo.second_bot", "second bot"), "detail": T("duo.autre_n_est_pas", "{autre} n'est pas en jeu : {b}", autre=autre, b=b)})
        return T("duo.duo_second_bot_absent", "Duo : second bot absent")
    nom_b, id_b = b.get("nom") or "", b["perso"]
    lignes.append({"verdict": OK, "quoi": T("duo.deux_bots_sur_le", "deux bots sur le même serveur"),
                   "detail": T("duo.a_perso_nom_perso", "A = {perso_nom} ({perso}, carte {carte}) ; B = {nom_b} ({id_b}, carte {carte2}), ports de B : {v}", perso_nom=bot.perso_nom, perso=bot.perso, carte=bot.carte, nom_b=nom_b, id_b=id_b, carte2=b['carte'], v=b.get('ports'))})
    if b["carte"] != bot.carte:
        await ordre_autre(bot, autre, f"va {bot.carte}", 30)
        await asyncio.sleep(R("pauses.scenarios.duo_1", 2))
    bot.etat_scenario["total"] = len(quoi)

    if "groupe" in quoi:
        avant = len(bot.groupe)
        tache = asyncio.ensure_future(ordre_autre(bot, autre, "accepter-groupe 15", 30))
        await asyncio.sleep(R("pauses.scenarios.duo_2", 0.5))
        await bot.envoyer("ime", proto.Pb().msg(1, proto.Pb().msg(4, proto.Pb().octets(1, nom_b))).fin())
        rep = await tache
        await asyncio.sleep(R("pauses.scenarios.duo_3", 1.5))
        vus = [g for g in bot.groupe[avant:] if g["op"] == "ink"]
        ok = bool(rep.get("accepte")) and bool(vus)
        lignes.append({"verdict": OK if ok else KO, "quoi": T("duo.groupe_perso_nom_invite", "groupe : {perso_nom} invite {nom_b}, qui accepte", perso_nom=bot.perso_nom, nom_b=nom_b),
                       "detail": (T("duo.invitation_recue_par_b", "invitation reçue par B : {v} ; A voit entrer : {v2}", v=rep.get('accepte'), v2=', '.join(vus[-1]['noms'][:3]) if vus else 'personne'))})
        bot.etat_scenario["fait"] += 1

    if "chat" in quoi:
        t = time.time()
        texte_a = T("duo.duo_v_bonjour_le", "duo {v} : bonjour le groupe", v=int(t) % 100000)
        await bot.envoyer("ktm", proto.Pb().octets(2, texte_a).var(3, 4).fin())
        await asyncio.sleep(R("pauses.scenarios.duo_4", 2))
        recus = (await ordre_autre(bot, autre, f"chats {t - 1}")).get("chats", [])
        bon = [l for l in recus if l["texte"] == texte_a and l["canal"] == 4]
        lignes.append({"verdict": OK if bon else KO, "quoi": T("duo.message_de_groupe_de", "message de groupe de {perso_nom}, reçu par {nom_b}", perso_nom=bot.perso_nom, nom_b=nom_b),
                       "detail": (T("duo.recu_par_b_canal", "reçu par B, canal {canal} (groupe), de {qui} : « {texte} »", canal=bon[0]['canal'], qui=bon[0]['qui'], texte=bon[0]['texte'])
                                  if bon else T("duo.pas_recu_lignes_de", "pas reçu ; lignes de B : {recus}", recus=recus))})
        t = time.time()
        texte_b = T("duo.duo_v_reponse_de", "duo {v} : réponse de B", v=int(t) % 100000)
        await ordre_autre(bot, autre, f"groupe {texte_b}")
        await asyncio.sleep(R("pauses.scenarios.duo_5", 2))
        bon = [l for l in bot.chats if l["t"] >= t - 1 and l["texte"] == texte_b and l["canal"] == 4]
        lignes.append({"verdict": OK if bon else KO, "quoi": T("duo.message_de_groupe_de_2", "message de groupe de {nom_b}, reçu par {perso_nom}", nom_b=nom_b, perso_nom=bot.perso_nom),
                       "detail": T("duo.recu_par_a_texte", "reçu par A : « {texte} » (canal 4)", texte=bon[0]['texte']) if bon else T("duo.pas_recu", "pas reçu")})
        bot.etat_scenario["fait"] += 1

    if "duel" in quoi:
        if params.get("niveau"):
            await mettre_niveau(bot, params)
            await ordre_autre(bot, autre, f"chat .level {params['niveau']}")
            await asyncio.sleep(R("pauses.scenarios.duo_7", 2))
        t0 = time.monotonic()
        bot.combat.remettre()
        bot.vider_evenements()
        avant = len(bot.reponses_defi)
        tache = asyncio.ensure_future(ordre_autre(bot, autre, "accepter-defi 20", 40))
        await asyncio.sleep(R("pauses.scenarios.duo_6", 0.5))
        await bot.envoyer("hph", proto.Pb().var(1, id_b).var(2, 1).var(3, 0).fin())
        rep = await tache
        reps = bot.reponses_defi[avant:]
        lignes.append({"verdict": OK if rep.get("combat") and reps and reps[-1]["accepte"] else KO,
                       "quoi": T("duo.duel_perso_nom_defie", "duel : {perso_nom} défie {nom_b}, qui accepte", perso_nom=bot.perso_nom, nom_b=nom_b),
                       "detail": T("duo.defi_n_v_reponse", "défi n° {v} ; réponse vue par A : {v2} ; B : {v3}", v=rep.get('defi', {}) and rep['defi'].get('id'), v2='acceptée' if reps and reps[-1]['accepte'] else 'aucune', v3=rep.get('combat') or rep.get('erreur'))})
        if rep.get("combat"):
            ev = await bot.attendre(lambda e: e[:2] == ("combat", "placement"), R("pauses.scenarios.duo_attente_9", 10)) if not bot.combat.actif else True
            res_a = await bot.combat.jouer(int(params.get("delai", 600))) if ev else None
            rb = await ordre_autre(bot, autre, "combat-resultat 120", 150)
            res_b = rb.get("resultat")
            duree = round(time.monotonic() - t0)
            un_gagne = bool(res_a and res_b and res_a["gagne"] != res_b["gagne"])
            gagnant = (bot.perso_nom if res_a and res_a["gagne"] else nom_b) if un_gagne else "?"
            lignes.append({"verdict": OK if un_gagne else KO, "quoi": T("duo.duel_joue_par_les", "duel joué par les deux bots jusqu'au bout"),
                           "detail": (T("duo.gagne_par_gagnant_en", "gagné par {gagnant} en {duree} s ; A : {tours} tours, {lances} sorts, {degats_faits} dommages ; B : {v} tours, {v2} sorts, {v3} dommages", gagnant=gagnant, duree=duree, tours=bot.combat.tours, lances=bot.combat.lances, degats_faits=bot.combat.degats_faits, v=rb.get('tours'), v2=rb.get('lances'), v3=rb.get('degats'))),
                           "journal": bot.combat.journal[-60:], "journal_b": rb.get("journal", [])})
            await bot.attendre(lambda e: e[0] == "jss", R("pauses.scenarios.duo_attente_8", 20))
        bot.etat_scenario["fait"] += 1
    return T("duo.duo_deux_bots_groupe", "Duo : deux bots, groupe, chat et duel")


# ─── la page ────────────────────────────────────────────────────────────────────────

def page(res):
    """La page du rapport : tableau filtrable par verdict (4 verdicts, D1a-55). Textes : textes.json « rapport »."""
    c = res["compte"]
    icones = {OK: "✅", KO: "❌", BOT: "🤖", VOIR: "👀", campagne.HUMAIN: "🧑", campagne.RETIRE: "⏸", campagne.AUTRE: "↪"}
    noms = {OK: T("rapport.ok", "OK"), KO: T("rapport.ko", "KO serveur"), BOT: T("rapport.bot", "limite du bot"),
            VOIR: T("rapport.voir", "À voir"), campagne.HUMAIN: T("rapport.humain", "humain"),
            campagne.RETIRE: T("rapport.retire", "retiré"), campagne.AUTRE: T("rapport.autre_moteur", "autre moteur")}
    lignes = "\n".join(
        f'<tr class="{l["verdict"]}"><td title="{noms.get(l["verdict"], "")}">{icones.get(l["verdict"], "·")}</td>'
        f'<td>{html.escape(l["quoi"])}</td><td>{html.escape(str(l.get("mode", "")))}</td>'
        f'<td>{html.escape(l["detail"])}</td></tr>' for l in res["lignes"])
    boutons = "".join(f'<button data-f="{v}">{icones[v]} {noms[v]} ({c.get(v, 0)})</button>'
                      for v in (OK, KO, BOT, VOIR, campagne.HUMAIN, campagne.RETIRE, campagne.AUTRE) if v in (OK, KO, BOT, VOIR) or c.get(v))
    titre = html.escape(T("rapport.titre", "Bot testeur · {t}", t=res["titre"]))
    sous_titre = T("rapport.sous_titre", "{debut} · {duree} s · paramètres {params}", debut=res["debut"].replace("T", " "),
                   duree=res["duree_s"], params=json.dumps(res["params"], ensure_ascii=False))
    tout = T("rapport.tout", "Tout")
    return f"""<!doctype html><html lang="fr"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1"><title>{titre}</title>
<style>
:root{{--fond:#f6f5f2;--carte:#fff;--texte:#1d1d1f;--doux:#6b6b70;--ligne:#e3e1dc;--ok:#1f8a4c;--ko:#c0392b;--voir:#b7791f}}
@media (prefers-color-scheme:dark){{:root{{--fond:#16161a;--carte:#1f1f25;--texte:#ececf1;--doux:#a0a0ab;--ligne:#33333c}}}}
body{{margin:0;background:var(--fond);color:var(--texte);font:15px/1.45 system-ui,sans-serif}}
main{{padding:24px 28px}}
h1{{font-size:22px;margin:0 0 4px}} p{{color:var(--doux);margin:0 0 16px}}
.chiffres{{display:flex;gap:12px;flex-wrap:wrap;margin-bottom:16px}}
.chiffres button{{border:1px solid var(--ligne);background:var(--carte);color:var(--texte);border-radius:10px;padding:10px 16px;font-size:15px;cursor:pointer}}
.chiffres button.actif{{outline:2px solid var(--texte)}}
table{{width:100%;border-collapse:collapse;background:var(--carte);border-radius:10px;overflow:hidden}}
td{{padding:8px 10px;border-top:1px solid var(--ligne);vertical-align:top}}
tr.ok td:first-child{{color:var(--ok)}} tr.ko td:first-child{{color:var(--ko)}}
[hidden]{{display:none!important}}
</style></head><body><main>
<h1>{titre}</h1>
<p>{html.escape(sous_titre)}</p>
<div class="chiffres">
<button data-f="tout" class="actif">{tout} ({len(res['lignes'])})</button>{boutons}</div>
<table><tbody>{lignes}</tbody></table>
</main><script>
document.querySelectorAll('.chiffres button').forEach(b=>b.onclick=()=>{{
document.querySelectorAll('.chiffres button').forEach(x=>x.classList.toggle('actif',x===b));
document.querySelectorAll('tbody tr').forEach(r=>r.hidden=b.dataset.f!=='tout'&&!r.classList.contains(b.dataset.f));}});
</script></body></html>"""
