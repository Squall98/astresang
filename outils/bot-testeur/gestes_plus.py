"""Les gestes qui manquaient au bot (étape D1a-76) : parler à un PNJ et lui répondre, la banque, déposer un objet,
utiliser un objet du sac, envoyer un message tel que le jeu l'envoie, l'échange entre deux joueurs, le second joueur
seul, le groupe à deux (et le combat à deux), entrer dans la salle d'un donjon, choisir un défi précis.

Branchés sur la campagne par `campagne.GESTES` (fin de campagne.py). Schéma : cas/SCHEMA.md ; réglages : la clé
`campagne.gestes_plus` de reglages.json ; textes : `gestes_plus.*` de textes.json. Le code garde ses valeurs de repli.
"""
import asyncio
import shlex
import sqlite3
import time

import carte
import proto
from config import R, T

C = None      # le module campagne (EchecGeste, verdicts, GESTES, lire_geste…), donné par brancher()

# D1a-80 : points de branchement pour les autres fichiers de gestes (gestes_objets.py…)
VALEURS = {}  # préfixe d'une valeur de `envoyer` (« offre », « coffre »…) -> fonction(bot, reste, ctx) -> int
AVANT = []    # fonctions(bot) appelées avant chaque geste de ces fichiers (ex. : brancher l'écoute du serveur)
APRES_FERMER = []   # async fonctions(bot, d, ctx) après « fermer » (D1a-80 : le mod ferme aussi la fenêtre à l'écran)


def G(cle, repli):
    return R("campagne.gestes_plus." + cle, repli)


def echec(verdict, cle, repli, **v):
    return C.EchecGeste(verdict, T("gestes_plus." + cle, repli, **v))


def entier(d, cle, defaut=None):
    v = d.get(cle, defaut)
    return defaut if v in (None, "") else int(v)


def oui(v):
    return str(v).lower() in ("1", "true", "oui", "ok", "yes")


# ─── lire un geste dont une valeur contient des espaces (texte="…") ──────────────────────

def lire(texte):
    """« envoyer op=ktm f2="bonjour à tous" f3=4 » -> {"op": "ktm", "f2": "bonjour à tous", "f3": "4"} (shlex)."""
    try:
        mots = shlex.split(texte, posix=True)
    except ValueError:
        mots = texte.split()
    if any("=" not in m for m in mots[1:]) and len(mots) > 2:
        return None          # une phrase libre qui commence par le nom d'un geste (« second bot : chat … »)
    d = {}
    for m in mots[1:]:
        if "=" in m:
            k, v = m.split("=", 1)
            d[k] = v
    return d


# ─── l'inventaire : l'uid d'un objet du sac (copie des bases, lecture seule) ─────────────

def uid_de(bot, gid, position=None, minimum=1):
    """L'uid de la pile de cet objet dans le sac (Position 63) du personnage en jeu. Le serveur écrit le sac dans
    CharacterItems à chaque ajout (DatabaseManager.SaveInventoryItem) : la copie des bases fait foi."""
    position = G("position_sac", 63) if position is None else position
    f = bot.atelier / "bases" / "world.db"
    fin = time.monotonic() + G("uid_attente_s", 3)
    while True:
        with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
            r = c.execute("SELECT Uid, Quantity FROM CharacterItems WHERE CharacterId=? AND Gid=? AND Position=? "
                          "AND Quantity>=? ORDER BY Quantity DESC, Uid LIMIT 1",
                          (bot.perso_choisi, int(gid), int(position), int(minimum))).fetchone()
        if r or time.monotonic() > fin:
            return r[0] if r else None
        time.sleep(0.3)


async def second_etat(bot):
    """L'état du second bot (son personnage, son nom, sa carte)."""
    return await C.ordre_au_second(bot, "etat", G("second_delai_s", 20))


def valeur_champ(bot, v, ctx):
    """Une valeur d'un champ de `envoyer` : entier, uid:<objet>, moi, second, carte, ou un texte."""
    s = str(v)
    if s.lstrip("-").isdigit():
        return int(s)
    if s.startswith("uid:"):
        u = uid_de(bot, int(s[4:]))
        if u is None:
            raise echec(C.BOT, "uid_absent", "objet {o} absent du sac du personnage (copie des bases)", o=s[4:])
        return u
    if s == "moi":
        return int(bot.perso or bot.perso_choisi)
    if s == "carte":
        return int(bot.carte)
    if s == "second":
        sec = ctx.get("_second_perso")
        if sec is None:
            raise echec(C.BOT, "second_inconnu", "le personnage du second joueur n'est pas connu (geste « second-etat » avant)")
        return int(sec)
    if s == "second-nom":        # D1a-80 : le nom du personnage du second (message privé ktb f5, contact koq)
        nom = ctx.get("_second_nom")
        if not nom:
            raise echec(C.BOT, "second_inconnu", "le personnage du second joueur n'est pas connu (geste « second-etat » avant)")
        return str(nom)
    if s == "moi-nom":           # D1a-80 : le nom de son propre personnage
        return str(getattr(bot, "perso_nom", "") or "")
    prefixe, deux_points, reste = s.partition(":")
    if deux_points and prefixe in VALEURS:     # D1a-80 : offre:<objet>, coffre:<objet>, ligne:<objet>… (gestes_objets.py)
        return VALEURS[prefixe](bot, reste, ctx)
    return s


# ─── D1a-80 : écouter le serveur, champs imbriqués ─────────────────────────────────────────

def ecoute(bot):
    """Branche une fois par bot une écoute des messages du serveur, sans toucher bot.py : garde le dernier message de
    chaque code (bot._vus[code] = (heure, contenu)) et met dans la file d'événements les codes qu'un geste attend
    (bot._ecoutes) : `envoyer … attendre=<code>` voit ainsi tout code, pas seulement ceux de campagne.ops_evenements."""
    if getattr(bot, "_ecoute_gp", False):
        return
    origine = bot.du_serveur
    bot._vus, bot._ecoutes = {}, set()

    async def du_serveur(op, c, liaison):
        bot._vus[op] = (time.monotonic(), c)
        if op in bot._ecoutes and op not in R("campagne.ops_evenements", ["hng"]):
            bot.evenements.put_nowait((op, c))
        return await origine(op, c, liaison)

    bot.du_serveur = du_serveur
    bot._ecoute_gp = True


def ecouter(bot, *ops):
    """Les codes que le prochain geste attend (ajoutés à l'écoute)."""
    ecoute(bot)
    bot._ecoutes.update(o for o in ops if o)


def construire(bot, d, ctx):
    """Le message de `envoyer` : clés fN (valeur) et fN.M.K (champ imbriqué : f2.4.1="nom" -> f2 { f4 { f1 "nom" } }),
    chacune avec sa valeur (voir valeur_champ). fN.M=… et fN=… ne se mélangent pas sur le même numéro."""
    arbre = {}
    for k, v in d.items():
        if k[:1] != "f":
            continue
        chemin = k[1:].split(".")
        if not all(m.isdigit() for m in chemin):
            continue
        noeud = arbre
        for m in chemin[:-1]:
            noeud = noeud.setdefault(int(m), {})
            if not isinstance(noeud, dict):
                raise echec(C.BOT, "envoyer_champ_double", "envoyer : le champ {k} est à la fois une valeur et un message", k=k)
        noeud[int(chemin[-1])] = valeur_champ(bot, v, ctx)

    def ecrire(n):
        pb = proto.Pb()
        for num in sorted(n):
            v = n[num]
            if isinstance(v, dict):
                pb.msg(num, ecrire(v))
            elif isinstance(v, int):
                pb.var(num, v)
            else:
                pb.octets(num, v)
        return pb
    return ecrire(arbre).fin()


# ─── envoyer un message comme le jeu ──────────────────────────────────────────────────────

async def g_envoyer(bot, d, ctx):
    """envoyer op=<code> [fN=<valeur>]… [attendre=<code>] [s=<délai>] : envoie un message du jeu tel quel (boutons
    sans geste propre : « Transférer » kez/kcg/kgx, s'asseoir khl, émoticône hov, succès mga…). Valeurs : entier,
    uid:<objet du sac>, moi, second, carte, ou un texte. attendre=<code> : la réponse attendue du serveur (sinon ❌)."""
    op = str(d.get("op", ""))
    if not op:
        raise echec(C.BOT, "envoyer_sans_op", "envoyer : op= manquant")
    corps = construire(bot, d, ctx)      # D1a-80 : champs imbriqués (f2.4.1=…)
    attendu = d.get("attendre")
    ecouter(bot, attendu)                 # D1a-80 : tout code attendu, même hors de campagne.ops_evenements
    bot.vider_evenements()
    await bot.envoyer(op, corps)
    ctx.setdefault("envoyes", []).append(op)
    if attendu:
        ev = await bot.attendre(lambda e: e[0] == attendu, float(d.get("s", G("reponse_s", 5))))
        if ev is None:
            raise echec(C.KO, "envoyer_sans_reponse", "{op} : pas de réponse {r} du serveur", op=op, r=attendu)
    await asyncio.sleep(float(d.get("apres_s", G("apres_envoi_s", 0.8))))


# ─── parler à un PNJ, répondre ─────────────────────────────────────────────────────────────

def pnj_de(bot, pnj, rang=None, case=None):
    """L'acteur (id négatif de la carte) d'un PNJ donné par son modèle (n° de PNJ) ou par son id d'acteur.
    D1a-89 : parmi des PNJ identiques, rang=<n> (1 = le premier que le serveur a numéroté : -20000, puis -20001…) ou
    case=<n> (celui qui est sur cette case)."""
    if rang is not None or case is not None:
        memes = sorted((a for a, m in bot.pnj.items() if pnj is None or m == pnj or a == pnj), key=abs)
        if case is not None:
            memes = [a for a in memes if bot.acteurs.get(a) == case]
        n = 1 if rang is None else rang
        return memes[n - 1] if 1 <= n <= len(memes) else None
    if pnj is None:
        return next(iter(bot.pnj), None)
    if pnj < 0 and pnj in bot.pnj:
        return pnj
    return next((a for a, m in bot.pnj.items() if m == pnj), None)


async def g_parler(bot, d, ctx):
    """parler pnj=<n° du PNJ> [rang=<n>|case=<n>] [reponse=<id>] [reponses=<id>,<id>…] [absente=ko|a-voir|ok] [muet=ok] : marche à côté du PNJ de la
    carte, lui parle (iov), attend sa question (ios), puis donne les réponses dans l'ordre (ioy), chacune seulement si le
    serveur la propose. Une réponse pas proposée : ❌ (absente=…). Après la dernière : attend la suite (ios, kld, carte)."""
    pnj = entier(d, "pnj")
    rang, sur_case = d.get("rang"), d.get("case")
    rang, sur_case = int(rang) if rang is not None else None, int(sur_case) if sur_case is not None else None
    acteur = pnj_de(bot, pnj, rang, sur_case)
    if acteur is None:
        if rang is not None or sur_case is not None:
            raise echec(C.KO, "pnj_rang_absent", "PNJ {p}, rang {r}, case {k} : absent de la carte {c} (vus : {v})",
                        p=pnj, r=rang or "-", k=sur_case or "-", c=bot.carte,
                        v=sorted(((a, m, bot.acteurs.get(a)) for a, m in bot.pnj.items()), key=lambda x: abs(x[0])))
        raise echec(C.KO, "pnj_absent", "PNJ {p} absent de la carte {c} (PNJ vus : {v})", p=pnj, c=bot.carte,
                    v=sorted(set(bot.pnj.values())) or "aucun")
    case = bot.acteurs.get(acteur, -1)
    if case >= 0 and carte.distance(bot.case, case) > 1:
        if await bot.marcher_a_cote(case) is None:
            await bot.marcher_au_plus_pres(case)
    bot.vider_evenements()
    await bot.parler(acteur)
    ev = await bot.attendre(lambda e: e[0] in ("ios", "kld", "jss"), bot.delai("parler_s", G("parler_s", 6)))
    if ev is None or ev[0] != "ios":
        # D1b-235 lot 14 : muet=ok, un PNJ sans dialogue dans son modèle (le serveur ferme quand même l'objectif
        # « parler à », quêtes 1549 et 1949) : pas de question, ce n'est pas un échec du geste
        if str(d.get("muet", "")).lower() == "ok":
            ctx.setdefault("dialogue", []).append({"question": None, "reponses": []})
            return
        raise echec(C.KO, "pnj_muet", "PNJ {p} : pas de question (ios) après le clic « parler »", p=pnj)
    ctx.setdefault("dialogue", []).append({"question": ev[1], "reponses": ev[2]})
    brut = [x.strip() for x in str(d.get("reponses", d.get("reponse", ""))).split(",") if x.strip()]
    # D1b-172 : « premiere » / « derniere » = la 1re / la dernière réponse que le PNJ propose à la question
    # en cours (comme un joueur qui choisit), un mot par question.
    mots = {G("reponse_premiere", "premiere"): 0, G("reponse_derniere", "derniere"): -1}
    reponses = []
    for x in brut:
        if x in mots:
            offertes = (ctx.get("dialogue") or [{}])[-1].get("reponses") or []
            if not offertes or (reponses and (ctx.get("suites") or [None])[-1] != "ios"):
                break   # plus de question ouverte : le dialogue est fini
            r = offertes[mots[x]]
        elif x.lstrip("-").isdigit():
            r = int(x)
        else:
            continue
        reponses.append(r)
        await repondre(bot, r, ctx, d.get("absente", C.KO))
    ctx["mode"] = T("gestes_plus.mode_parler", "dialogue avec le PNJ {p} : {n} réponse(s)", p=pnj, n=len(reponses))
    if rang is not None or sur_case is not None:
        ctx["mode"] += T("gestes_plus.mode_parler_acteur", " (acteur {a}, case {c})", a=acteur, c=case)
        bot.log("  " + ctx["mode"])


async def repondre(bot, r, ctx, absente=None):
    dernier = (ctx.get("dialogue") or [{}])[-1]
    offertes = dernier.get("reponses") or (bot.dialogue[1] if bot.dialogue else [])
    if r not in offertes:
        v = absente or C.KO
        if v == C.OK:
            return
        raise C.EchecGeste(v, T("gestes_plus.reponse_absente", "réponse {r} pas proposée par le PNJ (proposées : {o})",
                                r=r, o=offertes or "aucune"))
    bot.vider_evenements()
    await bot.repondre(r)
    ev = await bot.attendre(lambda e: e[0] in ("ios", "kld", "jss") or (e[0] == "combat" and e[1] == "placement")
                            or e[0] == G("banque.ouverte", "kci"), bot.delai("parler_s", G("parler_s", 6)))
    suite = ev[0] if ev else None
    dernier.setdefault("donnees", []).append(r)
    if ev and ev[0] == "ios":
        ctx["dialogue"].append({"question": ev[1], "reponses": ev[2]})
    if ev and ev[0] == "combat":
        ctx["combats"] = ctx.get("combats", 0) + 1      # la réponse lance un combat (quête à vagues…)
    ctx.setdefault("suites", []).append(suite)
    await asyncio.sleep(G("apres_reponse_s", 0.5))


async def g_repondre(bot, d, ctx):
    """repondre reponse=<id> [absente=ko|a-voir|ok] : répond au dialogue en cours (après « parler »)."""
    if not ctx.get("dialogue") and not bot.dialogue:
        raise echec(C.BOT, "pas_de_dialogue", "repondre : aucun dialogue ouvert")
    if not ctx.get("dialogue"):
        ctx["dialogue"] = [{"question": bot.dialogue[0], "reponses": bot.dialogue[1]}]
    await repondre(bot, entier(d, "reponse"), ctx, d.get("absente", C.KO))


async def g_fermer(bot, d, ctx):
    """fermer [fenetres=<A>,<B>…] : ferme la fenêtre ouverte (dialogue, banque, échange, atelier) comme la croix du jeu
    (kla). D1a-80 : kla injecté par le bot ferme la fenêtre côté serveur mais pas à l'écran (vu par D1b-99) ; avec le
    jeu, le mod ferme aussi les fenêtres (gestes_objets.py : fermer_a_l_ecran)."""
    bot.vider_evenements()
    await bot.envoyer(G("fermer_op", "kla"), b"")
    await asyncio.sleep(G("apres_fermeture_s", 0.5))
    for f in APRES_FERMER:
        await f(bot, d, ctx)


# ─── la banque ─────────────────────────────────────────────────────────────────────────────

async def g_banque(bot, d, ctx):
    """banque [carte=<n°>] : va chez un banquier (la carte du cas, sinon campagne.gestes_plus.banque.carte), lui parle
    et choisit « Je voudrais consulter mon coffre » (la réponse proposée parmi campagne.gestes_plus.banque.reponses,
    relevées dans Astresang/Banque/Banque.cs) ; attend l'ouverture (kci)."""
    banquiers = {int(k): v for k, v in (G("banque.banquiers", {"100": [5422, 259, 2556, 64366, 64367]}) or {}).items()}
    def acteur_banquier():
        return next((a for a, m in bot.pnj.items() if m in banquiers), None)
    acteur = acteur_banquier()
    if acteur is None:
        c = entier(d, "carte", G("banque.carte", 154010883))
        if not await bot.aller(c, bot.delai("teleport_s", 20)):
            raise echec(C.KO, "banque_carte", "téléportation à la banque (carte {c}) impossible", c=c)
        acteur = acteur_banquier()
    if acteur is None:
        raise echec(C.BOT, "banque_sans_banquier", "aucun banquier sur la carte {c}", c=bot.carte)
    modele = bot.pnj[acteur]
    case = bot.acteurs.get(acteur, -1)
    if case >= 0 and carte.distance(bot.case, case) > 1:
        if await bot.marcher_a_cote(case) is None:
            await bot.marcher_au_plus_pres(case)
    bot.vider_evenements()
    await bot.parler(acteur)
    ev = await bot.attendre(lambda e: e[0] in ("ios", "kld"), bot.delai("parler_s", G("parler_s", 6)))
    if ev is None or ev[0] != "ios":
        raise echec(C.KO, "banquier_muet", "le banquier {p} ne répond pas (ios)", p=modele)
    choix = next((r for r in ev[2] if r in banquiers[modele]), None)
    if choix is None:
        raise echec(C.KO, "banque_sans_reponse", "le banquier {p} ne propose pas « consulter mon coffre » (proposées : {o})",
                    p=modele, o=ev[2])
    bot.vider_evenements()
    await bot.repondre(choix)
    ouvert = await bot.attendre(lambda e: e[0] == G("banque.ouverte", "kci"), bot.delai("banque_s", G("banque.ouverture_s", 6)))
    if ouvert is None:
        raise echec(C.KO, "banque_fermee", "la banque ne s'ouvre pas (pas de {op} après la réponse {r})",
                    op=G("banque.ouverte", "kci"), r=choix)
    ctx["banque_ouverte"] = True
    ctx["mode"] = T("gestes_plus.mode_banque", "banque ouverte chez le banquier {p} (réponse {r})", p=modele, r=choix)
    await asyncio.sleep(G("banque.apres_s", 0.5))


async def g_deposer(bot, d, ctx):
    """deposer objet=<n°> [quantite=<n>|tout] : pose une pile du sac dans la fenêtre ouverte (banque, coffre de guilde,
    échange) comme un glisser-déposer avec sa quantité (kcr { f1: quantité, f2: uid }) ; attend la réponse du serveur."""
    gid = entier(d, "objet")
    q = str(d.get("quantite", "tout"))
    uid = uid_de(bot, gid)
    if uid is None:
        raise echec(C.BOT, "uid_absent", "objet {o} absent du sac du personnage (copie des bases)", o=gid)
    n = -1 if q == "tout" else int(q)
    bot.vider_evenements()
    await bot.envoyer(G("objet_op", "kcr"), proto.Pb().var(1, n).var(2, uid).fin())
    reponses = G("depot_reponses", ["ium", "ivj", "itd", "iua", "kfb", "kex", "kfs"])
    ev = await bot.attendre(lambda e: e[0] in reponses or e[0] == "texte", bot.delai("depot_s", G("depot_s", 4)))
    ctx.setdefault("depots", []).append({"objet": gid, "quantite": q, "uid": uid, "reponse": ev[0] if ev else None})
    if ev is None:
        raise echec(C.KO, "depot_sans_reponse", "objet {o} × {q} : aucune réponse du serveur", o=gid, q=q)
    await asyncio.sleep(G("apres_depot_s", 0.5))


async def g_kamas(bot, d, ctx):
    """kamas montant=<n> : dépose (positif) ou retire (négatif) des kamas dans la fenêtre ouverte (kee { f1: montant })."""
    m = entier(d, "montant", 0)
    bot.vider_evenements()
    await bot.envoyer(G("kamas_op", "kee"), proto.Pb().var(1, m).fin())
    await asyncio.sleep(G("apres_kamas_s", 0.8))


# ─── utiliser un objet du sac ──────────────────────────────────────────────────────────────

async def g_utiliser_objet(bot, d, ctx):
    """utiliser-objet objet=<n°> [fois=1] : double clic sur l'objet dans le sac (iuu { f3: uid }, ItemUseHandler),
    attend que le serveur le retire du sac (ium / iua) ou réponde par un texte."""
    gid = entier(d, "objet")
    for i in range(entier(d, "fois", 1)):
        uid = uid_de(bot, gid)
        if uid is None:
            raise echec(C.KO if i else C.BOT, "uid_absent", "objet {o} absent du sac du personnage (copie des bases)", o=gid)
        bot.vider_evenements()
        await bot.envoyer(G("utiliser_objet.op", "iuu"), proto.Pb().var(G("utiliser_objet.champ_uid", 3), uid).fin())
        reponses = G("utiliser_objet.reponses", ["ium", "iua", "itc", "ivj"])
        ev = await bot.attendre(lambda e: e[0] in reponses or e[0] in ("texte", "jss"), bot.delai("utiliser_objet_s", G("utiliser_objet.reponse_s", 5)))
        ctx.setdefault("objets_utilises", []).append({"objet": gid, "uid": uid, "reponse": ev[0] if ev else None})
        await asyncio.sleep(G("utiliser_objet.apres_s", 1.0))
    ctx["mode"] = T("gestes_plus.mode_utiliser_objet", "objet {o} utilisé ({n} fois)", o=gid, n=entier(d, "fois", 1))


# ─── le second joueur ──────────────────────────────────────────────────────────────────────

async def g_second(bot, d, ctx):
    """second geste="<geste>" [verdict=suivre|ignorer] : le second bot (--second) joue seul ce geste de fiche (ordre
    « geste … ») ; son verdict compte pour le cas (suivre, défaut), sauf verdict=ignorer."""
    geste = str(d.get("geste", ""))
    if not geste:
        raise echec(C.BOT, "second_sans_geste", "second : geste= manquant")
    r = await C.ordre_au_second(bot, f"geste {geste}", G("second_geste_s", 120))
    ctx.setdefault("seconds", []).append({"geste": geste, **({k: r.get(k) for k in ("verdict", "detail", "carte")} if isinstance(r, dict) else {})})
    ctx["second"] = r
    v = r.get("verdict") if isinstance(r, dict) else C.BOT
    if v != C.OK and str(d.get("verdict", "suivre")) != "ignorer":
        raise C.EchecGeste(v if v in C.GRAVITE else C.BOT, T("gestes_plus.second_rate", "second joueur, « {g} » : {d}",
                                                             g=geste, d=(r or {}).get("detail", v)))


async def g_second_etat(bot, d, ctx):
    """second-etat : lit le personnage, le nom et la carte du second (pour les gestes qui le visent : f1=second)."""
    e = await second_etat(bot)
    ctx["_second_perso"] = e.get("perso")
    ctx["_second_nom"] = e.get("nom")
    ctx["_second_carte"] = e.get("carte")
    return e


async def amener_le_second(bot, ctx, carte_=None):
    """Le second vient sur la carte du premier (ordre « va »), et ses données sont lues."""
    r = await C.ordre_au_second(bot, f"va {carte_ or bot.carte}", G("second_delai_s", 30))
    if not r.get("arrive"):
        raise echec(C.BOT, "second_pas_arrive", "le second joueur n'arrive pas sur la carte {c}", c=carte_ or bot.carte)
    await g_second_etat(bot, {}, ctx)
    await asyncio.sleep(G("apres_arrivee_second_s", 1.0))


# ─── l'échange entre deux joueurs ──────────────────────────────────────────────────────────

async def g_echange(bot, d, ctx):
    """echange [accepter=1|0] : le second vient sur la carte ; le premier lui demande un échange (kbl { f1: second,
    f3: 1 }) ; accepter=1 (défaut) : le second accepte (kgi), la fenêtre s'ouvre chez les deux (kha) ; accepter=0 : le
    second ne répond pas."""
    await amener_le_second(bot, ctx)
    bot.vider_evenements()
    await bot.envoyer(G("echange.demander", "kbl"), proto.Pb().var(1, int(ctx["_second_perso"])).var(3, G("echange.type", 1)).fin())
    ev = await bot.attendre(lambda e: e[0] in (G("echange.demande_vue", "kfz"), "texte"), bot.delai("echange_s", G("echange.reponse_s", 5)))
    if ev is None or ev[0] == "texte":
        raise echec(C.KO, "echange_refuse", "demande d'échange sans réponse du serveur{t}", t=(" : " + ev[1]) if ev else "")
    ctx["echange"] = "demande"
    if not oui(d.get("accepter", "1")):
        return
    r = await C.ordre_au_second(bot, "geste echange-accepter", G("second_geste_s", 60))
    if (r or {}).get("verdict") != C.OK:
        raise echec(C.KO, "echange_pas_accepte", "le second n'a pas pu accepter : {d}", d=(r or {}).get("detail"))
    ev = await bot.attendre(lambda e: e[0] == G("echange.ouvert", "kha"), bot.delai("echange_s", G("echange.reponse_s", 5)))
    if ev is None:
        raise echec(C.KO, "echange_pas_ouvert", "la fenêtre d'échange ne s'ouvre pas chez le premier (pas de {op})",
                    op=G("echange.ouvert", "kha"))
    ctx["echange"] = "ouvert"
    # avec le jeu, un kcr envoyé 1 ms après l'ouverture n'est pas pris dans l'offre (vu le 21/11, banque-echange-0001) :
    # une pause de joueur, le temps que la fenêtre s'ouvre
    await asyncio.sleep(G("echange.apres_ouverture_s", 1.0))


async def g_echange_accepter(bot, d, ctx):
    """echange-accepter : (le second) attend la demande d'échange (kfz) puis l'accepte (kgi) ; attend kha."""
    vue = G("echange.demande_vue", "kfz")
    ev = await bot.attendre(lambda e: e[0] == vue, bot.delai("echange_s", G("echange.reponse_s", 5)))
    # la demande a pu arriver avant l'ordre : on accepte quand même (le serveur tranche)
    bot.vider_evenements()
    await bot.envoyer(G("echange.accepter", "kgi"), b"")
    ok = await bot.attendre(lambda e: e[0] == G("echange.ouvert", "kha"), bot.delai("echange_s", G("echange.reponse_s", 5)))
    if ok is None:
        raise echec(C.KO, "echange_pas_ouvert", "la fenêtre d'échange ne s'ouvre pas chez le premier (pas de {op})",
                    op=G("echange.ouvert", "kha"))


async def g_echange_valider(bot, d, ctx):
    """echange-valider [oui=1] : le bouton « Valider » de l'échange (kep { f1: 1 }) ; attend kgt."""
    bot.vider_evenements()
    await bot.envoyer(G("echange.pret", "kep"), proto.Pb().var(1, 1 if oui(d.get("oui", "1")) else 0).fin())
    ev = await bot.attendre(lambda e: e[0] == G("echange.pret_vu", "kgt"), bot.delai("echange_s", G("echange.reponse_s", 5)))
    if ev is None:
        raise echec(C.KO, "echange_pret_sans_reponse", "« Valider » sans réponse du serveur ({op})", op=G("echange.pret_vu", "kgt"))
    await asyncio.sleep(G("echange.apres_pret_s", 1.0))


# ─── le groupe à deux, le combat à deux ────────────────────────────────────────────────────

async def g_groupe(bot, d, ctx):
    """groupe [ici=1] : le second vient sur la carte (ici=0 : il reste où il est), le premier l'invite (ime, par son nom),
    le second accepte (ijx) ; le groupe se voit chez le premier (ing / ink)."""
    if oui(d.get("ici", "1")):
        await amener_le_second(bot, ctx)
    else:
        await g_second_etat(bot, {}, ctx)
    nom = ctx.get("_second_nom")
    if not nom:
        raise echec(C.BOT, "second_sans_nom", "nom du second joueur inconnu")
    avant = len(bot.groupe)
    tache = asyncio.ensure_future(C.ordre_au_second(bot, f"accepter-groupe {G('groupe.accepter_s', 15)}", G("second_delai_s", 30)))
    await asyncio.sleep(G("groupe.avant_invitation_s", 0.5))
    await bot.envoyer(G("groupe.inviter", "ime"), proto.Pb().msg(1, proto.Pb().msg(4, proto.Pb().octets(1, nom))).fin())
    r = await tache
    if not (r or {}).get("accepte"):
        raise echec(C.KO, "groupe_refuse", "le second n'a reçu aucune invitation de groupe ({e})", e=(r or {}).get("erreur"))
    fin = time.monotonic() + G("groupe.vu_s", 5)
    while len(bot.groupe) == avant and time.monotonic() < fin:
        await asyncio.sleep(0.2)
    ctx["groupe"] = {"second": nom, "vu": len(bot.groupe) > avant, "id": (r.get("accepte") or {}).get("groupe")}
    ctx["mode"] = T("gestes_plus.mode_groupe", "groupe avec {n}", n=nom)


async def g_quitter_groupe(bot, d, ctx):
    """quitter-groupe : le second quitte le groupe formé par « groupe » (inh { f2: groupe }, PartyHandler.LeaveAsync) ;
    à deux, le groupe est dissous. Fait aussi d'office à la fin d'un cas qui a formé un groupe
    (campagne.gestes_plus.groupe.quitter_a_la_fin), pour que le second n'entre pas dans les combats des cas suivants."""
    gid = (ctx.get("groupe") or {}).get("id")
    if not gid:
        return
    await C.ordre_au_second(bot, f"geste envoyer op={G('groupe.quitter', 'inh')} f2={gid}", G("second_delai_s", 30))
    ctx["groupe"]["quitte"] = True
    await asyncio.sleep(G("groupe.apres_quitter_s", 1.0))


# 30/11 nuit : les options des gestes de placement du joueur tactique (tactique.py), passées aussi au second joueur
GESTES_PLACEMENT = ("en_ligne", "hors_ligne", "alterner", "selon_etat", "finir_glyphe", "pousser", "attirer", "element",
                    "un_element", "gestes_boss", "distance", "bon_glyphe", "glyphes",
                    # 30/11 nuit : gestes de mécanique (tactique.py), éteints sans leur option
                    "gestes_mecanique", "cible_d_abord", "jamais", "en_dernier", "pas_si_etat", "attendre_etat",
                    "sans_pousser", "element_selon_etat", "element_tour", "element_des_morts", "selon_mon_etat",
                    "loin_de", "fin_contact", "fin_hors_vue",
                    # 1/12 : 12 donjons durs (tactique.py), éteints sans leur option
                    "tueurs_indirects", "hors_portee_tueur", "tueur_d_abord", "invocations_d_abord", "proteger_ronde",
                    "sans_progres",
                    # 1/12 après-midi : bot en groupe (tactique.py, combat.py), éteints sans leur option
                    "role", "tank", "soin_allies", "soin_allies_sous", "proteger_allies", "proteger_toujours", "allonge",
                    "rapprocher", "tours_stricts", "traverser_glyphes", "gestes_groupe",
                    # nuit du 1/12 : défis tenus (tactique.py, D1b-275), éteints sans leur option
                    "tenir", "pas_tour", "mains_propres", "fin_tour", "blitzkrieg", "versatile", "un_element_tous",
                    "barbare", "pas_les_invocations", "invocations_max", "approche_apres_preparation", "frapper_invulnerables")


async def g_second_combat(bot, d, ctx):
    """second-combat [passif=1] [abandon=placement|tour] : le second (dans le groupe, sur la carte) entre dans le combat
    que le premier lance (CombatsGroupe : les membres présents entrent avec lui) et y joue (ordre « jouer-combat »).
    À mettre AVANT le geste « combat » du premier : il attend le placement.
    D1b-246 : comme à l'officiel, seul un membre qui a coché « rejoindre automatiquement les combats du groupe »
    entre d'office ; le second la coche d'abord (le message du jeu, ilf : FightAutoJoinActivationRequest).
    auto=0 : il ne la coche pas (il reste dehors, ou rejoint par l'épée)."""
    opts = " ".join(f"{k}={v}" for k, v in d.items() if k in ("passif", "abandon", "placement", "soins", "invoquer", "fin", "joueur", "priorite", "epargner")
                    + GESTES_PLACEMENT)
    if oui(d.get("auto", "1")):
        await C.ordre_au_second(bot, f"geste envoyer op={G('second_combat.cocher_auto', 'ilf')}", G("second_delai_s", 30))
    ctx["_second_combat"] = asyncio.ensure_future(
        C.ordre_au_second(bot, f"jouer-combat {G('second_combat.attente_s', 40)} {opts}".strip(), G("second_combat.attente_s", 40) + 10))
    await asyncio.sleep(G("second_combat.avant_s", 0.3))


async def resultat_du_second(bot, ctx):
    """À la fin d'un cas à deux : le résultat du combat joué par le second (s'il y en a un)."""
    t = ctx.pop("_second_combat", None)
    if t is None:
        return
    try:
        r = await asyncio.wait_for(t, G("second_combat.attente_s", 40) + 10)
    except Exception as e:
        r = {"erreur": f"{type(e).__name__}: {e}"}
    ctx["second_combat"] = r
    if (r or {}).get("combat") == "commencé":
        try:
            ctx["second_resultat"] = await C.ordre_au_second(bot, "combat-resultat 600", 620)
        except Exception as e:
            ctx["second_resultat"] = {"erreur": f"{type(e).__name__}: {e}"}


# ─── la salle d'un donjon, un défi précis ──────────────────────────────────────────────────

async def g_salle(bot, d, ctx):
    """salle [boss=<modèle>] [carte=<salle>] [jouer=non|fin] [options du combat] : entre dans la salle (la carte du cas,
    posée par .teleport), y prend le groupe qui contient le boss (sinon le plus grand) et l'attaque comme un joueur.
    C'est le geste « combat » sur le groupe de la salle (même suite : placement, défis, joueur de combat)."""
    c = entier(d, "carte")
    if c and bot.carte != c:
        await C.g_teleport(bot, {"carte": c}, ctx)
    fin = time.monotonic() + G("salle.groupe_s", 5)
    while not bot.groupes and time.monotonic() < fin:
        await asyncio.sleep(0.2)
    if not bot.groupes:
        raise echec(C.BOT, "salle_vide", "aucun groupe de monstres dans la salle (carte {c})", c=bot.carte)
    boss = entier(d, "boss", 0)
    gid = None
    if boss:
        gid = next((g for g, v in bot.groupes.items() if v.get("chef") == boss or boss in v.get("monstres", [])), None)
        if gid is None:
            raise echec(C.KO, "salle_sans_boss", "le boss {b} n'est dans aucun groupe de la salle (carte {c})", b=boss, c=bot.carte)
    dd = {k: v for k, v in d.items() if k not in ("boss", "carte")}
    dd["groupe_id"] = str(gid if gid is not None else max(bot.groupes, key=lambda g: len(bot.groupes[g]["monstres"])))
    dd.setdefault("jouer", "non")
    await C.g_combat(bot, dd, ctx)


async def choisir_un_defi(bot, voulu, essais, relancer, ctx):
    """Pendant le placement : ouvre le panneau des défis (kwr) ; si le défi voulu est proposé, le marque et le valide
    (kwv, kwj). Sinon, s'il reste une paire à proposer (donjon), valide le premier et regarde la suivante ; sinon annule
    le combat (.annuler) et en relance un (relancer()) : jusqu'à `essais` combats. Rend le nombre de combats lancés."""
    vus = []
    for n in range(1, essais + 1):
        bot.vider_evenements()
        await bot.envoyer("kwr")
        for _paire in range(G("defis.paires_max", 3)):
            ev = await bot.attendre(lambda e: e[0] == "defis", bot.delai("commande_reponse_s", 5))
            if ev is None:
                break
            offerts = ev[1]
            vus.append(offerts)
            if voulu in offerts:
                await bot.envoyer("kwv", proto.Pb().var(1, voulu).fin())
                await asyncio.sleep(0.3)
                await bot.envoyer("kwj", proto.Pb().var(1, voulu).fin())
                ctx["defi_choisi"] = {"defi": voulu, "essais": n, "vus": vus[-6:]}
                await asyncio.sleep(0.5)
                return n
            if not offerts:
                break
            # une autre paire peut suivre (donjon : deux défis) : on fixe le premier et on regarde la suivante
            await bot.envoyer("kwj", proto.Pb().var(1, offerts[0]).fin())
        if n == essais:
            break
        await bot.commande(R("commandes.annuler", ".annuler"))
        await bot.attendre(lambda e: e[0] == "jss", bot.delai("retour_carte_s", 30))
        bot.combat.remettre()
        await asyncio.sleep(G("defis.entre_deux_s", 1.0))
        await relancer()
    raise echec(C.BOT, "defi_jamais_propose", "défi {d} jamais proposé en {n} combat(s) (proposés : {v})",
                d=voulu, n=essais, v=sorted({x for p in vus for x in p}))


# ─── branchement ───────────────────────────────────────────────────────────────────────────

def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES (nom -> (fonction, clé de la valeur seule))."""
    global C
    C = campagne
    tous = {"parler": (g_parler, "pnj"), "repondre": (g_repondre, "reponse"), "fermer": (g_fermer, "s"),
            "banque": (g_banque, "carte"), "deposer": (g_deposer, "objet"), "kamas": (g_kamas, "montant"),
            "utiliser-objet": (g_utiliser_objet, "objet"), "envoyer": (g_envoyer, "op"),
            "second": (g_second, "geste"), "second-etat": (g_second_etat, "s"),
            "echange": (g_echange, "accepter"), "echange-accepter": (g_echange_accepter, "s"),
            "echange-valider": (g_echange_valider, "oui"),
            "groupe": (g_groupe, "ici"), "quitter-groupe": (g_quitter_groupe, "s"), "second-combat": (g_second_combat, "passif"),
            "salle": (g_salle, "boss"), **autres_gestes(campagne)}
    # D1a-80 : avant chaque geste de ces fichiers, les branchements (AVANT : l'écoute du serveur…)
    return {nom: (avec_avant(f), cle) for nom, (f, cle) in tous.items()}


def avec_avant(f):
    async def geste(bot, d, ctx):
        ecoute(bot)
        for a in AVANT:
            a(bot)
        return await f(bot, d, ctx)
    geste.__name__, geste.__doc__ = f.__name__, f.__doc__
    return geste


def autres_gestes(campagne):
    """D1a-78 : les gestes des autres fichiers « gestes_*.py » du dossier du bot (gestes_combat.py…), chacun avec sa
    fonction gestes(campagne) ; relus à chaque « recharger ». Un fichier qui ne se charge pas est signalé et sauté."""
    import importlib
    import sys
    from config import ICI
    out = {}
    for f in sorted(ICI.glob("gestes_*.py")):
        nom = f.stem
        if nom == __name__:
            continue
        try:
            mod = importlib.reload(sys.modules[nom]) if nom in sys.modules else importlib.import_module(nom)
            out.update(mod.gestes(campagne))
        except Exception as e:        # un fichier de gestes cassé ne doit pas arrêter le bot
            print(T("gestes_plus.autres_gestes_casse", "[gestes] {f} non branché : {e}", f=f.name, e=e))
    return out


# les gestes dont une valeur peut contenir des espaces (texte="…", geste="…") : lus par shlex
AVEC_GUILLEMETS = {"envoyer", "second", "parler"}
