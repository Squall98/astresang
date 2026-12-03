"""Les personnages et les comportements du bot (D1a-57) : qui joue le cas (`etant_donne.personnage`) et comment
(`etant_donne.joueur`). Mode d'emploi : LISEZ-MOI.md, § « Personnages ». Réglages : `personae` de reglages.json.

`etant_donne.personnage` :
    "admin"                    le compte d'essai gonflé (rôle 5 dans la copie), son premier personnage (comme avant)
    "admin:sram" ou "admin:sram:200"
                               un personnage de cette classe sur le compte d'essai, créé par le bot (comme le jeu :
                               message kvz) s'il manque, mis au niveau donné (.niveau, copie) : pour jouer les sorts d'une classe
    "neuf" ou "neuf:iop"       un personnage NEUF sans triche : compte sans droit (rôle `personae.neuf.role`), créé
                               par le bot à la première demande de la séance (« recreer »: true dans la forme objet : un
                               nouveau à chaque cas), au départ du jeu (réglage du serveur depart.carte), niveau 1
    {"type": "neuf", "classe": 8, "sexe": 1, "recreer": true}   la même chose en objet

`etant_donne.joueur` :
    "normal" (défaut) ou "presse" : le joueur pressé enchaîne ses gestes sans attendre que le serveur ait confirmé
    (marche, clic, porte) ; les attendus se jugent après `personae.presse.attente_finale_s`.

Changer de personnage demande une reconnexion : seulement en mode sans jeu (le vrai jeu choisit lui-même son
personnage). Avec le jeu, un cas d'un autre personnage que celui du bot est 🤖 « autre personnage », jamais KO.
"""
import asyncio
import random
import re
import sqlite3
import string
import time

from config import R, T

CLASSES_REPLI = {"feca": 1, "osamodas": 2, "enutrof": 3, "sram": 4, "xelor": 5, "ecaflip": 6, "eniripsa": 7,
                 "iop": 8, "cra": 9, "sadida": 10, "sacrieur": 11, "pandawa": 12, "roublard": 13, "zobal": 14,
                 "steamer": 15, "eliotrope": 16, "huppermage": 17, "ouginak": 18, "forgelance": 20}


class ErreurPersona(Exception):
    """Le personnage demandé ne peut pas être mis en place : (verdict, détail)."""

    def __init__(self, verdict, detail):
        super().__init__(detail)
        self.verdict, self.detail = verdict, detail


def sans_accent(s):
    import unicodedata
    return "".join(c for c in unicodedata.normalize("NFD", str(s)) if unicodedata.category(c) != "Mn").lower()


def classe_de(v):
    if v is None or v == "":
        return None
    if isinstance(v, int) or str(v).isdigit():
        return int(v)
    classes = R("personae.classes", CLASSES_REPLI) or CLASSES_REPLI
    c = classes.get(sans_accent(v))
    if c is None:
        raise ErreurPersona("bot", T("personae.classe_inconnue", "classe « {c} » inconnue (personae.classes)", c=v))
    return int(c)


def lire(valeur):
    """etant_donne.personnage -> {"type", "classe", "niveau", "sexe", "recreer"}."""
    if valeur is None or valeur == "" or valeur == "admin":
        return {"type": "admin", "classe": None, "niveau": R("personae.admin.niveau"), "sexe": 0, "recreer": False}
    if isinstance(valeur, dict):
        d = {"type": str(valeur.get("type", "admin")).lower(), "classe": classe_de(valeur.get("classe")),
             "niveau": valeur.get("niveau"), "sexe": int(valeur.get("sexe", 0)), "recreer": bool(valeur.get("recreer"))}
    else:
        morceaux = [m.strip() for m in str(valeur).split(":")]
        d = {"type": morceaux[0].lower(), "classe": None, "niveau": None, "sexe": 0, "recreer": False}
        for m in morceaux[1:]:
            if not m:
                continue
            if m.isdigit():
                d["niveau"] = int(m)
            elif sans_accent(m) in ("recreer", "nouveau"):
                d["recreer"] = True
            else:
                d["classe"] = classe_de(m)
    if d["type"] not in ("admin", "neuf"):
        raise ErreurPersona("bot", T("campagne.perso_pas_gere", "personnage « {p} » pas encore géré par le bot", p=valeur))
    d["niveau_donne"] = d["niveau"] is not None     # D1b-235 : un niveau écrit dans la fiche prime sur le niveau Oméga du compte créé
    if d["type"] == "admin" and d["niveau"] is None:
        # le personnage gonflé : au niveau personae.admin.niveau (d'une classe : niveau_classe), capital en vitalité
        d["niveau"] = R("personae.admin.niveau_classe", 200) if d["classe"] is not None else R("personae.admin.niveau")
    return d


def cle_de(p):
    return (p["type"], p["classe"])


def nom_lisible(p):
    noms = {v: k for k, v in (R("personae.classes", CLASSES_REPLI) or CLASSES_REPLI).items()}
    return p["type"] + (f":{noms.get(p['classe'], p['classe'])}" if p["classe"] else "")


# ─── la copie des bases (jamais les vraies : bot.py refuse de tourner dessus) ─────────────

def _auth(bot):
    return sqlite3.connect(bot.atelier / "bases" / "auth.db", timeout=10)


def _world(bot, lecture=True):
    f = bot.atelier / "bases" / "world.db"
    if lecture:
        return sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=10)
    return sqlite3.connect(f, timeout=10)


def preparer_compte(bot, nom, role, exact):
    """Le compte `nom` de la copie : créé d'après le compte d'essai s'il manque (sans personnage), rôle posé
    (exact = ce rôle-là, sinon au moins celui-là), étiquette « compte de test », jeton de lancement neuf."""
    import secrets
    jeton = secrets.token_hex(32)
    with _auth(bot) as c:
        r = c.execute("select Id from Accounts where Nickname=?", (nom,)).fetchone()
        if not r:
            cols = [l[1] for l in c.execute("pragma table_info(Accounts)")]
            modele = c.execute("select * from Accounts where Nickname=?", (R("compte.modele_a_recopier", "Testeur"),)).fetchone()
            if not modele:
                raise ErreurPersona("bot", T("personae.sans_modele", "compte modèle absent de la copie"))
            ligne = dict(zip(cols, modele))
            nouvel = c.execute("select max(Id) + 1 from Accounts").fetchone()[0]
            ligne.update({"Id": nouvel, "Login": nom.lower(), "Nickname": nom, "GameToken": None, "LauncherToken": None})
            for k in ("Email", "EmailCanonique", "EmailRessemblance", "PseudoCanon"):
                if k in ligne and ligne[k]:
                    ligne[k] = f"{nom.lower()}.{ligne[k]}" if k != "PseudoCanon" else nom.lower()
            c.execute(f"insert into Accounts ({','.join(cols)}) values ({','.join('?' * len(cols))})", [ligne[k] for k in cols])
            r = (nouvel,)
            bot.log(T("personae.compte_cree", "Compte {c} créé dans la copie (sans personnage).", c=nom))
        if exact:
            c.execute("update Accounts set Role=?, LauncherToken=? where Id=?", (role, jeton, r[0]))
        else:
            c.execute("update Accounts set Role=max(Role, ?), LauncherToken=? where Id=?", (role, jeton, r[0]))
        if "CompteTest" in [l[1] for l in c.execute("pragma table_info(Accounts)")]:
            c.execute("update Accounts set CompteTest=? where Id=?", (0 if bot.args.vrai_joueur else 1, r[0]))
    return r[0], jeton


def persos_du_compte(bot, compte_id):
    with _world(bot) as w:
        return w.execute("select Id, Name, Breed, Level from Characters where AccountId=? order by Id", (compte_id,)).fetchall()


def ranger_les_anciens(bot, compte_id, garder):
    """Sous la limite de personnages du compte (personnages.max_par_compte, 8) : les plus vieux personnages neufs
    du compte sont rangés sur le compte `personae.neuf.compte_garage` (la ligne reste, rien n'est effacé)."""
    persos = persos_du_compte(bot, compte_id)
    trop = len(persos) - int(R("personae.neuf.max_gardes", 6))
    if trop <= 0:
        return
    garage = int(R("personae.neuf.compte_garage", 0))
    with _world(bot, lecture=False) as w:
        for (pid, nom, _, _) in persos[:trop]:
            if pid in garder:
                continue
            w.execute("update Characters set AccountId=? where Id=?", (garage, pid))
            bot.log(T("personae.range", "Personnage neuf {n} ({i}) rangé sur le compte {g} (copie).", n=nom, i=pid, g=garage))


def nom_neuf(prefixe):
    """Un nom que le serveur accepte (NamingRules du jeu : ^[A-Z][a-z]+(-[a-zA-Z][a-z]*){0,2}$)."""
    lettres = "".join(random.choice(string.ascii_lowercase) for _ in range(int(R("personae.neuf.lettres_au_hasard", 6))))
    return f"{prefixe}-{lettres}"


def nom_de_classe(prefixe, classe):
    noms = {v: k for k, v in (R("personae.classes", CLASSES_REPLI) or CLASSES_REPLI).items()}
    return f"{prefixe}-{re.sub('[^a-z]', '', sans_accent(noms.get(classe, 'x')))}"


# ─── mettre le bon personnage en jeu ──────────────────────────────────────────────────────

async def assurer(bot, valeur, seance):
    """Met en jeu le personnage demandé par le cas. Ne fait rien si c'est déjà lui."""
    p = lire(valeur)
    hors_jeu = not bot.en_jeu.is_set() and not bot.combat.actif and getattr(bot, "client_sans_ecran", None)
    if bot_persona(bot) == cle_de(p) and not p["recreer"] and not hors_jeu:
        await mettre_niveau(bot, p)
        return p
    avec_jeu = getattr(bot, "moteur", "avec-jeu") != "sans-jeu" or not getattr(bot, "client_sans_ecran", None)
    if avec_jeu and not (R("personae.avec_jeu.relancer", True) and getattr(bot, "dofus", None) is not None):
        # le jeu n'a pas été lancé par le bot (--sans-jeu : lancé à la main) : il ne peut pas le relancer
        raise ErreurPersona("bot", T("personae.avec_jeu",
                                     "personnage « {p} » : le bot joue « {a} » ; changer de personnage demande une reconnexion (mode sans jeu)",
                                     p=nom_lisible(p), a=nom_lisible(lire_cle(bot_persona(bot)))))
    if p["type"] == "admin":
        # D1a-82 tour 2 : le compte de CE bot (--compte), pas toujours « Testeur » : un bot lancé avec --compte Testeur3
        # se connectait sur Testeur et coupait le bot principal du même serveur
        compte = getattr(getattr(bot, "args", None), "compte", None) or R("compte.nom", "Testeur")
        role, exact = int(R("compte.role", 5)), False
    else:
        compte, role, exact = R("personae.neuf.compte", "Novice"), int(R("personae.neuf.role", 1)), True
    compte_id, jeton = preparer_compte(bot, compte, role, exact)
    creer, choix = None, None
    if p["type"] == "admin" and p["classe"] is None:
        choix = getattr(bot, "perso_depart", bot.perso_choisi)
    elif p["type"] == "admin":
        deja = [x for x in persos_du_compte(bot, compte_id) if x[2] == p["classe"]]
        if deja:
            choix = deja[0][0]
        else:
            prefixe = R("personae.admin.prefixe_nom", "Essai")
            if compte != R("compte.nom", "Testeur"):
                # D1a-89 : plusieurs bots sur le même serveur : le nom d'un personnage est unique pour tous les comptes
                prefixe = re.sub("[^a-z]", "", sans_accent(compte).translate(str.maketrans("0123456789", "abcdefghij"))).capitalize() or prefixe   # D1b-233 : Testeur3 et Testeur4 ne donnent plus le meme nom
            creer = {"nom": nom_de_classe(prefixe, p["classe"]), "classe": p["classe"], "sexe": p["sexe"]}
    else:
        neufs = seance.setdefault("neufs", {})
        if p["classe"] in neufs and not p["recreer"]:
            choix = neufs[p["classe"]]
        else:
            classe = p["classe"] or int(R("personae.neuf.classe", 8))
            ranger_les_anciens(bot, compte_id, set(neufs.values()))
            creer = {"nom": nom_neuf(R("personae.neuf.prefixe_nom", "Novice")), "classe": classe, "sexe": p["sexe"]}
    if avec_jeu:
        # D1a-76 : avec le jeu, changer de personnage = quitter et relancer le jeu (relance_avec_le_jeu)
        await relance_avec_le_jeu(bot, p, seance, compte, role, exact, choix, creer)
        return p
    bot.jeton, bot.compte_id = jeton, compte_id
    bot.compte_nom = compte
    if choix:
        bot.perso_choisi = choix
    bot.log(T("personae.changement", "Personnage : {p} (compte {c}{x}).", p=nom_lisible(p), c=compte,
              x=f", création de {creer['nom']}" if creer else f", personnage {choix}"))
    await bot.client_sans_ecran.reconnecter(creer=creer)
    for _ in range(2):
        if not (bot.client_sans_ecran.reprise or (await attendre_en_jeu(bot) and bot.client_sans_ecran.reprise)):
            break
        await solder_la_reprise(bot)
        creer = creer if (creer and not bot.client_sans_ecran.creation_envoyee) else None
        if creer is None and choix is None:
            choix = bot.perso_choisi       # créé pendant la reprise : on le prend
        bot.perso_choisi = choix or bot.perso_choisi
        await bot.client_sans_ecran.reconnecter(creer=creer)
    if not await attendre_en_jeu(bot) or not bot.en_jeu.is_set():
        raise ErreurPersona("bot", T("personae.pas_en_jeu", "personnage « {p} » : pas en jeu après la reconnexion{m}",
                                     p=nom_lisible(p), m=f" ({bot.client_sans_ecran.creation_ratee})" if bot.client_sans_ecran.creation_ratee else ""))
    if creer and p["type"] == "neuf":
        seance.setdefault("neufs", {})[p["classe"]] = bot.perso_choisi
    bot.persona = cle_de(p)
    nommer_le_personnage(bot)
    await mettre_niveau(bot, p)
    return p


def nommer_le_personnage(bot):
    """1/12 : sans jeu, un personnage repris (déjà créé, ex. après un redémarrage des bots) gardait l'ancien
    bot.perso_nom : « etat » rendait l'ancien nom et l'invitation de groupe (ime, par le nom) partait vers un personnage
    hors ligne (« aucune invitation reçue »). Le nom est relu dans la copie pour le personnage en jeu."""
    perso = getattr(bot, "perso", None) or getattr(bot, "perso_choisi", None)
    if not perso:
        return
    try:
        w = _world(bot)
        try:
            r = w.execute("select Name from Characters where Id=?", (perso,)).fetchone()
        finally:
            w.close()
    except Exception:
        return
    if r and r[0]:
        bot.perso_nom = r[0]


def poser_derniere_connexion(bot, perso):
    """Le jeu reprend seul le dernier personnage joué du compte (le plus récent LastConnection de la liste kvi) : dans la
    copie, on date celui-là de maintenant (format du serveur, ConnectionProtocol.ConnectionDateFormat)."""
    import datetime as dt
    maintenant = dt.datetime.now().astimezone()
    texte = maintenant.strftime("%Y-%m-%dT%H:%M:%S.") + f"{maintenant.microsecond // 1000:03d}" + maintenant.strftime("%z")
    texte = texte[:-2] + ":" + texte[-2:]
    with _world(bot, lecture=False) as w:
        w.execute("update Characters set LastConnection=? where Id=?", (texte, perso))


async def relance_avec_le_jeu(bot, p, seance, compte, role, exact, choix, creer):
    """D1a-76 : changer de personnage avec le vrai jeu, comme un joueur : le jeu est fermé (fin du lancement dite au
    serveur), le personnage voulu devient le dernier joué du compte, puis le jeu est relancé et le choisit seul.
    Un personnage à créer l'est d'abord comme le ferait l'écran de création du jeu, par une courte session sans jeu
    (sans_client : kvz), le jeu étant fermé : un clic de création est impossible au bot."""
    import sans_client
    await bot.fermer_le_jeu()
    compte_id, jeton = preparer_compte(bot, compte, role, exact)
    bot.jeton, bot.compte_id, bot.compte_nom = jeton, compte_id, compte
    if creer:
        sc = sans_client.ClientSansEcran(bot)
        bot.client_sans_ecran = sc
        ok = False
        try:
            await sc.reconnecter(creer=creer)
            ok = await attendre_en_jeu(bot) and bot.en_jeu.is_set()
            ratee = sc.creation_ratee
        finally:
            sc.fermer()
            bot.client_sans_ecran = None
            bot.amont = None
            bot.en_jeu.clear()
        if not ok:
            raise ErreurPersona("bot", T("personae.creation_avec_jeu_ratee", "personnage « {p} » : création ratée avant de relancer le jeu{m}",
                                         p=nom_lisible(p), m=f" ({ratee})" if ratee else ""))
        choix = bot.perso_choisi
        await asyncio.sleep(float(R("personae.avec_jeu.apres_creation_s", 2)))
        compte_id, jeton = preparer_compte(bot, compte, role, exact)
        if p["type"] == "neuf":
            seance.setdefault("neufs", {})[p["classe"]] = choix
    poser_derniere_connexion(bot, choix)
    bot.perso_choisi = choix
    bot.log(T("personae.relance", "Personnage : {p} (compte {c}, personnage {i}) : relance du jeu.", p=nom_lisible(p), c=compte, i=choix))
    bot.kvi_seul = choix if R("personae.avec_jeu.liste_reduite", True) else None
    try:
        en_jeu = await bot.relancer_le_jeu(jeton)
    except SystemExit as e:
        raise ErreurPersona("bot", T("personae.relance_refusee", "personnage « {p} » : relance du jeu refusée ({e})", p=nom_lisible(p), e=e))
    finally:
        bot.kvi_seul = None
    if not en_jeu:
        raise ErreurPersona("bot", T("personae.relance_pas_en_jeu", "personnage « {p} » : pas en jeu après la relance du jeu", p=nom_lisible(p)))
    if bot.perso != choix:
        raise ErreurPersona("bot", T("personae.relance_autre", "personnage « {p} » : le jeu a repris le personnage {a} au lieu de {v}",
                                     p=nom_lisible(p), a=bot.perso, v=choix))
    bot.persona = cle_de(p)
    with _world(bot) as w:
        r = w.execute("select Name from Characters where Id=?", (choix,)).fetchone()
    bot.perso_nom = r[0] if r else str(choix)
    await mettre_niveau(bot, p)


async def attendre_en_jeu(bot):
    """En jeu (carte reçue), ou de retour dans un combat repris (kvd/kwb, puis le combat : pas de carte jss)."""
    fin = time.monotonic() + bot.delai("reconnexion_s", R("personae.reconnexion_s", 30))
    client = getattr(bot, "client_sans_ecran", None)
    while time.monotonic() < fin:
        if bot.en_jeu.is_set() or (client and client.reprise and bot.combat.actif):
            await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))
            return True
        await asyncio.sleep(0.1)
    return False


async def solder_la_reprise(bot):
    """Le serveur a remis le compte dans un combat resté ouvert (un personnage parti en plein combat) au lieu du
    personnage voulu : le bot le finit (commandes.gagner pour un compte du staff, sinon abandon kme), puis se reconnecte."""
    client = bot.client_sans_ecran
    fin = time.monotonic() + bot.delai("reprise_combat_s", R("personae.reprise_combat_s", 10))
    while not bot.combat.actif and time.monotonic() < fin:
        await asyncio.sleep(0.2)
    bot.log(T("personae.reprise_soldee", "Un combat resté ouvert a repris à la connexion : le bot le termine avant de changer de personnage."))
    if getattr(bot, "compte_nom", "") == R("personae.neuf.compte", "Novice"):
        await bot.envoyer("kme")
    else:
        await bot.commande(R("commandes.gagner", ".gagner"))
    fin = time.monotonic() + bot.delai("sortie_combat_s", 10)
    while bot.combat.actif and time.monotonic() < fin:
        await asyncio.sleep(0.2)
    client.reprise = False


def bot_persona(bot):
    return getattr(bot, "persona", ("admin", None))


def lire_cle(cle):
    return {"type": cle[0], "classe": cle[1]}


async def mettre_niveau(bot, p):
    """admin d'une classe : au niveau voulu (.niveau dans la copie : ses sorts suivent). Jamais pour un neuf."""
    if p["type"] == "admin" and p.get("classe") is None and compte_cree(bot) and R("personae.creer.niveau", 1889)             and not p.get("niveau_donne"):
        # D1a-82 tour 3 (lot 3) : le personnage d'un compte --creer (second bot, bot à côté du principal) n'était pas
        # « gonflé » (2 097 PV, mort au 1er tour contre les boss) : niveau Oméga (la vie suit le niveau) + tenue de boss,
        # comme l'a prouvé le 3e tour du lot 1 (~12 400 PV)
        p = {**p, "niveau": R("personae.creer.niveau", 1889)}
        await mettre_niveau_simple(bot, p)
        await tenue_du_compte_cree(bot)
        return
    if p["type"] != "admin" or not p.get("niveau"):
        return
    await mettre_niveau_simple(bot, p)


def compte_cree(bot):
    """Vrai pour un bot lancé sur un compte créé par --creer (pas le compte d'essai « Testeur »)."""
    a = getattr(bot, "args", None)
    return bool(a and getattr(a, "creer", False) and getattr(a, "compte", None) not in (None, R("compte.nom", "Testeur")))


async def tenue_du_compte_cree(bot):
    """Une fois par session du bot : la tenue `personae.creer.tenue` (gestes_objets : equiper tenue=…), puis .soigner."""
    tenue = R("personae.creer.tenue", "boss200")
    if not tenue or getattr(bot, "_tenue_creer", None) == bot.perso_choisi:
        return
    bot._tenue_creer = bot.perso_choisi
    try:
        import campagne
        g = campagne.GESTES.get("equiper")
        if g:
            await g[0](bot, {"tenue": tenue}, {"objets": [], "messages": [], "avertissements": [], "_cas_id": "tenue"})
        await bot.commande(R("commandes.soigner", ".soigner"))
        await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))
        bot.log(T("personae.tenue_creer", "Compte créé : tenue {t} portée, personnage soigné.", t=tenue))
    except Exception as e:      # jamais bloquant
        bot.log(T("personae.tenue_creer_ratee", "Compte créé : tenue {t} pas portée ({e}).", t=tenue, e=f"{type(e).__name__}: {e}"))


async def mettre_niveau_simple(bot, p):
    with _world(bot) as w:
        r = w.execute("select Level from Characters where Id=?", (bot.perso_choisi,)).fetchone()
    if r and r[0] == int(p["niveau"]):
        return
    if r and r[0] > int(p["niveau"]) and not R("personae.admin.redescendre", True):
        return      # D1a-79 : redescendre (défaut) : un cas admin:iop:150 après un cas admin:iop (200) joue bien au niveau 150
    bot.vider_evenements()
    await bot.commande(R("commandes.niveau", ".level {niveau}").format(niveau=p["niveau"]))
    motif = R("motifs.points_disponibles", r"Points disponibles : (\d+)/(\d+)")
    ev = await bot.attendre(lambda e: e[0] == "texte" and re.search(motif, e[1]), bot.delai("commande_reponse_s", 5))
    await asyncio.sleep(1)
    m = re.search(motif, ev[1]) if ev else None
    if m and R("personae.admin.capital_en_vitalite", True):
        # comme un joueur dans sa fiche : tout le capital en vitalité (krc { f4: points }, StatsHandler)
        import proto
        await bot.envoyer("krc", proto.Pb().var(4, int(m.group(2))).fin())
        await asyncio.sleep(1)
    bot.log(T("personae.niveau", "Personnage {p} mis au niveau {n} (copie){v}.", p=bot.perso_choisi, n=p["niveau"],
              v=f", {m.group(2)} points en vitalité" if m else ""))
    await fermer_montee_de_niveau(bot)


async def fermer_montee_de_niveau(bot):
    """D1a-79 : avec le jeu, la fenêtre « NIVEAU n » qu'ouvre .level reste devant l'écran : elle cache le chat (OCR) et
    retient la fenêtre de fin de combat (vu : FightResult jamais ouverte tant qu'elle est là). Le mod la cache
    (demande « fermer » d'EtatFenetres) ; mod d'avant D1a-79 ou sans jeu : rien."""
    if getattr(bot, "moteur", "avec-jeu") != "avec-jeu" or not R("personae.fermer_montee_niveau", True):
        return
    try:
        import ecran
        await asyncio.sleep(R("personae.fermer_montee_niveau_apres_s", 1.5))
        noms = R("ecran.fermer_avant_ocr", ["LevelUp"]) or []
        releve = await ecran.demander(bot, None)
        ouvertes = [f.get("nom") for f in ecran.fenetres_ouvertes(releve, "*")] if releve else []
        a_fermer = [n for n in noms if n in ouvertes]
        if a_fermer and await ecran.demander(bot, None, fermer=a_fermer) is not None:
            bot.log(T("personae.montee_fermee", "Fenêtre(s) {f} fermée(s) après le changement de niveau.", f=", ".join(a_fermer)))
    except Exception as e:      # jamais bloquant : la préparation continue
        bot.log(T("personae.montee_pas_fermee", "Montée de niveau pas fermée : {e}", e=f"{type(e).__name__}: {e}"))


# ─── le joueur pressé ─────────────────────────────────────────────────────────────────────

def comportement(cas):
    return str((cas.get("etant_donne") or {}).get("joueur") or "normal").lower()
