"""Gestes du launcher, des comptes et du jeu relancé (étape D1a-82, 3e tour du lot 3, mission « bot », 22/11/2026).

    compte-mdp [nom=<pseudo>] [verifie=1] [perso=moi|non] [ancien_chemin=auto|non]
    lanceur route=<chemin> [compte=<pseudo>] [methode=POST] [fois=<n>] [garder=jeton,defi,hash] [code_auto=1]
            [pause_s=<s>] [<champ>=<valeur> …]
    relancer-jeu [connexion_auto=0|1|2] [rester_s=<s>] [hash=<variable d'un compte>] [compte=<pseudo>]
    entrer-en-jeu [par=clic|relance]
    creer-personnage [classe=<n°|nom>] [nom=<nom>] [sexe=0] [attendu=ok|refus|tout] [revenir=1]
    attendu {"type": "http", "route": "<morceau du chemin>", "code": 200, "contient": "<texte>"}

- `compte-mdp` : un compte de test À MOT DE PASSE dans la COPIE, par la vraie route de création du serveur
  (POST /api/crear-cuenta, ancien lien du launcher : le réglage `comptes.launcher_ancien_chemin` est allumé par
  `.reglage` si `ancien_chemin=auto`). Le mot de passe est tiré au hasard par le bot et ne vit que dans sa mémoire :
  jamais écrit, jamais au journal (masqué « *** » partout). `verifie=1` : email vérifié et compte actif dans la copie
  (ce que ferait le lien de l'email). `perso=moi` : le compte reçoit une copie du personnage du bot (pour entrer en jeu).
- `lanceur` : une requête HTTP au serveur de la copie, sur le port du launcher (HAAPI) : `/api/lanceur/<route>`
  (route qui commence par « / » : telle quelle). Corps JSON : les autres clés du geste ; valeurs `{login}`, `{mdp}`,
  `{jeton}`, `{appareil}`, `{defi}`, `{hash}` (celles du compte), `{faux}` (un mot de passe faux). `appareil`, `idioma`
  et `jeton` (s'il est connu) sont ajoutés d'office. La réponse (code HTTP, corps) va dans les messages du cas
  (« http <route> <code> <corps> ») et dans ctx["http"] (attendu `http`). `garder=` garde des champs de la réponse
  dans le compte. Une connexion qui demande un code (`defi`) : le code est lu dans l'email de la boîte de test de la
  COPIE (auth.db EmailsEnvoyes) et donné par `connexion/code` (code_auto=1).
  Les routes du site (`/site/v1/…`) et du panel (`/admin/v1/…`) sont derrière la clé de service du serveur : le bot
  ne la lit jamais lui-même. Depuis le tour 8 de D1a-82 (DV.136, copies d'essai seulement), il les joue s'il l'a
  reçue en variable d'environnement : bot lancé par
  `la variable d\'environnement ASTRESANG_CLE_SERVICE -- python bot.py …` (réglage `cle.variable`). La requête
  part alors sur le port de l'API d'administration de la copie (HAAPI + 1) avec l'en-tête `X-Astresang-Cle`, plus
  `X-Astresang-Session` (site) ou `X-Astresang-Staff` (panel) si le compte a gardé une session (`garder=jeton:site`,
  `garder=jeton:staff`). La clé n'est jamais écrite ni journalisée ; sans elle : 🤖 comme avant.
  Autres options : `pkce=1` (vérificateur et défi comme le launcher : `{pkce}`, `{verificateur}`),
  `extraire=retour:code:code_site` (un paramètre de l'adresse rendue), `{Compte.cle}` (valeur d'un autre compte),
  `{moi}` (nom du personnage joué), `{email}`, `corps.<champ>=` (un champ du corps qui porte le nom d'une option : `corps.code=`).
- `compte-mdp par=site` : rien n'est créé, le compte naîtra par `/site/v1/inscription` ; `role=<n>` : rôle posé dans
  la copie (compte du staff de test). `lien-email compte=<pseudo> [motif=…] [garder=lien]` : le jeton du dernier
  email du compte (boîte de test de la copie), par exemple le lien de vérification.
- `relancer-jeu` (avec le jeu) : ferme le jeu et le relance avec une session neuve ; le relais Zaap répond
  `connexion_auto` au jeu (0 = il reste sur l'écran de choix du serveur, comme un joueur) ; `rester_s` : attente
  sur cet écran. `hash=` : le jeu s'ouvre avec ce ticket du launcher (`lanceur route=ticket garder=hash`).
  `entrer-en-jeu` : depuis le choix du serveur, clic sur le serveur par le mod (réglage `serveur_clic`), sinon relance
  normale (noté dans les messages : « entrée par relance »).
- `creer-personnage` (sans jeu) : le jeu envoie la création (kvz) sur le compte du bot ; refus ou création notés dans
  les messages ; `revenir=1` : le bot revient ensuite sur son personnage d'avant.

Branché par `autres_gestes` de gestes_plus.py. Réglages et textes : `gestes_lanceur.json` à côté (repli :
`reglages.json` `campagne.gestes_lanceur.*`, `textes.json` `gestes_lanceur.*`, puis le code).
"""
import asyncio
import base64
import hashlib
import json
import os
import re
import secrets
import sqlite3
import time
import urllib.error
import urllib.parse
import urllib.request

from config import R, T, ICI

C = None
_FICHIER = ICI / "gestes_lanceur.json"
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
    return R("campagne.gestes_lanceur." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _chercher("textes", cle)
    if not isinstance(v, str):
        return T("gestes_lanceur." + cle, repli, **valeurs)
    try:
        return v.format(**valeurs) if valeurs else v
    except (KeyError, IndexError, ValueError):
        return v


def echec(verdict, cle, repli, **valeurs):
    return C.EchecGeste(verdict, X(cle, repli, **valeurs))


def _comptes(bot):
    """Les comptes à mot de passe de ce bot (mémoire seulement : rien n'est écrit)."""
    if not hasattr(bot, "_comptes_mdp"):
        bot._comptes_mdp = {}
    return bot._comptes_mdp


def _cle_service():
    """La clé de service, reçue en variable d'environnement (la variable d\'environnement <variable>), ou None.
    Jamais écrite, jamais au journal : elle ne sert qu'à l'en-tête de la requête."""
    v = os.environ.get(str(G("cle.variable", "ASTRESANG_CLE_SERVICE")), "").strip()
    return v or None


def _masquer(bot, texte):
    cle = _cle_service()
    if cle:
        texte = texte.replace(cle, "***")
    for c in _comptes(bot).values():
        for k in ("mdp", "faux"):
            if c.get(k):
                texte = texte.replace(c[k], "***")
        # jetons de session (site, panel), vérificateur PKCE, codes : remplacés par leur nom
        for k in G("cle.masquer", ["site", "staff", "verificateur", "code_site", "lien"]):
            if c.get(k):
                texte = texte.replace(str(c[k]), f"<{k}>")
    return texte


def _sur_une_copie(f):
    chemin = str(f.resolve()).lower()
    vraies = str(R("chemins.vraies_bases", str(ICI.parents[1] / "bases"))).lower()
    if chemin.startswith(vraies.rstrip("\\") + "\\"):
        return False
    return any(m.lower() in chemin for m in G("ateliers", ["\\ateliers\\"]))


def _base(bot, nom, lecture=True):
    f = bot.atelier / "bases" / f"{nom}.db"
    if not _sur_une_copie(f):
        raise echec(C.BOT, "pas_une_copie", "refus : {f} n'est pas une copie d'atelier", f=f)
    if lecture:
        return sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=10)
    return sqlite3.connect(f, timeout=10)


def _http(bot, methode, url, corps, delai, en_tetes=None):
    """(code, texte) ; une erreur HTTP est une réponse du serveur, pas une panne. `en_tetes` (clé de service, session) :
    jamais journalisés."""
    data = json.dumps(corps).encode() if corps is not None and methode != "GET" else None
    h = {"Content-Type": "application/json"}
    h.update(en_tetes or {})
    req = urllib.request.Request(url, data=data, method=methode, headers=h)
    try:
        with urllib.request.urlopen(req, timeout=delai) as r:
            return r.status, r.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode("utf-8", "replace")


async def _commande(bot, texte, motif=None):
    bot.vider_evenements()
    await bot.commande(texte)
    ev = await bot.attendre(lambda e: e[0] == "texte" and (motif is None or re.search(motif, e[1])),
                            bot.delai("commande_reponse_s", 5))
    return ev[1] if ev else ""


# ─── compte-mdp ─────────────────────────────────────────────────────────────────────

async def g_compte_mdp(bot, d, ctx):
    nom = str(d.get("nom", G("compte.nom", "Lanceur")))
    comptes = _comptes(bot)
    if nom in comptes and str(d.get("neuf", "0")) != "1":
        ctx["messages"].append(X("compte_deja", "compte {n} : déjà créé (id {i})", n=nom, i=comptes[nom]["id"]))
        return
    if str(d.get("ancien_chemin", G("compte.ancien_chemin", "auto"))) == "auto":
        # D1b-165 : les deux réglages sont coupés au départ du serveur ; le bot rallume les deux (liste du JSON).
        for cmd in G("compte.commandes_ancien_chemin", None) or [G("compte.commande_ancien_chemin", ".reglage comptes.launcher_ancien_chemin true")]:
            rep = await _commande(bot, cmd)
            bot.log("  " + X("reglage_ancien", "ancien chemin du launcher allumé : {r}", r=rep[:120]))
    with _base(bot, "auth") as c:
        deja = c.execute(G("compte.requete_id", "SELECT Id FROM Accounts WHERE Nickname = ?"), (nom,)).fetchone()
    if deja:
        # un compte de ce nom d'une séance d'avant : un autre pseudo (le mot de passe de l'autre est perdu, c'est voulu)
        nom = f"{nom}{secrets.randbelow(9000) + 1000}"
    login = (nom.lower() + G("compte.suffixe_login", ""))[:int(G("compte.login_max", 20))]
    mdp = secrets.token_urlsafe(int(G("compte.octets_mdp", 15)))
    if str(d.get("par", "serveur")) == "site":
        # D1a-82 tour 8 : rien n'est créé ici ; le compte naît par les routes du site (lanceur route=/site/v1/inscription),
        # son numéro est relu ensuite (geste lien-email, ou au premier besoin).
        compte = {"id": None, "login": login, "mdp": mdp, "nom": nom, "faux": secrets.token_urlsafe(9),
                  "email": G("compte.email", "{login}@essai.invalid").format(login=login),
                  "appareil": secrets.token_hex(int(G("compte.octets_appareil", 16)))}
        comptes[d.get("nom", G("compte.nom", "Lanceur"))] = compte
        ctx["messages"].append(X("compte_prepare", "compte {n} préparé (à créer par les routes du site)", n=nom))
        return
    url = f"http://127.0.0.1:{bot.p_haapi}{G('compte.route_creer', '/api/crear-cuenta')}"
    loop = asyncio.get_running_loop()
    code, texte = await loop.run_in_executor(None, lambda: _http(bot, "POST", url, {"usuario": login, "clave": mdp, "apodo": nom},
                                                                   float(G("delai_s", 10))))
    try:
        rep = json.loads(texte or "{}")
    except ValueError:
        rep = {}
    if code != 200 or not rep.get("bien"):
        raise echec(C.BOT, "compte_refuse", "compte-mdp : création refusée par le serveur ({c} {t})", c=code, t=texte[:200])
    with _base(bot, "auth", lecture=False) as c:
        r = c.execute(G("compte.requete_id", "SELECT Id FROM Accounts WHERE Nickname = ?"), (nom,)).fetchone()
        if not r:
            raise echec(C.BOT, "compte_absent", "compte-mdp : {n} absent de la copie après la création", n=nom)
        if str(d.get("verifie", "1")) == "1":
            for q in G("compte.verifier_sql", [
                    "UPDATE Accounts SET EmailVerifieLe = COALESCE(EmailVerifieLe, strftime('%Y-%m-%dT%H:%M:%fZ','now')), "
                    "Etat = 'actif', CompteTest = 1, Email = COALESCE(NULLIF(Email, ''), :email), "
                    "EmailCanonique = COALESCE(NULLIF(EmailCanonique, ''), :email) WHERE Id = :id"]):
                c.execute(q, {"id": r[0], "email": G("compte.email", "{login}@essai.invalid").format(login=login)})
        if d.get("role") not in (None, ""):
            # D1a-82 tour 8 : un compte du staff dans la COPIE (compte de test : droits.test_tout_permis)
            c.execute(G("compte.role_sql", "UPDATE Accounts SET Role = :role WHERE Id = :id"), {"id": r[0], "role": int(d["role"])})
        c.commit()
    compte = {"id": r[0], "login": login, "mdp": mdp, "nom": nom, "faux": secrets.token_urlsafe(9),
              "email": G("compte.email", "{login}@essai.invalid").format(login=login),
              "appareil": secrets.token_hex(int(G("compte.octets_appareil", 16)))}
    comptes[d.get("nom", G("compte.nom", "Lanceur"))] = compte
    if str(d.get("perso", "non")) == "moi":
        compte["perso"] = _copier_perso(bot, r[0], nom)
    ctx["messages"].append(X("compte_cree", "compte {n} créé (id {i}) par la route du serveur", n=nom, i=r[0]))
    ctx.setdefault("preparations", []).append({"compte_mdp": nom, "id": r[0]})
    ctx["compte_lanceur"] = r[0]
    bot.log("  " + X("compte_cree", "compte {n} créé (id {i}) par la route du serveur", n=nom, i=r[0]))


def _copier_perso(bot, compte_id, nom):
    """Le personnage du bot recopié sur le compte (copie seulement), comme bot.creer_compte."""
    with _base(bot, "world", lecture=False) as w:
        cols = [l[1] for l in w.execute("pragma table_info(Characters)")]
        p = w.execute("select * from Characters where Id=?", (bot.perso_choisi,)).fetchone()
        if not p:
            return None
        ligne = dict(zip(cols, p))
        nouveau = w.execute("select max(Id) + 1 from Characters").fetchone()[0]
        lettres = "".join(chr(97 + secrets.randbelow(26)) for _ in range(5))
        ligne.update({"Id": nouveau, "AccountId": compte_id, "Name": f"{G('compte.prefixe_perso', 'Lanceur')}-{lettres}"})
        w.execute(f"insert into Characters ({','.join(cols)}) values ({','.join('?' * len(cols))})", [ligne[k] for k in cols])
        w.commit()
    return nouveau


# ─── lanceur (requêtes HTTP) ────────────────────────────────────────────────────────

def _nom_du_perso(bot):
    try:
        with _base(bot, "world") as w:
            r = w.execute("select Name from Characters where Id=?", (bot.perso_choisi,)).fetchone()
        return r[0] if r else ""
    except Exception:
        return ""


def _valeur(v, compte, bot=None):
    """{cle} : une valeur du compte du geste ; {Compte.cle} : celle d'un autre compte du bot ; {moi} : le nom du
    personnage que le bot joue."""
    if not isinstance(v, str) or "{" not in v:
        return v

    def rempl(m):
        k = m.group(1)
        if k == "moi" and bot is not None:
            return _nom_du_perso(bot)
        if "." in k and bot is not None:
            autre, cle = k.split(".", 1)
            return str(_comptes(bot).get(autre, {}).get(cle, ""))
        return str(compte.get(k, "")) if k in compte or k in ("login", "mdp", "jeton", "appareil", "defi", "hash", "faux", "nom") else m.group(0)
    return re.sub(r"\{([A-Za-z_][A-Za-z0-9_.]*)\}", rempl, v)


def _id_du_compte(bot, compte):
    """Le numéro du compte dans la copie (relu par son pseudo pour un compte né par les routes du site)."""
    if compte.get("id") is None:
        with _base(bot, "auth") as c:
            r = c.execute(G("compte.requete_id", "SELECT Id FROM Accounts WHERE Nickname = ?"), (compte["nom"],)).fetchone()
        if r:
            compte["id"] = r[0]
    return compte.get("id")


def _pkce(compte):
    """Comme le launcher : un vérificateur au hasard et son défi (SHA-256, base64url sans « = »)."""
    v = base64.urlsafe_b64encode(secrets.token_bytes(32)).decode().rstrip("=")
    compte["verificateur"] = v
    compte["pkce"] = base64.urlsafe_b64encode(hashlib.sha256(v.encode("ascii")).digest()).decode().rstrip("=")


def _texte_email(bot, compte_id, depuis, motif):
    with _base(bot, "auth") as c:
        lignes = c.execute("select Texte from EmailsEnvoyes where Compte = ? and rowid > ? order by rowid desc",
                           (compte_id, depuis)).fetchall()
    for (texte,) in lignes:
        m = re.search(motif, texte or "")
        if m:
            return m.group(1)
    return None


async def g_lien_email(bot, d, ctx):
    """lien-email compte=<pseudo> [motif=<regex à un groupe>] [garder=<clé>] : lit dans la boîte de test de la COPIE
    le dernier email du compte et garde ce que le motif attrape (par défaut le jeton du lien de vérification)."""
    qui = str(d.get("compte", G("compte.nom", "Lanceur")))
    compte = _comptes(bot).get(qui)
    if compte is None:
        raise echec(C.BOT, "sans_compte", "lanceur : compte « {c} » pas créé (geste compte-mdp d'abord)", c=qui)
    if _id_du_compte(bot, compte) is None:
        raise echec(C.KO, "compte_absent", "compte-mdp : {n} absent de la copie après la création", n=compte["nom"])
    valeur = None
    for _ in range(int(G("lien_email.essais", 10))):
        valeur = _texte_email(bot, compte["id"], 0, str(d.get("motif", G("lien_email.motif", r"jeton=([A-Za-z0-9_\-]+)"))))
        if valeur:
            break
        await asyncio.sleep(float(G("attente_email_s", 0.5)))
    if not valeur:
        raise echec(C.KO, "lien_introuvable", "lien-email : rien de trouvé dans les emails de {n}", n=compte["nom"])
    compte[str(d.get("garder", "lien"))] = valeur
    ctx["messages"].append(X("lien_trouve", "lien-email : trouvé dans l'email de {n} (compte {i})", n=compte["nom"], i=compte["id"]))


def _code_de_l_email(bot, compte_id, depuis):
    with _base(bot, "auth") as c:
        cols = [l[1] for l in c.execute("pragma table_info(EmailsEnvoyes)")]
        champ_texte = next((x for x in ("Texte", "Corps", "Contenu") if x in cols), None)
        champ_compte = next((x for x in ("Compte", "CompteId", "AccountId") if x in cols), None)
        if not champ_texte or not champ_compte:
            return None
        lignes = c.execute(f"select {champ_texte} from EmailsEnvoyes where {champ_compte} = ? and rowid > ? order by rowid desc",
                           (compte_id, depuis)).fetchall()
    for (texte,) in lignes:
        m = re.search(G("code_email_motif", r"\b(\d{6})\b"), texte or "")
        if m:
            return m.group(1)
    return None


def _dernier_email(bot):
    try:
        with _base(bot, "auth") as c:
            return c.execute("select coalesce(max(rowid), 0) from EmailsEnvoyes").fetchone()[0]
    except sqlite3.Error:
        return 0


async def _une_requete(bot, ctx, compte, route, methode, champs, garder):
    if route.startswith("/"):
        chemin = route
    else:
        chemin = G("prefixe", "/api/lanceur/") + route
    chemin = _valeur(chemin, compte, bot)
    en_tetes = {}
    port = bot.p_haapi
    avec_cle = any(chemin.startswith(p) for p in G("routes_avec_cle", ["/site/", "/admin/"]))
    if avec_cle:
        # D1a-82 tour 8 (DV.136) : la clé de service arrive en variable d'environnement par le gestionnaire de secrets lancer ; sans elle, 🤖.
        cle = _cle_service()
        if not cle:
            raise echec(C.BOT, "route_avec_cle", "lanceur : {r} est derrière la clé de service du serveur (secret) : le bot ne la joue pas", r=chemin)
        port = bot.p_haapi + int(G("cle.port_admin_plus", 1))
        en_tetes[str(G("cle.en_tete", "X-Astresang-Cle"))] = cle
        # la session du site (en-tête X-Astresang-Session) et celle du panel (X-Astresang-Staff), si le compte en a une
        for (prefixe, cle_compte, en_tete) in G("cle.sessions", [["/site/", "site", "X-Astresang-Session"],
                                                                ["/admin/", "staff", "X-Astresang-Staff"]]):
            if chemin.startswith(prefixe) and compte.get(cle_compte):
                en_tetes[en_tete] = str(compte[cle_compte])
    if str(champs.pop("pkce", "0")) == "1":
        _pkce(compte)
    extraire = str(champs.pop("extraire", ""))
    # « corps.<champ> » : un champ du corps dont le nom est déjà pris par une option du geste (corps.code = le champ code)
    corps = {(k[6:] if k.startswith("corps.") else k): _valeur(v, compte, bot) for k, v in champs.items()}
    if methode != "GET":
        corps.setdefault("appareil", compte.get("appareil", ""))
        corps.setdefault("idioma", getattr(bot.args, "langue", "fr"))
        if compte.get("jeton") and not avec_cle:
            corps.setdefault("jeton", compte["jeton"])
    url = f"http://127.0.0.1:{port}{chemin}"
    loop = asyncio.get_running_loop()
    code, texte = await loop.run_in_executor(None, lambda: _http(bot, methode, url, corps, float(G("delai_s", 10)), en_tetes))
    try:
        rep = json.loads(texte or "{}")
    except ValueError:
        rep = {}
    for k in garder:
        # « champ:cle » garde le champ de la réponse sous un autre nom (jeton:site = la session du site)
        src, _, dst = k.partition(":")
        if isinstance(rep, dict) and rep.get(src) not in (None, ""):
            compte[dst or src] = rep[src]
    if extraire and isinstance(rep, dict):
        # « champ:parametre:cle » : un paramètre de l'adresse rendue (retour:code:code_site = ce que le navigateur suivrait)
        champ, param, dst = (extraire.split(":") + ["", "", ""])[:3]
        m = re.search(r"[?&]" + re.escape(param) + r"=([^&#]+)", str(rep.get(champ, "")))
        if m:
            compte[dst or param] = urllib.parse.unquote(m.group(1))
    # le serveur écrit le JSON avec des \uXXXX (« Trop d'essais ») : relu, pour que les attendus voient le vrai texte
    visible = _masquer(bot, json.dumps(rep, ensure_ascii=False, separators=(",", ":")) if rep or texte.strip() in ("{}", "[]") else texte)
    for k in ("jeton", "hash"):
        if compte.get(k):
            visible = visible.replace(str(compte[k]), f"<{k}>")
    ctx.setdefault("http", []).append({"route": chemin, "methode": methode, "code": code, "corps": visible[:2000]})
    ligne = X("http_ligne", "http {m} {r} {c} {t}", m=methode, r=chemin, c=code, t=visible[:400])
    ctx["messages"].append(ligne)
    bot.log("  " + ligne)
    return code, rep


async def g_lanceur(bot, d, ctx):
    d = dict(d)
    route = str(d.pop("route", "")).strip()
    if not route:
        raise echec(C.BOT, "sans_route", "lanceur : route= manquante")
    qui = str(d.pop("compte", G("compte.nom", "Lanceur")))
    compte = _comptes(bot).get(qui)
    if compte is None:
        raise echec(C.BOT, "sans_compte", "lanceur : compte « {c} » pas créé (geste compte-mdp d'abord)", c=qui)
    methode = str(d.pop("methode", "POST")).upper()
    fois = int(d.pop("fois", 1))
    garder = [g for g in str(d.pop("garder", G("garder_defaut", "jeton,defi,hash,instancia"))).split(",") if g]
    code_auto = str(d.pop("code_auto", "1")) == "1"
    pause = float(d.pop("pause_s", G("pause_entre_s", 0.3)))
    voulu = d.pop("code", None)
    for i in range(fois):
        depuis = _dernier_email(bot)
        code, rep = await _une_requete(bot, ctx, compte, route, methode, d, garder)
        if code_auto and isinstance(rep, dict) and rep.get("defi") and route in G("routes_a_code", ["connexion", "site/echanger"]):
            await asyncio.sleep(float(G("attente_email_s", 0.5)))
            secret_code = _code_de_l_email(bot, _id_du_compte(bot, compte), depuis)
            if secret_code:
                # la route du code : celle du site ou du panel pour leurs connexions (réglage routes_code), sinon celle du launcher
                route_code = G("routes_code", {}).get(route, G("route_code", "connexion/code"))
                await _une_requete(bot, ctx, compte, route_code, "POST",
                                   {"defi": rep["defi"], "code": secret_code}, garder)
            else:
                ctx["messages"].append(X("code_introuvable", "lanceur : code de connexion pas trouvé dans la boîte de test"))
        if i + 1 < fois:
            await asyncio.sleep(pause)
    if voulu is not None and str(code) != str(voulu):
        raise echec(C.KO, "code_inattendu", "lanceur {r} : code {c} (attendu {v})", r=route, c=code, v=voulu)


async def verifier_http(bot, a, ctx):
    """Attendu « http » : la dernière réponse dont la route contient `route` (toutes si absent)."""
    toutes = ctx.get("http", [])
    voulu = str(a.get("route", ""))
    # la route qui FINIT par le morceau d'abord (« /v1/file » ne prend pas « /v1/file/quitter »), sinon qui le contient
    reps = [r for r in toutes if not voulu or r["route"].endswith(voulu)] or \
        [r for r in toutes if voulu in f"{r['methode']} {r['route']}"]
    if not reps:
        return False, X("http_absent", "aucune réponse http pour « {r} » (route jouée par le bot ?)", r=a.get("route", "*")) + "#bot"
    r = reps[-1]
    bon = True
    if "code" in a:
        bon = bon and str(r["code"]) == str(a["code"])
    if "contient" in a:
        bon = bon and str(a["contient"]) in r["corps"]
    return bon, X("http_detail", "http {r} : {c} {t}", r=r["route"], c=r["code"], t=r["corps"][:160])


# ─── relancer le jeu, rester sur le choix du serveur ─────────────────────────────────

async def g_relancer_jeu(bot, d, ctx):
    import personae
    if getattr(bot, "moteur", "avec-jeu") == "sans-jeu" or getattr(bot, "dofus", None) is None:
        raise echec(C.BOT, "relance_sans_jeu", "relancer-jeu : avec le jeu lancé par le bot seulement")
    auto = int(d.get("connexion_auto", 0))
    await bot.fermer_le_jeu()
    qui = d.get("compte")
    if qui and qui in _comptes(bot):
        jeton = None
        nom = _comptes(bot)[qui]["nom"]
    else:
        nom = getattr(bot.args, "compte", None) or R("compte.nom", "Testeur")
        _id, jeton = personae.preparer_compte(bot, nom, int(R("compte.role", 5)), False)
        bot.jeton = jeton
    ancien = bot.args.connexion_auto
    bot.args.connexion_auto = auto
    bot._hors_jeu = auto != 2
    bot._auto_d_avant = ancien
    try:
        hash_impose = d.get("hash")
        if hash_impose:
            compte = _comptes(bot).get(qui or G("compte.nom", "Lanceur"), {})
            h = compte.get(str(hash_impose), hash_impose)
            await asyncio.to_thread(_lancer_avec_hash, bot, h, compte.get("instancia"))
        else:
            await asyncio.to_thread(bot.lancer_jeu, jeton)
    except SystemExit as e:
        bot.args.connexion_auto = ancien
        raise echec(C.BOT, "relance_refusee", "relancer-jeu : lancement refusé ({e})", e=e)
    if auto == 2:
        bot.args.connexion_auto = ancien
        try:
            await asyncio.wait_for(bot.en_jeu.wait(), R("delais.relance_jeu_s", 300))
        except asyncio.TimeoutError:
            raise echec(C.BOT, "relance_pas_en_jeu", "relancer-jeu : pas en jeu après la relance")
        return
    attente = float(d.get("rester_s", G("relance.attente_ecran_s", 60)))
    ctx["messages"].append(X("relance_ecran", "jeu relancé (connexion automatique {a}), {s} s sur l'écran de choix", a=auto, s=int(attente)))
    await asyncio.sleep(attente)


def _lancer_avec_hash(bot, h, instance=None):
    """Comme bot.lancer_jeu, mais avec un ticket du launcher (hash, et son n° d'instance) au lieu de /api/lanzamiento."""
    orig = bot.api

    def api(verbe, corps=None, delai=None):
        if verbe == "lanzamiento":
            return {"bien": True, "hash": h, "instancia": instance or G("relance.instance_hash", 1), "rol": 1}
        return orig(verbe, corps, delai)
    bot.api = api
    try:
        bot.lancer_jeu(None)
    finally:
        bot.api = orig


async def g_entrer_en_jeu(bot, d, ctx):
    if bot.en_jeu.is_set() and not getattr(bot, "_hors_jeu", False):
        return
    par = str(d.get("par", G("entrer.par", "clic")))
    entre = False
    if par == "clic":
        try:
            import gestes_ecran
            for cible in G("entrer.serveur_clic", []):
                if bot.en_jeu.is_set():
                    break
                try:
                    await gestes_ecran.g_cliquer(bot, {k: v for k, v in cible.items() if k != "attente_s"}, ctx)
                except C.EchecGeste as e:
                    bot.log("  " + X("clic_serveur_rate", "entrer-en-jeu : clic raté ({e})", e=e.detail))
                    continue
                try:
                    await asyncio.wait_for(bot.en_jeu.wait(), float(cible.get("attente_s", G("entrer.attente_apres_clic_s", 40))))
                    entre = True
                except asyncio.TimeoutError:
                    pass
        except ImportError:
            pass
    if not entre and not bot.en_jeu.is_set():
        await revenir(bot)
        ctx["messages"].append(X("entree_par_relance", "entrée par relance du jeu (le clic sur le serveur n'a pas pris)"))
    else:
        ctx["messages"].append(X("entree_par_clic", "entrée en jeu par le clic sur le serveur"))
    bot._hors_jeu = False
    bot.args.connexion_auto = getattr(bot, "_auto_d_avant", bot.args.connexion_auto)


async def revenir(bot):
    """Le jeu laissé hors jeu (choix du serveur) : relance normale (avant le cas suivant)."""
    import personae
    bot.args.connexion_auto = int(getattr(bot, "_auto_d_avant", None) or R("compte.connexion_auto", 2))
    if bot.args.connexion_auto == 0:
        bot.args.connexion_auto = 2
    await bot.fermer_le_jeu()
    nom = getattr(bot.args, "compte", None) or R("compte.nom", "Testeur")
    _id, jeton = personae.preparer_compte(bot, nom, int(R("compte.role", 5)), False)
    personae.poser_derniere_connexion(bot, bot.perso_choisi)
    bot._hors_jeu = False
    ok = await bot.relancer_le_jeu(jeton)
    bot.log("  " + X("revenu", "jeu relancé pour revenir en jeu : {o}", o="en jeu" if ok else "PAS en jeu"))
    return ok


async def avant_cas(bot):
    if getattr(bot, "_hors_jeu", False) and getattr(bot, "dofus", None) is not None:
        await revenir(bot)
    if getattr(bot, "_sorti", False):
        await g_rentrer(bot, {}, {"messages": []})


# ─── sortir du jeu et y rentrer (sans jeu) : libérer sa place sur le serveur ─────────

async def g_sortir(bot, d, ctx):
    """sortir [s=<pause>] : (sans jeu) la session de jeu du bot se ferme (sa place sur le serveur se libère : plafond,
    file d'attente) ; il reste dehors jusqu'à `rentrer` (ou le cas suivant)."""
    sc = getattr(bot, "client_sans_ecran", None)
    if getattr(bot, "moteur", "avec-jeu") != "sans-jeu" or not sc:
        raise echec(C.BOT, "sortir_avec_jeu", "sortir : mode sans jeu seulement")
    sc.fermer()
    bot.en_jeu.clear()
    bot.amont = None
    bot._sorti = True
    try:
        await asyncio.to_thread(bot.api, "fin-de-lanzamiento", {"token": bot.jeton})
    except Exception:
        pass
    await asyncio.sleep(float(d.get("s", G("sortir.pause_s", 2))))
    ctx["messages"].append(X("sorti", "le bot est sorti du jeu (place libérée)"))


async def g_rentrer(bot, d, ctx):
    import personae
    sc = getattr(bot, "client_sans_ecran", None)
    if not sc:
        raise echec(C.BOT, "sortir_avec_jeu", "sortir : mode sans jeu seulement")
    nom = getattr(bot, "compte_nom", None) or getattr(bot.args, "compte", None) or R("compte.nom", "Testeur")
    _id, jeton = personae.preparer_compte(bot, nom, int(R("compte.role", 5)), False)
    bot.jeton = jeton
    await sc.reconnecter()
    bot._sorti = False
    if not await personae.attendre_en_jeu(bot):
        raise echec(C.BOT, "pas_rentre", "rentrer : pas revenu en jeu")
    ctx["messages"].append(X("rentre", "le bot est rentré en jeu"))


# ─── créer un personnage au milieu d'un cas ─────────────────────────────────────────

async def g_creer_personnage(bot, d, ctx):
    import personae
    sc = getattr(bot, "client_sans_ecran", None)
    if getattr(bot, "moteur", "avec-jeu") != "sans-jeu" or not sc:
        raise echec(C.BOT, "creer_avec_jeu", "creer-personnage : mode sans jeu seulement")
    classe = personae.classe_de(d.get("classe", G("creer.classe", 8)))
    nom = str(d.get("nom") or personae.nom_neuf(G("creer.prefixe", "Neuf")))
    ancien, ancien_nom = bot.perso_choisi, getattr(bot, "perso_nom", None)
    with _base(bot, "world") as w:
        avant = w.execute("select count(*) from Characters where AccountId=?", (bot.compte_id,)).fetchone()[0]
    await sc.reconnecter(creer={"nom": nom, "classe": classe, "sexe": int(d.get("sexe", 0))})
    fin = time.monotonic() + float(G("creer.attente_s", 15))
    while time.monotonic() < fin and not sc.creation_ratee and not bot.en_jeu.is_set():
        await asyncio.sleep(0.2)
    with _base(bot, "world") as w:
        apres = w.execute("select count(*) from Characters where AccountId=?", (bot.compte_id,)).fetchone()[0]
    cree = apres > avant and not sc.creation_ratee
    texte = X("perso_cree", "personnage {n} créé ({a} → {b} sur le compte)", n=nom, a=avant, b=apres) if cree else \
        X("perso_refuse", "création de {n} refusée ({m})", n=nom, m=sc.creation_ratee or "aucune réponse")
    ctx["messages"].append(texte)
    bot.log("  " + texte)
    if str(d.get("revenir", "1")) == "1" and (bot.perso_choisi != ancien or not bot.en_jeu.is_set()):
        bot.perso_choisi, bot.perso_nom = ancien, ancien_nom
        await sc.reconnecter()
        if not await personae.attendre_en_jeu(bot):
            raise echec(C.BOT, "pas_revenu", "creer-personnage : pas revenu sur le personnage {p}", p=ancien)
    voulu = str(d.get("attendu", "tout"))
    if voulu == "ok" and not cree or voulu == "refus" and cree:
        raise echec(C.KO, "creation_inattendue", "{t} (attendu : {v})", t=texte, v=voulu)


def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES (appelé par gestes_plus.autres_gestes)."""
    global C
    C = campagne
    relire()
    autres = getattr(campagne, "AUTRES_ATTENDUS", None)
    if isinstance(autres, dict):
        autres["http"] = verifier_http
    avant = getattr(campagne, "AVANT_CAS", None)
    if isinstance(avant, dict):
        avant["gestes_lanceur"] = avant_cas
    return {"compte-mdp": (g_compte_mdp, "nom"), "lanceur": (g_lanceur, "route"),
            "relancer-jeu": (g_relancer_jeu, "connexion_auto"), "entrer-en-jeu": (g_entrer_en_jeu, "par"),
            "creer-personnage": (g_creer_personnage, "classe"), "sortir": (g_sortir, "s"), "rentrer": (g_rentrer, "s"),
            "lien-email": (g_lien_email, "compte")}
