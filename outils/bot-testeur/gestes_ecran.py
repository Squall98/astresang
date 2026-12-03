"""Gestes d'écran joués par le mod du jeu (étape D1a-81) : ouvrir une fenêtre, cliquer un élément par son nom (simple,
double, droit), le survoler, cocher, taper un texte, glisser un objet d'une case à une autre, fermer une fenêtre.

Pourquoi : dans le bureau séparé, le jeu ne voit ni les touches ni les clics postés (D1a-80) et la vraie souris ne sert
qu'à un jeu à la fois. Ici le bot écrit la demande au mod (patch `AstresangFix\\Astresang\\EtatFenetresActions.cs`) dans le
même dossier que les relevés d'écran (`<copie du jeu>\\UserData\\Astresang\\ecran\\<nom du bot>\\demande.json`, clé
`actions`) ; le mod fabrique les événements de pointeur d'UI Toolkit sur l'élément visé (les vrais gestionnaires de
l'interface du jeu réagissent, comme à un clic du joueur), puis répond par un relevé (`releve-<id>.json`) avec le compte
rendu de chaque geste (`actions`). Aucune souris, aucun clavier : plusieurs jeux peuvent jouer en même temps.

Gestes (clés communes pour viser un élément : fenetre, element, dans, texte, contient, avec, sans, index, cache ; voir
LISEZ-MOI « Gestes d'écran par le mod ») :
  ecran-ouvrir fenetre=<alias ou nom>              ouvre la fenêtre par ses boutons (chemin dans gestes_ecran.json « ouvrir »)
  ecran-cliquer element=… [double=1] [droit=1] [puis=<fenêtre>] [methode=pointeur|direct] [couvert=forcer|refuser]
  ecran-survoler element=… [ms=900]
  ecran-cocher element=… etat=1|0
  ecran-taper element=… saisie="…" [valider=1]
  ecran-glisser element=… vers_element=… [vers_fenetre=…] [vers_dans=…] [vers_avec=…] [vers_index=…]
  ecran-fermer fenetre=<alias ou nom>
Un geste raté (élément introuvable, fenêtre pas ouverte, mod muet) = 🤖 (limite du bot ou de la fiche), jamais ❌ :
ce sont les attendus du cas qui jugent le jeu. Le relevé d'avant et celui d'après sont gardés dans
`journaux\\<jour>\\ecran\\` (liste `ecrans` du cas).

Réglages et textes : `gestes_ecran.json` à côté (« reglages », « textes ») ; clé absente : `reglages.json`
`campagne.gestes_ecran.*` / `textes.json` `gestes_ecran.*`, puis la valeur de repli du code.
Branché par `gestes_plus.autres_gestes` (tout fichier gestes_*.py du dossier), sans toucher à campagne.py ni ecran.py.
"""
import asyncio
import json
import shutil
import sys
import time
from pathlib import Path

from config import R, T, ICI

C = None             # le module campagne, donné par gestes()
_FICHIER = ICI / "gestes_ecran.json"
_donnees = {}
CLES_CIBLE = ("fenetre", "element", "dans", "texte", "contient", "avec", "sans", "index", "cache")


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
    return R("campagne.gestes_ecran." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _chercher("textes", cle)
    if isinstance(v, str):
        try:
            return v.format(**valeurs) if valeurs else v
        except (KeyError, IndexError, ValueError):
            pass
    return T("gestes_ecran." + cle, repli, **valeurs)


def oui(v):
    return str(v).lower() in ("1", "true", "oui", "ok", "yes", "vrai")


def _ecran():
    m = sys.modules.get("ecran")
    if m is None:
        import ecran as m
    return m


# ─── viser un élément ─────────────────────────────────────────────────────────────────────

def nom_fenetre(f):
    """Un alias (« inventaire ») -> le nom de la fenêtre dans le jeu (« PlayerInventory ») ; « * » reste « * »."""
    if f in (None, "", "*"):
        return "*"
    alias = G("alias", {}) or {}
    if str(f).lower() in alias:
        return alias[str(f).lower()]
    noms = _ecran().noms_de(f)
    return noms[0] if noms else str(f)


def cible(d, prefixe="", fenetre_par_defaut="*"):
    """Les clés d'un geste (« element=btnPlus dans=… ») -> la cible du mod {"fenetre", "element", …}."""
    c = {}
    for k in CLES_CIBLE:
        v = d.get(prefixe + k)
        if v in (None, ""):
            continue
        if k == "index":
            c[k] = int(v)
        elif k == "cache":
            c[k] = oui(v)
        elif k == "fenetre":
            c[k] = nom_fenetre(v)
        else:
            c[k] = str(v)
    c.setdefault("fenetre", nom_fenetre(fenetre_par_defaut))
    return c


def chemin_ouvrir(nom, vus=None):
    """Les gestes « ouvrir » du mod pour ouvrir la fenêtre nom (et avant elle celle d'où elle s'ouvre), d'après
    gestes_ecran.json « ouvrir » : {"CharacterPresets": [{"depuis": "PlayerInventory"}, {"par": {…}}], …}."""
    vus = vus or set()
    if nom in vus:
        return []
    vus.add(nom)
    etapes = (G("ouvrir", {}) or {}).get(nom)
    if not etapes:
        return None
    out = []
    for e in etapes:
        if e.get("depuis"):
            avant = chemin_ouvrir(nom_fenetre(e["depuis"]), vus)
            if avant is None:
                return None
            out += avant
        if e.get("par"):
            par = dict(e["par"])
            par["fenetre"] = nom_fenetre(par.get("fenetre", "*"))
            out.append({"geste": "ouvrir", "fenetre": nom, "par": par, **({"ms": int(e["ms"])} if e.get("ms") else {})})
    return out


# ─── la demande au mod et sa réponse ─────────────────────────────────────────────────────

def duree_max(actions):
    """Le temps que le bot attend la réponse : marge + chaque geste (ouvrir / fermer : leur attente maximale)."""
    s = float(G("reponse_s", 8))
    for a in actions:
        if a.get("geste") in ("ouvrir", "fermer"):
            s += float(a.get("ms", G("ouvrir_ms", 5000))) / 1000
        elif a.get("geste") == "attendre":
            s += float(a.get("ms", 0)) / 1000
        else:
            s += float(G("par_geste_s", 2))
    return s


async def jouer(bot, ctx, actions, quoi, capture=False):
    """Envoie les gestes au mod, attend le relevé d'après ; garde avant et après ; un geste raté = 🤖."""
    ec = _ecran()
    if getattr(bot, "moteur", "avec-jeu") != "avec-jeu" or not getattr(bot, "client", None):
        raise C.EchecGeste(C.BOT, X("sans_jeu", "{q} : geste d'écran, avec le jeu seulement", q=quoi))
    avant = await ec.demander(bot, None) if G("releve_avant", True) else None
    d = ec.dossier(bot)
    d.mkdir(parents=True, exist_ok=True)
    ident = ec.nouvel_id()
    demande = {"id": ident, "actions": actions, "fenetres": None, "capture": bool(capture)}
    tmp = d / "demande.json.tmp"
    tmp.write_text(json.dumps(demande, ensure_ascii=False), "utf-8")
    tmp.replace(d / "demande.json")
    reponse = d / f"releve-{ident}.json"
    fin = time.monotonic() + duree_max(actions)
    apres = None
    while time.monotonic() < fin:
        if reponse.exists():
            try:
                apres = json.loads(reponse.read_text("utf-8"))
                apres["_fichier"] = str(reponse)
                break
            except (OSError, ValueError):
                pass
        await asyncio.sleep(float(G("pas_s", 0.1)))
    if apres is None:
        raise C.EchecGeste(C.BOT, X("muet", "{q} : le mod du jeu n'a pas répondu ({j})", q=quoi, j=ec.diagnostic(bot)))
    if capture and apres.get("capture"):
        await ec.attendre_fichier(Path(apres["capture"]))
    garder(bot, ctx, quoi, actions, avant, apres)
    ctx["dernier_ecran"] = apres.get("_fichier")
    comptes = apres.get("actions") or []
    for r in comptes:
        bot.log("  " + X("trace", "écran (mod) : {g} {e} : {v}{d}", g=r.get("geste"), e=r.get("element") or "",
                         v=X("bon", "bon") if r.get("ok") else X("rate", "raté"),
                         d=f" ({r['detail']})" if r.get("detail") else ""))
    rates = [r for r in comptes if not r.get("ok")]
    if rates or len(comptes) < len(actions):
        r = rates[0] if rates else {"geste": actions[len(comptes)].get("geste"), "detail": X("pas_joue", "pas joué")}
        verdict = {"ko": C.KO, "a-voir": C.VOIR}.get(str(G("verdict_rate", "bot")), C.BOT)
        raise C.EchecGeste(verdict, X("geste_rate", "{q} : {g} raté : {d}", q=quoi, g=r.get("geste"), d=r.get("detail") or "?"))
    return apres


def garder(bot, ctx, quoi, actions, avant, apres):
    """Relevés d'avant et d'après le geste dans journaux\\<jour>\\ecran\\ (preuve « avant/après »)."""
    if not G("garder_releves", True):
        return
    try:
        dossier = Path(getattr(bot, "journaux", ICI / "journaux")) / str(G("dossier_preuves", "ecran"))
        dossier.mkdir(parents=True, exist_ok=True)
        n = len(ctx.setdefault("ecrans", [])) + 1
        base = f"geste-{ctx.get('_cas_id', 'cas')}-{n}"
        garde = {"geste": quoi, "actions": actions, "compte_rendu": (apres or {}).get("actions")}
        for nom, rel in (("avant", avant), ("apres", apres)):
            src = Path((rel or {}).get("_fichier", ""))
            if rel and src.exists():
                shutil.copyfile(src, dossier / f"{base}-{nom}.json")
                garde[nom] = str(dossier / f"{base}-{nom}.json")
        cap = Path((apres or {}).get("capture") or "")
        if apres and apres.get("capture") and cap.exists():
            shutil.copyfile(cap, dossier / f"{base}.png")
            garde["capture"] = str(dossier / f"{base}.png")
        ctx["ecrans"].append(garde)
    except OSError:
        pass


def options(d, action):
    for k in ("double", "droit", "valider", "souris"):
        if k in d:
            action[k] = oui(d[k])
    for k in ("methode", "couvert"):
        if d.get(k):
            action[k] = str(d[k])
    if d.get("ms") not in (None, ""):
        action["ms"] = int(d["ms"])
    return action


def court(d):
    return " ".join(f"{k}={v}" for k, v in d.items())


# ─── les gestes ───────────────────────────────────────────────────────────────────────────

async def g_ouvrir(bot, d, ctx):
    """ecran-ouvrir fenetre=<alias ou nom> : ouvre la fenêtre par les boutons du jeu (et d'abord celle d'où elle s'ouvre)."""
    nom = nom_fenetre(d.get("fenetre"))
    actions = chemin_ouvrir(nom)
    if not actions:
        raise C.EchecGeste(C.BOT, X("ouvrir_inconnu", "ecran-ouvrir : pas de chemin pour ouvrir {f} (gestes_ecran.json « ouvrir »)", f=nom))
    if d.get("ms") not in (None, ""):
        actions[-1]["ms"] = int(d["ms"])
    for essai in range(int(G("ouvrir_essais", 3))):
        try:
            await jouer(bot, ctx, actions, "ecran-ouvrir " + nom)
            return
        except C.EchecGeste as e:
            # D1a-82 tour 2 : une fenêtre cachée par le mod (fermer-fenetres, fin d'un cas d'avant) que le jeu croit
            # encore ouverte : le 1er clic sur son bouton la « ferme » pour le jeu, le 2e la rouvre (comme un joueur
            # qui reclique). On reclique tant que le mod dit « pas ouverte après le clic ».
            if essai + 1 >= int(G("ouvrir_essais", 3)) or str(G("ouvrir_motif_reessai", "pas ouverte")) not in e.detail:
                raise
            bot.log("  " + X("ouvrir_reessai", "ecran-ouvrir {f} : pas ouverte, nouveau clic", f=nom))


async def g_cliquer(bot, d, ctx):
    """ecran-cliquer … [puis=<fenêtre qui doit s'ouvrir>] [apres_ms=<pause>]."""
    c = cible(d)
    if d.get("puis"):
        action = options(d, {"geste": "ouvrir", "fenetre": nom_fenetre(d["puis"]), "par": c})
    else:
        action = options(d, {"geste": "cliquer", **c})
    actions = [action]
    if d.get("apres_ms") not in (None, ""):
        actions.append({"geste": "attendre", "ms": int(d["apres_ms"])})
    else:
        actions.append({"geste": "attendre", "ms": int(G("apres_clic_ms", 400))})
    await jouer(bot, ctx, actions, "ecran-cliquer " + court(d))


async def g_survoler(bot, d, ctx):
    await jouer(bot, ctx, [options(d, {"geste": "survoler", **cible(d)})], "ecran-survoler " + court(d))


async def g_cocher(bot, d, ctx):
    action = options(d, {"geste": "cocher", **cible(d)})
    if "etat" in d:
        action["etat"] = oui(d["etat"])
    await jouer(bot, ctx, [action], "ecran-cocher " + court(d))


async def g_taper(bot, d, ctx):
    if "saisie" not in d:
        raise C.EchecGeste(C.BOT, X("taper_sans_texte", "ecran-taper : saisie=\"…\" manque"))
    action = options(d, {"geste": "taper", **cible(d), "texte_a_taper": str(d["saisie"])})
    actions = [action, {"geste": "attendre", "ms": int(d.get("apres_ms", G("apres_saisie_ms", 400)))}]
    await jouer(bot, ctx, actions, "ecran-taper " + court(d))


async def g_glisser(bot, d, ctx):
    de = cible(d)
    vers = cible(d, "vers_", de["fenetre"])
    if not vers.get("element"):
        raise C.EchecGeste(C.BOT, X("glisser_sans_vers", "ecran-glisser : vers_element=… manque"))
    actions = [options(d, {"geste": "glisser", **de, "vers": vers}),
               {"geste": "attendre", "ms": int(d.get("apres_ms", G("apres_glisser_ms", 600)))}]
    await jouer(bot, ctx, actions, "ecran-glisser " + court(d))


async def g_fermer(bot, d, ctx):
    """ecran-fermer fenetre=<A>[|<B>…] : chaque fenêtre ouverte est fermée par sa croix (le jeu la ferme lui-même) ;
    une fenêtre déjà fermée ne compte pas comme un échec."""
    noms = [n for n in str(d.get("fenetre", "")).replace(",", "|").split("|") if n]
    actions = [options(d, {"geste": "fermer", "fenetre": nom_fenetre(n)}) for n in noms]
    if not actions:
        raise C.EchecGeste(C.BOT, X("fermer_sans_fenetre", "ecran-fermer : fenetre=… manque"))
    try:
        await jouer(bot, ctx, actions, "ecran-fermer " + court(d))
    except C.EchecGeste as e:
        # D1a-82 tour 2 : une fenêtre à plusieurs croix (HDV : la sienne et celle de sa partie « sac ») dont la
        # première est couverte (par l'inventaire posé à côté) : un joueur clique la croix qu'il voit. Le bot essaie
        # chaque autre croix de la fenêtre, sans forcer la couverture, puis regarde si la fenêtre est fermée.
        if not G("fermer_autres_croix", True):
            raise
        ec = _ecran()
        for n in noms:
            nom = nom_fenetre(n)
            fermee = False
            for i in range(1, int(G("fermer_croix_max", 4))):
                if not ec.fenetres_ouvertes(await ec.demander(bot, [nom]), nom):
                    fermee = True
                    break
                essai = [{"geste": "cliquer", "fenetre": nom, "element": str(G("fermer_croix", "header_buttonRight")),
                          "index": i, "couvert": "refuser"},
                         {"geste": "attendre", "ms": int(G("apres_clic_ms", 400))}]
                try:
                    await jouer(bot, ctx, essai, f"ecran-fermer {nom} (croix n° {i + 1})")
                except C.EchecGeste:
                    continue
            if not fermee and ec.fenetres_ouvertes(await ec.demander(bot, [nom]), nom):
                if len(noms) > 1 and nom not in G("cachables_par_le_mod", ["contextMenuRoot", "popup", "FightResult", "LevelUp",
                                                                          "Bank", "GuildChest", "Craft", "SmithMagic", "drjf"]):
                    # cachée par le mod, le jeu la croit ouverte et ne la remontre plus (vu le 22/11 : sac perdu
                    # jusqu'à la relance du jeu) : on la laisse ouverte, le cas suivant la fermera par sa croix
                    bot.log("  " + X("fermer_laissee", "ecran-fermer : {f} laissée ouverte (croix couverte)", f=nom))
                    continue
                if len(noms) > 1 and G("fermer_rangement_par_le_mod", True):
                    # D1a-82 tour 2 : plusieurs fenêtres à fermer = rangement de fin de cas ; une croix couverte
                    # (PanelSetting…) ne juge pas le cas : le mod ferme cette fenêtre lui-même
                    await ec.demander(bot, None, fermer=[nom])
                    bot.log("  " + X("fermer_par_le_mod", "ecran-fermer : {f} fermée par le mod (croix couverte)", f=nom))
                    continue
                raise e
        bot.log("  " + X("fermer_autre_croix", "ecran-fermer : fermée par une autre croix (la première était couverte)"))


def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES (appelé par gestes_plus.autres_gestes)."""
    global C
    C = campagne
    relire()
    noms = {"ecran-ouvrir": (g_ouvrir, "fenetre"), "ecran-cliquer": (g_cliquer, "element"),
            "ecran-survoler": (g_survoler, "element"), "ecran-cocher": (g_cocher, "element"),
            "ecran-taper": (g_taper, "element"), "ecran-glisser": (g_glisser, "element"),
            "ecran-fermer": (g_fermer, "fenetre")}
    try:
        sys.modules["gestes_plus"].AVEC_GUILLEMETS.update(noms)   # saisie="Runes Vi", avec="Essai A"
    except (KeyError, AttributeError):
        pass
    return noms
