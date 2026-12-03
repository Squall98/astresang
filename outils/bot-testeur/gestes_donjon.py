"""Geste de campagne `donjon` (étape D1a-82, lot 2, 21/11/2026) : le parcours d'un donjon entier joué dans un cas de fiche,
comme l'ordre `ordre.py donjon id=N` (scénario `donjon` de scenarios.py : clé, gardien, chaque salle, couloirs et
leviers du parcours, sortie), mais avec un verdict de cas et les attendus de la fiche jugés ensuite.

    donjon id=<n> [jusqua=fin|entree] [cle=1] [reprise=1] [perdre=<salle>] [chef=1] [pantin=main]
                  [niveau=<n>] [refus=ok|a-voir] [secours=<s>] [sans_gardien=ok] [<options de combat : priorite=, distance=, glyphes=0, bon_glyphe=…>]

- `jusqua=entree` : s'arrête dans la première salle (clé donnée, gardien passé), sans combattre : pour les cas qui
  ne jugent que l'entrée (réplique « clé » d'un gardien, trousseau…).
- `secours=<s>` (tour 2, 22/11/2026) : un combat de salle que le joueur simple n'a pas fini en <s> secondes, où sa vie
  passe sous `secours_vie` (part de la vie max), ou qu'il allait abandonner (« bloqué », kme), est fini par `.gagner`
  (le staff fait gagner, gains normaux, le donjon continue). Chaque secours est écrit dans le mode du cas
  (« victoire par .gagner ») : le parcours, les vagues et le boss sont prouvés par le bot, la victoire sans `.gagner`
  reste aux essais humains. Après une salle gagnée, `.soigner` remplace le repos du scénario (réglage
  `secours_soigner`). 0 ou absent : pas de secours (réglage `secours_defaut_s`).
- Ordre des salles : celui du serveur, lu dans la table `DungeonRooms` de `bases/world.db` de l'atelier (le serveur
  l'y écrit au démarrage, après avoir remis les salles dans l'ordre du jeu), à défaut `datos/meca-donjon/*-<id>.json`.
- Verdict du geste, d'après les lignes du scénario :
  - ❌ si une étape a été refusée par le serveur (téléportation, gardien qui ne fait pas entrer, pas de groupe dans une
    salle, mauvaise carte après une salle gagnée, couloir) : le geste échoue, les attendus ne sont pas jugés ;
  - 🤖 si un combat a été perdu ou n'a pas fini (limite du joueur de combat) ;
  - 👀 seulement noté (avertissement) : entrée sans gardien (téléportation directe), salle gagnée avec des gestes
    refusés (`refus=a-voir` ; par défaut ces refus sont seulement notés dans le mode du cas, réglage `refus_ok`).
  Puis les attendus de la fiche (journal [Donjon], [Vagues]…) sont jugés comme pour tout cas.
- Le scénario tourne dans le cas en cours (même journal, même rapport) ; ce qu'il change dans le bot (parcours,
  options de combat, avancement) est remis comme avant à la fin du geste.

Branché par `autres_gestes` de gestes_plus.py (tout fichier gestes_*.py du dossier), sans toucher à campagne.py ni à
scenarios.py. Réglages et textes : `gestes_donjon.json` à côté (clés « reglages » et « textes ») ; s'il manque une clé,
celle de reglages.json (`campagne.gestes_donjon.*`) ou de textes.json (`gestes_donjon.*`), sinon la valeur de repli.
"""
import asyncio
import json

import proto

from config import R, T, ICI

C = None            # le module campagne (EchecGeste, verdicts…), donné par gestes()
_FICHIER = ICI / "gestes_donjon.json"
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
    return R("campagne.gestes_donjon." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _chercher("textes", cle)
    if isinstance(v, str):
        try:
            return v.format(**valeurs) if valeurs else v
        except (KeyError, IndexError, ValueError):
            pass
    return T("gestes_donjon." + cle, repli, **valeurs)


def _court(texte, n=None):
    n = n or int(G("detail_max", 160))
    texte = " ".join(str(texte or "").split())
    return texte if len(texte) <= n else texte[:n - 1] + "…"


def _expedition(bot, ident):
    """D1b-236 : la fiche de l'expédition `ident` dans content/world/expeditions.json de l'atelier (catalogue de
    D1b-166 : on y entre par Homer Cenaire dans un hall de guilde, pas par un gardien sur la carte d'entrée), avec le
    catalogue entier ; (None, None) si ce donjon n'est pas une expédition."""
    try:
        cat = json.loads((bot.atelier / "content" / "world" / "expeditions.json").read_text("utf-8"))
    except (OSError, ValueError):
        return None, None
    return next((e for e in cat.get("expeditions", []) if str(e.get("donjon")) == ident), None), cat


async def _entrer_expedition(bot, ident, exp, cat, lignes):
    """D1b-236 : comme un joueur d'une guilde : le hall de guilde, Homer, « les offres », l'expédition, « commencer » ;
    attendu : la première salle de l'expédition. Le personnage du bot fonde d'abord une guilde s'il n'en a pas
    (`.guilde créer`, guildalogemme donnée ; refus du serveur s'il en a déjà une : sans effet)."""
    hall = (cat.get("halls") or [{}])[0].get("carte")
    salle1 = exp["salles"][0]["carte"]
    quoi = X("entree_expedition", "entrée (Homer {h} dans le hall {c})", h=cat.get("homer"), c=hall)
    await bot.commande(R("commandes.objet", ".item {objet} {quantite}").format(objet=G("guildalogemme", 1575), quantite=1))
    await asyncio.sleep(float(G("avant_gardien_s", 1)))
    # un nom par personnage (deux bots sur le même serveur : le nom d'une guilde est unique)
    n = int(getattr(bot, "perso", 0) or 0)
    suffixe = "".join(chr(65 + (n // 26 ** k) % 26) for k in range(3))
    await bot.commande(G("guilde_creer", ".guilde créer {nom}").format(nom=G("guilde_nom", "EssaisExpe") + suffixe))
    await asyncio.sleep(float(G("avant_gardien_s", 1)) * 2)
    if not hall or (bot.carte != hall and not await bot.aller(hall)):
        lignes.append({"verdict": C.KO, "quoi": quoi, "detail": X("teleport_rate", "téléportation impossible")})
        return
    await asyncio.sleep(float(G("avant_gardien_s", 1)))
    homer = next((a for a, m in bot.pnj.items() if int(m) == int(cat.get("homer", -1))), None)
    if homer is None:
        lignes.append({"verdict": C.KO, "quoi": quoi, "detail": X("sans_homer", "Homer absent du hall de guilde")})
        return
    case = bot.acteurs.get(homer, -1)
    if case >= 0:
        await bot.marcher_a_cote(case)
    suite = [cat["demanderOffres"], exp["selection"], exp["commencer"]]
    bot.vider_evenements()
    await bot.parler(homer)
    vu, ev = [], await bot.attendre(lambda e: e[0] == "ios", float(G("homer_attente_s", 6)))
    for rep in suite:
        if ev is None or ev[0] != "ios" or rep not in ev[2]:
            break
        vu.append(rep)
        await bot.repondre(rep)
        ev = await bot.attendre(lambda e: e[0] in ("jss", "ios"), float(G("homer_attente_s", 6)))
    entre = ev is not None and ev[0] == "jss" and ev[1] == salle1
    lignes.append({"verdict": C.OK if entre else C.KO, "quoi": quoi,
                   "detail": X("dans_salle1_exp", "dans la salle 1 ({c})", c=salle1) if entre else
                   X("pas_entre_exp", "pas entré : réponses {v} sur {s} ; {m}", v=vu, s=suite, m=bot.messages[-2:])})


async def _jusqua_entree(bot, scenarios, params, lignes):
    """La clé, le gardien (ou la grille), puis s'arrêter dans la première salle (sans combat)."""
    ident = str(params.get("id"))
    exp, cat = _expedition(bot, ident)
    if exp is not None:
        await _entrer_expedition(bot, ident, exp, cat, lignes)
        return
    d = json.loads((bot.atelier / "datos" / "dungeons.json").read_text("utf-8"))[ident]
    salles, entree = d["rooms"], d["entrance"]
    parcours = scenarios.lire_parcours(bot)
    fiche = parcours.get("donjons", {}).get(ident, {})
    salles = fiche.get("combats", salles)
    entree = fiche.get("entree", entree)
    requis = fiche.get("clef", d.get("required"))[:1] if fiche.get("clef") else d.get("required")
    bot.parcours = parcours if fiche else {}
    bot.fiche_parcours = fiche
    if requis and params.get("cle", "1") != "0":
        for objet, qte in requis:
            bot.vider_evenements()
            await bot.commande(R("commandes.objet", ".item {objet} {quantite}").format(objet=objet, quantite=qte))
            await bot.attendre(lambda e: e[0] in ("texte", "itn"), float(G("cle_attente_s", 5)))
    if bot.carte != entree and not await bot.aller(entree):
        lignes.append({"verdict": C.KO, "quoi": X("entree", "entrée {e}", e=entree),
                       "detail": X("teleport_rate", "téléportation impossible")})
        return
    await asyncio.sleep(float(G("avant_gardien_s", 1)))
    # D1b-236 : entrée par un objet (Gelaxième Dimension 24 : objet 996, référence 149 du client), déclarée dans
    # datos/entrees_donjons.json ; l'objet est donné plus haut avec la clé (required) ou ici.
    try:
        par_objet = json.loads((bot.atelier / "datos" / "entrees_donjons.json").read_text("utf-8")) \
            .get("donjons", {}).get(ident, {}).get("entree_par_objet")
    except (OSError, ValueError):
        par_objet = None
    if par_objet:
        import gestes_plus
        await bot.commande(R("commandes.objet", ".item {objet} {quantite}").format(objet=par_objet["objet"], quantite=1))
        await asyncio.sleep(float(G("avant_gardien_s", 1)) * 2)
        bot.vider_evenements()
        try:
            await gestes_plus.g_utiliser_objet(bot, {"objet": str(par_objet["objet"])}, {})
        except Exception as e:
            lignes.append({"verdict": C.BOT, "quoi": X("entree_objet", "entrée par l'objet {o}", o=par_objet["objet"]),
                           "detail": _court(e)})
            return
        if bot.carte != par_objet["carte"]:
            await bot.attendre(lambda e: e[0] == "jss" and e[1] == par_objet["carte"], float(G("grille_attente_s", 10)))
        entre = bot.carte == par_objet["carte"]
        lignes.append({"verdict": C.OK if entre else C.KO, "quoi": X("entree_objet", "entrée par l'objet {o}", o=par_objet["objet"]),
                       "detail": X("grille_detail", "sur la carte {c} ; {m}", c=bot.carte, m=bot.messages[-1:])})
        return
    # D1b-236 : une grille à clef sur la carte d'entrée, sans gardien (Larves 33, Kralamoure 31), comme le scénario
    # complet (scenarios.donjon, D1a-38) : levier « porte » du parcours.
    porte = next((l for l in parcours.get("leviers", []) if l.get("genre") == "porte"
                  and str(l.get("donjon")) == ident), None)
    if porte and porte["element"] in bot.elements:
        await bot.marcher_a_cote(porte["case"])
        bot.vider_evenements()
        await bot.utiliser(porte["element"], bot.elements[porte["element"]]["actifs"][0][0])
        await bot.attendre(lambda e: e[0] == "jss" and e[1] == salles[0], float(G("grille_attente_s", 10)))
        entre = bot.carte == salles[0]
        lignes.append({"verdict": C.OK if entre else C.KO,
                       "quoi": X("entree_grille", "entrée par la grille {g} sur {e}", g=porte["element"], e=entree),
                       "detail": X("grille_detail", "sur la carte {c} ; {m}", c=bot.carte, m=bot.messages[-1:])})
        return
    if not bot.pnj:
        lignes.append({"verdict": C.KO, "quoi": X("entree", "entrée {e}", e=entree),
                       "detail": X("sans_gardien", "aucun gardien sur la carte d'entrée")})
        return
    await scenarios.passer_le_gardien(bot, params, salles, entree, lignes)


def ordre_du_serveur(bot, ident):
    """L'ordre des salles du serveur : table DungeonRooms de bases/world.db de l'atelier (écrite par DungeonManager.Store
    au démarrage, après OrderRooms et les parcours), lue en lecture seule. None si absente."""
    import sqlite3
    f = bot.atelier / "bases" / str(G("base_monde", "world.db"))
    if not f.exists():
        return None
    try:
        with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
            ordre = [r[0] for r in c.execute("SELECT MapId FROM DungeonRooms WHERE DungeonId = ? ORDER BY Position", (int(ident),))]
    except (sqlite3.Error, ValueError):
        return None
    return ordre or None


def ordre_des_salles(bot, ident):
    """L'ordre des salles que suit le serveur pour un donjon à vagues : `salles_world_db` (position) de sa fiche
    datos/meca-donjon/*-<id>.json, quand il diffère de celui de dungeons.json (Mémoire d'Orukam : le serveur fait entrer
    en 211550208, la 2e salle de dungeons.json). None s'il n'y a rien à corriger.
    Tour 2 : d'abord la table DungeonRooms du serveur (tous les donjons, pas seulement ceux à vagues)."""
    ordre = ordre_du_serveur(bot, ident)
    if ordre:
        return ordre
    for f in (bot.atelier / "datos" / "meca-donjon").glob(f"*-{ident}.json"):
        try:
            salles = json.loads(f.read_text("utf-8")).get("donjon", {}).get("salles_world_db") or []
        except (OSError, ValueError):
            continue
        ordre = [s["map"] for s in sorted(salles, key=lambda s: s.get("position", 0)) if "map" in s]
        if ordre:
            return ordre
    return None


async def sortir_du_combat(bot):
    """Un combat encore ouvert (combat à vagues que `.gagner` ne finit pas, voir essais\tour2-defauts.md de D1a-82) :
    `.annuler` du staff, pour que le cas suivant puisse se téléporter (la campagne n'essaie que `.gagner`)."""
    if not getattr(bot, "combat", None) or not bot.combat.actif or not G("annuler_si_combat", True):
        return
    bot.vider_evenements()
    await bot.commande(R("commandes.annuler", ".annuler"))
    await bot.attendre(lambda e: e[0] == "jss", float(G("annuler_attente_s", 10)))
    bot.log("  " + X("annule", "combat encore ouvert : .annuler"))


def brancher_secours(bot, apres_s, notes):
    """Le secours `.gagner` pendant le geste (voir l'en-tête) : remplace, le temps du geste, `bot.combat.jouer` (guet du
    délai et de la vie) et `bot.envoyer` (un abandon « bloqué » devient `.gagner`). Rend la fonction qui remet tout."""
    import time
    cb = bot.combat
    jouer_avant, envoyer_avant = cb.jouer, bot.envoyer
    seuil = float(G("secours_vie", 0.35))
    etat = {"en_combat": False, "fait": 0, "voulu": False}

    async def gagner(raison):
        if etat["fait"] >= int(G("secours_max", 8)):
            return
        etat["fait"] += 1
        notes.append(X("secours", "victoire par .gagner en {carte} ({r})", carte=bot.carte, r=raison))
        bot.log("  " + notes[-1])
        await envoyer_avant("ktm", proto.Pb().octets(2, R("commandes.gagner", ".gagner")).var(3, 0).fin())

    async def envoyer(op, contenu=b""):
        if op == "kme" and etat["en_combat"] and not etat["voulu"] and not cb.fini.is_set():
            await gagner(X("secours_bloque", "le joueur simple allait abandonner"))
            return None
        return await envoyer_avant(op, contenu)

    async def guetter(t0):
        # un combat à vagues continue après .gagner (la vague suivante arrive) : on recommence après
        # secours_relance_s, secours_max fois au plus par combat
        prochain, dernier = t0 + apres_s, t0
        while etat["fait"] < int(G("secours_max", 8)):
            await asyncio.sleep(1)
            if cb.fini.is_set():
                return
            maintenant = time.monotonic()
            if maintenant > prochain:
                await gagner(X("secours_delai", "pas fini en {s} s", s=round(maintenant - t0)))
                prochain, dernier = maintenant + float(G("secours_relance_s", 8)), maintenant
            elif bot.vie_max and 0 < bot.vie < seuil * bot.vie_max and maintenant - dernier > float(G("secours_relance_s", 8)):
                await gagner(X("secours_vie", "vie {v}/{m}", v=bot.vie, m=bot.vie_max))
                prochain, dernier = maintenant + float(G("secours_relance_s", 8)), maintenant

    async def jouer(delai=None, placer=True):
        etat.update(en_combat=True, fait=0, voulu=bool(getattr(cb, "abandonner", False)))
        t = asyncio.create_task(guetter(time.monotonic()))
        try:
            res = await jouer_avant(delai, placer)
        finally:
            t.cancel()
            etat["en_combat"] = False
        if res and res.get("gagne") and bot.vie_max and bot.vie < bot.vie_max and G("secours_soigner", True):
            # salle gagnée : soigné par .soigner (comme avant le geste) au lieu des 5 minutes de repos du scénario
            bot.vie = bot.vie_max

            async def soigner():
                await asyncio.sleep(float(G("secours_soigner_apres_s", 3)))
                await envoyer_avant("ktm", proto.Pb().octets(2, R("commandes.soigner", ".soigner")).var(3, 0).fin())
            asyncio.create_task(soigner())
        return res

    cb.jouer, bot.envoyer = jouer, envoyer

    def remettre():
        for o, k in ((cb, "jouer"), (bot, "envoyer")):
            if k in vars(o):
                delattr(o, k)
    return remettre


async def g_donjon(bot, d, ctx):
    """donjon id=<n> [jusqua=fin|entree] [options du scénario donjon et du combat] : voir l'en-tête du fichier."""
    import scenarios
    if not d.get("id"):
        raise C.EchecGeste(C.BOT, X("sans_id", "donjon : id= manquant"))
    params = {k: str(v) for k, v in d.items()}
    jusqua = params.pop("jusqua", G("jusqua_defaut", "fin"))
    refus_ok = str(params.pop("refus", "ok" if G("refus_ok", True) else "a-voir")) == "ok"
    sans_gardien_ok = str(params.pop("sans_gardien", "a-voir")) == "ok"
    secours_s = float(params.pop("secours", G("secours_defaut_s", 0)) or 0)
    secours = []
    remettre_secours = brancher_secours(bot, secours_s, secours) if secours_s > 0 else None
    # ce que le scénario change dans le bot, remis comme avant à la fin du geste
    garde_etat = {k: bot.etat_scenario.get(k) for k in ("total", "fait")} if isinstance(getattr(bot, "etat_scenario", None), dict) else None
    garde_options = getattr(bot, "options_combat", None)
    bot.options_combat = {**(garde_options or {}), **params}
    lignes = []
    combats_avant = ctx.get("combats", 0)
    await sortir_du_combat(bot)
    if G("soigner_avant", True) and not bot.combat.actif:
        # comme le geste combat d'une fiche (personae.admin.soigner_avant_combat) : un cas d'avant a pu laisser le
        # personnage blessé
        bot.vider_evenements()
        await bot.commande(R("commandes.soigner", ".soigner"))
        await bot.attendre(lambda e: e[0] == "texte", float(G("soigner_attente_s", 5)))
    lire_parcours_avant = None
    import scenarios as _sc
    ident = str(d.get("id"))
    try:
        donnees = json.loads((bot.atelier / "datos" / "dungeons.json").read_text("utf-8")).get(ident, {})
    except (OSError, ValueError):
        donnees = {}
    ordre = ordre_des_salles(bot, ident) if G("ordre_du_serveur", True) else None
    if ordre and ordre != donnees.get("rooms") and "combats" not in _sc.lire_parcours(bot).get("donjons", {}).get(ident, {}):
        # le scénario lit l'ordre des salles dans dungeons.json, ou dans parcours.json quand le donjon y est : on lui
        # donne, le temps du geste, celui du serveur (sans rien écrire dans les données de l'atelier)
        lire_parcours_avant = _sc.lire_parcours

        def lire_parcours_corrige(b, _avant=lire_parcours_avant, _o=ordre):
            p = _avant(b)
            # une fiche de parcours sans « combats » (Maison de Papa Nowel : nom et boss seulement) garde le reste
            p = {**p, "donjons": {**p.get("donjons", {}), ident: {**p.get("donjons", {}).get(ident, {}), "combats": _o}}}
            return p
        _sc.lire_parcours = lire_parcours_corrige
        bot.log("  " + X("ordre_corrige", "donjon {i} : salles dans l'ordre du serveur {o}", i=ident, o=ordre))
    try:
        if jusqua == "entree":
            await _jusqua_entree(bot, scenarios, params, lignes)
        else:
            await scenarios.donjon(bot, params, lignes)
    except (KeyError, FileNotFoundError) as e:
        raise C.EchecGeste(C.BOT, X("donjon_inconnu", "donjon {i} inconnu des données de l'atelier ({e})", i=d.get("id"), e=e))
    finally:
        if remettre_secours is not None:
            remettre_secours()
        await sortir_du_combat(bot)
        if lire_parcours_avant is not None:
            _sc.lire_parcours = lire_parcours_avant
        bot.options_combat = garde_options
        for k, v in (("parcours", {}), ("fiche_parcours", {})):
            setattr(bot, k, v)
        if getattr(bot, "combat", None) is not None:
            bot.combat.frapper_chef = False
            bot.combat.pantin = ""
            bot.combat.abandonner = False
        if garde_etat is not None:
            bot.etat_scenario.update(garde_etat)
    # les combats du scénario comptent pour le cas (graines notées, combat fini à la fin du cas)
    n_combats = sum(1 for l in lignes if "resultat" in l or "groupe" in l)
    ctx["combats"] = combats_avant + n_combats
    icone = {C.OK: "✅", C.KO: "❌", C.BOT: "🤖", C.VOIR: "👀"}
    etapes = [f"{icone.get(l['verdict'], '·')} {l.get('quoi', '')}" for l in lignes]
    ctx["mode"] = X("mode", "donjon {i} ({j}) : {e}", i=d.get("id"), j=jusqua, e=" · ".join(etapes) or "—")
    if secours:
        ctx["mode"] += " · " + " · ".join(secours)
        ctx["secours"] = ctx.get("secours", []) + secours
    ctx.setdefault("donjon", []).extend({"verdict": l["verdict"], "quoi": l.get("quoi", ""), "detail": _court(l.get("detail"), 400)}
                                        for l in lignes)
    bot.log("  " + ctx["mode"])
    mauvaises = [l for l in lignes if l["verdict"] in (C.KO, C.BOT)]
    if not lignes:
        raise C.EchecGeste(C.BOT, X("rien", "donjon {i} : le scénario n'a rien fait", i=d.get("id")))
    if mauvaises:
        # la première étape ratée décide : un combat perdu (🤖) laisse le personnage ailleurs que la sortie, et la
        # ligne « sortie » ❌ qui suit n'en est que la conséquence
        l = mauvaises[0]
        if l["verdict"] == C.BOT:
            ctx["perdu"] = True
        raise C.EchecGeste(l["verdict"], X("etape_ko" if l["verdict"] == C.KO else "etape_bot", "donjon {i} : {q} — {det}",
                                           i=d.get("id"), q=l.get("quoi", ""), det=_court(l.get("detail"))))
    pire = C.OK
    for l in lignes:
        v = l["verdict"]
        if v == C.VOIR and refus_ok and l.get("refus") and (l.get("resultat") or {}).get("gagne"):
            v = C.OK            # salle gagnée avec des gestes refusés par le serveur : noté, pas 👀
        if v == C.VOIR and sans_gardien_ok and "resultat" not in l and "groupe" not in l and l is lignes[0]:
            v = C.OK            # sans_gardien=ok : donjon sans gardien ni porte (dimension), entrée par .teleport voulue par la fiche
        if C.GRAVITE.get(v, 0) > C.GRAVITE[pire]:
            pire = v
    if pire == C.VOIR:
        for l in lignes:
            if l["verdict"] == C.VOIR:
                ctx["avertissements"].append(X("etape_voir", "donjon {i} : {q} — {det}", i=d.get("id"), q=l.get("quoi", ""),
                                               det=_court(l.get("detail"))))
    if jusqua != "entree" and not params.get("perdre") and not any(l.get("quoi") == "sortie" for l in lignes):
        raise C.EchecGeste(C.BOT, X("pas_fini", "donjon {i} : parcours pas allé jusqu'à la sortie ({e})", i=d.get("id"),
                                    e=" · ".join(etapes)))


def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES (appelé par gestes_plus.gestes)."""
    global C
    C = campagne
    relire()
    return {"donjon": (g_donjon, "id")}
