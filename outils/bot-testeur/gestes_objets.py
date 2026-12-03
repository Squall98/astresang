"""Les derniers gestes du bot (étape D1a-80) : équiper (iuk, au lieu de l'ancien isi), une panoplie entière, l'HDV
(catégorie, objet, acheter, changer le prix, retirer, onglet, historique), le coffre de guilde (déplacer une pile d'un
onglet à l'autre : kgy), une touche du jeu (ouvrir l'inventaire), contacts et ennemis entre les deux joueurs,
redémarrer le serveur de la copie et revenir en jeu.

Valeurs de plus pour `envoyer` (branchées dans gestes_plus.VALEURS) : `offre:<objet>` (uid de sa dernière offre de cet
objet à l'HDV), `coffre:<objet>[:<onglet>]` (uid de la pile dans le coffre de sa guilde), `recent:<objet>` (uid de la
pile la plus récente du sac), `quantite-offre:<objet>`.

Branché par gestes_plus.gestes() (fichiers gestes_*.py du dossier), sans toucher à campagne.py ni bot.py. Réglages et
textes : section « gestes_objets » de gestes_combat.json (« reglages », « textes ») ; clé absente : reglages.json
`campagne.gestes_objets.*` / textes.json `gestes_objets.*`, puis la valeur de repli du code.
Messages du serveur lus dans le code de Astresang (V226) : EquipmentHandler (iuk -> ivq), Astresang/Hdv (ProtocoleHdv,
GestesHdv, RoutesHdv), Astresang/CoffreGuilde (kgy), Astresang/Social (koq, kok : lgf { f4 { f1 nom } }),
Reglages/Redemarrage (.redemarrage <minutes> : le serveur se relance lui-même, Program.Relanzar).
"""
import asyncio
import json
import sqlite3
import time

import proto
from config import R, T, ICI

C = None             # le module campagne, donné par gestes()
GP = None            # le module gestes_plus (VALEURS, ecouter, uid_de…)
_FICHIER = ICI / "gestes_combat.json"
_donnees = {}


def relire():
    global _donnees
    try:
        _donnees = json.loads(_FICHIER.read_text("utf-8")).get("gestes_objets", {})
    except (OSError, ValueError, AttributeError):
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
    return R("campagne.gestes_objets." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _chercher("textes", cle)
    if isinstance(v, str):
        try:
            return v.format(**valeurs) if valeurs else v
        except (KeyError, IndexError, ValueError):
            pass
    return T("gestes_objets." + cle, repli, **valeurs)


def echec(verdict, cle, repli, **v):
    return C.EchecGeste(verdict, X(cle, repli, **v))


def entier(d, cle, defaut=None):
    v = d.get(cle, defaut)
    return defaut if v in (None, "") else int(v)


def oui(v):
    return str(v).lower() in ("1", "true", "oui", "ok", "yes")


# ─── la copie des bases (lecture seule) ────────────────────────────────────────────────────

def base(bot, nom=None):
    return bot.atelier / "bases" / (nom or G("base", "world.db"))


def lire(bot, requete, valeurs=(), tous=False, nom=None):
    f = base(bot, nom)
    with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=5) as c:
        cur = c.execute(requete, valeurs)
        return cur.fetchall() if tous else cur.fetchone()


def lire_attendre(bot, requete, valeurs=(), nom=None):
    """Une ligne, relue jusqu'à base_attente_s (le serveur écrit juste après sa réponse)."""
    fin = time.monotonic() + float(G("base_attente_s", 3))
    while True:
        try:
            r = lire(bot, requete, valeurs, nom=nom)
        except sqlite3.OperationalError:
            r = None            # table pas encore créée (première ouverture de l'HDV ou du coffre)
        if r or time.monotonic() > fin:
            return r
        time.sleep(0.3)


def type_de(bot, gid):
    r = lire(bot, "SELECT Type FROM ItemTemplates WHERE Id=?", (int(gid),))
    return int(r[0]) if r and r[0] is not None else 0


def perso(bot):
    return int(bot.perso_choisi or bot.perso)


# ─── valeurs de `envoyer` ─────────────────────────────────────────────────────────────────

def v_offre(bot, reste, ctx):
    """offre:<objet> : l'uid de sa dernière offre de cet objet à l'HDV (hdv_offres)."""
    r = lire_attendre(bot, G("hdv.requete_offre", "SELECT Uid, Quantite FROM hdv_offres WHERE Personnage=? AND Gid=? "
                                                    "ORDER BY Id DESC LIMIT 1"), (perso(bot), int(reste)))
    if not r:
        raise echec(C.BOT, "offre_absente", "aucune offre de l'objet {o} à l'HDV pour ce personnage (copie des bases)", o=reste)
    return int(r[0])


def v_quantite_offre(bot, reste, ctx):
    r = lire_attendre(bot, G("hdv.requete_offre", "SELECT Uid, Quantite FROM hdv_offres WHERE Personnage=? AND Gid=? "
                                                    "ORDER BY Id DESC LIMIT 1"), (perso(bot), int(reste)))
    if not r:
        raise echec(C.BOT, "offre_absente", "aucune offre de l'objet {o} à l'HDV pour ce personnage (copie des bases)", o=reste)
    return int(r[1])


def ligne_coffre(bot, gid, onglet=None):
    q = G("coffre.requete", "SELECT o.Uid, o.Quantite, o.Onglet FROM CoffreGuildeObjets o WHERE o.Guilde = "
                            "(SELECT GuildId FROM GuildMembers WHERE CharacterId=?) AND o.Gid=? {onglet}ORDER BY o.Uid DESC LIMIT 1")
    q = q.replace("{onglet}", "AND o.Onglet=? " if onglet else "")
    return lire_attendre(bot, q, (perso(bot), int(gid)) + ((int(onglet),) if onglet else ()))


def v_coffre(bot, reste, ctx):
    """coffre:<objet>[:<onglet>] : l'uid de la pile dans le coffre de sa guilde (CoffreGuildeObjets)."""
    gid, _, onglet = reste.partition(":")
    r = ligne_coffre(bot, gid, onglet or None)
    if not r:
        raise echec(C.BOT, "coffre_absent", "objet {o} absent du coffre de la guilde (copie des bases)", o=reste)
    return int(r[0])


def v_banque(bot, reste, ctx):
    """D1b-251 : banque:<objet> : l'uid de la pile de cet objet dans la banque du compte (BanqueObjets, la plus récente)."""
    r = lire_attendre(bot, G("banque.requete", "SELECT Uid FROM BanqueObjets WHERE Compte = (SELECT AccountId FROM Characters "
                                               "WHERE Id=?) AND Gid=? ORDER BY Uid DESC LIMIT 1"), (perso(bot), int(reste)))
    if not r:
        raise echec(C.BOT, "banque_absent", "objet {o} absent de la banque du compte (copie des bases)", o=reste)
    return int(r[0])


def uid_sac(bot, gid, recent=False):
    if not recent:
        return GP.uid_de(bot, gid)
    r = lire_attendre(bot, "SELECT Uid FROM CharacterItems WHERE CharacterId=? AND Gid=? AND Position=? ORDER BY Uid DESC LIMIT 1",
                      (perso(bot), int(gid), int(R("campagne.gestes_plus.position_sac", 63))))
    return int(r[0]) if r else None


def v_recent(bot, reste, ctx):
    """recent:<objet> : l'uid de la pile la plus récente de cet objet dans le sac (uid: prend la plus grosse)."""
    u = uid_sac(bot, reste, recent=True)
    if u is None:
        raise echec(C.BOT, "uid_absent", "objet {o} absent du sac du personnage (copie des bases)", o=reste)
    return u


# ─── attendre une réponse du serveur ──────────────────────────────────────────────────────

async def envoyer_et_attendre(bot, op, corps, reponses, delai, test=None):
    """Envoie op et attend un des codes de `reponses` (ou un texte du serveur) ; test(e) filtre en plus."""
    GP.ecouter(bot, *reponses)
    bot.vider_evenements()
    await bot.envoyer(op, corps)
    return await bot.attendre(lambda e: (e[0] in reponses and (test is None or test(e))) or e[0] == "texte", float(delai))


def vu(bot, *ops):
    """Le dernier message reçu de ces codes (le plus récent), ou None."""
    v = [bot._vus[o] + (o,) for o in ops if o in getattr(bot, "_vus", {})]
    return max(v)[1] if v else None


# ─── équiper ───────────────────────────────────────────────────────────────────────────────

def positions_du_type(t):
    table = G("equiper.positions", {"1": [0], "9": [2, 4], "10": [3], "11": [5], "16": [6], "17": [7], "81": [7],
                                    "18": [8], "121": [8], "97": [8], "82": [15], "23": [9, 10, 11, 12, 13, 14],
                                    "151": [9, 10, 11, 12, 13, 14]})
    if str(t) in table:
        return table[str(t)]
    if int(t) in G("equiper.types_armes", [2, 3, 4, 5, 6, 7, 8, 19, 20, 21, 22, 114, 271]):
        return [1]
    return []


def positions_portees(bot):
    rs = lire(bot, "SELECT Position FROM CharacterItems WHERE CharacterId=? AND Position<>?",
              (perso(bot), int(R("campagne.gestes_plus.position_sac", 63))), tous=True)
    return {int(r[0]) for r in rs}


async def equiper_uid(bot, uid, position, ctx, refus=None):
    """iuk { f1 1, f2 uid, f3 position } (EquipmentHandler.MoveAsync) ; le serveur répond ivq { f1 uid, f2 position }."""
    op = G("equiper.op", "iuk")
    rep = G("equiper.reponse", "ivq")
    corps = proto.Pb().var(1, 1).var(2, int(uid)).var(3, int(position)).fin()
    ev = await envoyer_et_attendre(bot, op, corps, [rep], G("equiper.reponse_s", 5),
                                   test=lambda e: proto.premier(e[1], 1, 0, 0) == int(uid))
    arrivee = proto.premier(ev[1], 2, 0, None) if ev and ev[0] == rep else None
    ctx.setdefault("equipes", []).append({"uid": uid, "position": position, "arrivee": arrivee,
                                          "texte": ev[1] if ev and ev[0] == "texte" else None})
    if arrivee != int(position):
        v = refus or C.KO
        if v == C.OK:
            return False
        raise C.EchecGeste(v, X("equiper_refuse", "objet {u} pas équipé en {p} (réponse : {r})", u=uid, p=position,
                                r=("ivq " + str(arrivee)) if arrivee is not None else (ev[1] if ev else "aucune")))
    await asyncio.sleep(float(G("equiper.apres_s", 0.3)))
    return True


async def g_equiper(bot, d, ctx):
    """equiper objet=<n°> [position=<n>|familier] [refus=ko|ok|a-voir] · equiper panoplie=<n°> [donner=1]
    Pose un objet du sac à sa place comme un glisser du joueur (iuk, au lieu de l'ancien isi que ce client n'envoie
    plus) et attend ivq ; position par défaut : celle de son type (gestes_objets.equiper.positions), une libre d'abord
    (anneaux, dofus). panoplie= : la donne (.panoplie, sauf donner=0) puis en équipe chaque pièce."""
    if d.get("tenue"):
        # une tenue nommée (gestes_objets.equiper.tenues) : des panoplies, la première d'abord. « boss200 » : Malédiction
        # de Cire Momore (507, +2 600 Vitalité, sans condition) puis Reliques de l'Aurore Pourpre (499) pour les places
        # libres ; « boss150 » : Chêne Mou (66, niveau 145) puis Meulou (55) ; choisies dans la base de référence
        # Dofus 3.7 (panoplies classées par Vitalité, pièces sans condition).
        tenues = G("equiper.tenues", {"boss200": "507,499", "boss150": "66,55"})
        if d["tenue"] not in tenues:
            raise echec(C.BOT, "tenue_inconnue", "tenue « {t} » inconnue (gestes_objets.equiper.tenues : {l})", t=d["tenue"], l=sorted(tenues))
        if isinstance(tenues[d["tenue"]], list):        # D1a-89 : une tenue faite d'objets un à un
            await equiper_objets(bot, d, tenues[d["tenue"]], ctx)
            return
        d = {**d, "panoplie": tenues[d["tenue"]]}
    if d.get("panoplie"):
        await equiper_panoplie(bot, d, ctx)
        return
    gid = entier(d, "objet")
    uid = uid_sac(bot, gid, recent=oui(d.get("recent", "0")))
    if uid is None:
        raise echec(C.BOT, "uid_absent", "objet {o} absent du sac du personnage (copie des bases)", o=gid)
    pos = d.get("position", "auto")
    if str(pos) == "familier":
        pos = G("equiper.position_familier", 8)
    elif str(pos) == "auto":
        choix = positions_du_type(type_de(bot, gid))
        if not choix:
            raise echec(C.BOT, "sans_place", "objet {o} (type {t}) : aucune place connue (gestes_objets.equiper.positions)",
                        o=gid, t=type_de(bot, gid))
        prises = positions_portees(bot)
        pos = next((p for p in choix if p not in prises), choix[0])
    await equiper_uid(bot, uid, int(pos), ctx, d.get("refus"))
    ctx["mode"] = X("mode_equiper", "objet {o} équipé en {p}", o=gid, p=pos)


async def equiper_panoplie(bot, d, ctx):
    """panoplie=<n°>[,<n°>…] : chaque panoplie donnée (.panoplie, sauf donner=0) puis ses pièces équipées ; les panoplies
    suivantes ne prennent que les places encore libres (la première garde les siennes)."""
    sac = int(R("campagne.gestes_plus.position_sac", 63))
    faits, prises = [], set()
    for rang, n in enumerate(int(x) for x in str(d.get("panoplie")).split(",") if x.strip()):
        if oui(d.get("donner", "1")):
            await bot.commande(G("equiper.commande_panoplie", ".panoplie {n}").format(n=n))
            await asyncio.sleep(float(G("equiper.apres_panoplie_s", 2.0)))
        fin = time.monotonic() + float(G("base_attente_s", 3))
        while True:
            rs = lire(bot, "SELECT ci.Uid, ci.Gid, t.Type FROM CharacterItems ci JOIN ItemTemplates t ON t.Id = ci.Gid "
                           "WHERE ci.CharacterId=? AND ci.Position=? AND json_valid(t.Data) "
                           "AND json_extract(t.Data, '$.itemSetId')=? ORDER BY ci.Uid DESC", (perso(bot), sac, n), tous=True)
            if rs or time.monotonic() > fin:
                break
            await asyncio.sleep(0.3)
        if not rs:
            raise echec(C.BOT, "panoplie_vide", "panoplie {n} : aucune pièce dans le sac (copie des bases)", n=n)
        vus = set()
        for uid, gid, t in rs:
            if gid in vus:
                continue        # une pièce déjà donnée par un cas précédent : la plus récente seulement
            vus.add(gid)
            libres = [p for p in positions_du_type(t) if p not in prises]
            choix = libres or ([] if rang else positions_du_type(t))
            if not choix:
                continue
            if await equiper_uid(bot, uid, choix[0], ctx, d.get("refus", C.OK)):
                prises.add(choix[0])
                faits.append(gid)
    if not faits:
        raise echec(C.BOT, "panoplie_refusee", "panoplie {n} : aucune pièce acceptée par le serveur", n=d.get("panoplie"))
    ctx["mode"] = X("mode_panoplie", "panoplie {n} : {k} pièce(s) équipée(s)", n=d.get("panoplie"), k=len(faits))


async def equiper_objets(bot, d, gids, ctx):
    """D1a-89 : une tenue en objets (niveau, conditions et places jugés par le serveur à l'équipement) : ce qui est
    porté et n'en fait pas partie revient au sac, chaque pièce absente est donnée (commandes.objet), puis chacune est
    équipée ; une pièce refusée est retentée une fois (ses conditions attendent les autres)."""
    sac = int(R("campagne.gestes_plus.position_sac", 63))
    gids = [int(g) for g in gids]
    portes = lire(bot, "SELECT Uid, Gid, Position FROM CharacterItems WHERE CharacterId=? AND Position>=0 AND Position<?",
                  (perso(bot), sac), tous=True) or []
    prises, faits, vus = set(), [], set()
    for uid, gid, pos in portes:
        if gid in gids and gid not in vus:
            vus.add(gid)
            prises.add(pos)
            faits.append(gid)
        else:
            await equiper_uid(bot, uid, sac, ctx, C.OK)
    manquent = [g for g in gids if g not in vus]
    for g in manquent:
        if uid_sac(bot, g) is None:
            await bot.commande(R("commandes.objet", ".item {objet} {quantite}").format(objet=g, quantite=1))
            await asyncio.sleep(float(G("equiper.apres_objet_s", 0.5)))
    fin = time.monotonic() + float(G("base_attente_s", 3))
    while any(uid_sac(bot, g) is None for g in manquent) and time.monotonic() < fin:
        await asyncio.sleep(0.3)
    for _ in range(2):
        rates = []
        for g in manquent:
            uid = uid_sac(bot, g, recent=True)
            libres = [p for p in positions_du_type(type_de(bot, g)) if p not in prises]
            if uid is None or not libres:
                rates.append(g)
            elif await equiper_uid(bot, uid, libres[0], ctx, C.OK):
                prises.add(libres[0])
                faits.append(g)
            else:
                rates.append(g)
        manquent = rates
        if not manquent:
            break
    if not faits:
        raise echec(C.BOT, "tenue_refusee", "tenue « {t} » : aucune pièce équipée", t=d.get("tenue"))
    ctx["mode"] = X("mode_tenue", "tenue {t} : {k} pièce(s) sur {n}", t=d.get("tenue"), k=len(faits), n=len(gids))
    bot.log("  " + ctx["mode"] + (f" (manquent {manquent})" if manquent else ""))


async def g_desequiper(bot, d, ctx):
    """desequiper objet=<n°> [absent=bot|ok] : remet l'objet porté dans le sac (iuk vers la position 63) ; absent=ok :
    rien à faire s'il n'est pas porté (état de départ d'un cas « sans … porté »)."""
    sac = int(R("campagne.gestes_plus.position_sac", 63))
    if oui(d.get("tout", "0")):
        # D1a-82 tour 2 : tout ce qui est porté (places d'équipement < 63) revient au sac (base-objets.forge-82-0003)
        rs = lire(bot, "SELECT Uid FROM CharacterItems WHERE CharacterId=? AND Position>=0 AND Position<?", (perso(bot), sac), tous=True)
        for (uid,) in rs or []:
            await equiper_uid(bot, uid, sac, ctx, d.get("refus"))
        return
    gid = entier(d, "objet")
    rs = lire(bot, "SELECT Uid FROM CharacterItems WHERE CharacterId=? AND Gid=? AND Position<>?", (perso(bot), gid, sac), tous=True)
    if not rs:
        if str(d.get("absent", "bot")) == "ok":
            return
        raise echec(C.BOT, "pas_porte", "objet {o} pas porté par le personnage (copie des bases)", o=gid)
    for (uid,) in rs:
        await equiper_uid(bot, uid, sac, ctx, d.get("refus"))


# ─── une touche du jeu (fenêtre du jeu lancé par ce bot) ──────────────────────────────────

def fenetres_du_jeu(pid):
    import ctypes
    from ctypes import wintypes
    u = ctypes.windll.user32
    out = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def une(h, _):
        p = wintypes.DWORD()
        u.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and u.IsWindowVisible(h):
            out.append(h)
        return True
    u.EnumWindows(une, 0)
    return out


def _surface(u, h):
    import ctypes
    from ctypes import wintypes
    r = wintypes.RECT()
    u.GetWindowRect(h, ctypes.byref(r))
    return (r.right - r.left) * (r.bottom - r.top)


def code_touche(t):
    t = str(t).lower()
    noms = G("touche.codes", {"echap": 27, "entree": 13, "espace": 32, "tab": 9, "f1": 112})
    if t in noms:
        return int(noms[t])
    if len(t) == 1:
        return ord(t.upper())
    raise ValueError(t)


def presser(pid, touche, maintien_ms, methode):
    """« message » : WM_KEYDOWN / WM_CHAR / WM_KEYUP postés à la fenêtre du jeu (rien d'autre ne bouge, aucune souris) ;
    « premier-plan » : la fenêtre passe devant puis SendInput (clavier du bureau où tourne le bot)."""
    import ctypes
    u = ctypes.windll.user32
    hs = fenetres_du_jeu(pid)
    if not hs:
        return 0
    vk = code_touche(touche)
    scan = u.MapVirtualKeyW(vk, 0)
    if methode == "premier-plan":
        h = max(hs, key=lambda x: _surface(u, x))      # la vraie fenêtre du jeu (pas une petite fenêtre annexe)
        u.keybd_event(0x12, 0, 0, 0)                   # Alt pressé : Windows laisse alors un autre processus passer devant
        u.SetForegroundWindow(h)
        u.keybd_event(0x12, 0, 2, 0)
        time.sleep(0.2)
        if u.GetForegroundWindow() != h:
            return -1
        u.keybd_event(0, scan, 0x8, 0)                 # KEYEVENTF_SCANCODE : le jeu lit le code de la touche
        time.sleep(maintien_ms / 1000)
        u.keybd_event(0, scan, 0x8 | 0x2, 0)
        return len(hs)
    for h in hs:
        u.PostMessageW(h, 0x0100, vk, 1 | (scan << 16))                     # WM_KEYDOWN
        if 0x30 <= vk <= 0x5A:
            u.PostMessageW(h, 0x0102, ord(str(touche).lower()[0]), 1 | (scan << 16))   # WM_CHAR
        time.sleep(maintien_ms / 1000)
        u.PostMessageW(h, 0x0101, vk, 1 | (scan << 16) | (1 << 30) | (1 << 31))  # WM_KEYUP
    return len(hs)


async def g_touche(bot, d, ctx):
    """touche touche=<i|echap|…> [maintien_ms=80] [methode=message|premier-plan] : un raccourci clavier du jeu, dans la
    fenêtre du jeu lancé par ce bot (trouvée par son n° de processus, jamais une autre). Avec le jeu seulement."""
    jeu = getattr(bot, "dofus", None)
    if jeu is None or jeu.poll() is not None:
        raise echec(C.BOT, "touche_sans_jeu", "touche : seulement avec le jeu (aucun jeu lancé par ce bot)")
    t = d.get("touche") or d.get("t") or G("touche.defaut", "i")
    methode = str(d.get("methode", G("touche.methode", "message")))
    n = await asyncio.to_thread(presser, jeu.pid, t, int(d.get("maintien_ms", G("touche.maintien_ms", 80))), methode)
    if not n:
        raise echec(C.BOT, "touche_sans_fenetre", "touche : aucune fenêtre visible pour le jeu (processus {p})", p=jeu.pid)
    if n < 0:
        raise echec(C.BOT, "touche_pas_devant", "touche : la fenêtre du jeu (processus {p}) n'a pas pu passer au premier plan", p=jeu.pid)
    ctx.setdefault("touches", []).append({"touche": t, "methode": methode, "fenetres": n})
    await asyncio.sleep(float(d.get("apres_s", G("touche.apres_s", 1.0))))


def cliquer_poste(pid, droite, haut, methode="message"):
    """Un clic gauche posté (WM_LBUTTONDOWN / UP) dans la zone cliente de la fenêtre du jeu, à `droite` px du bord droit
    et `haut` px du haut : ni la souris du bureau séparé ni le premier plan ne bougent. Rend (largeur, hauteur) ou None."""
    import ctypes
    from ctypes import wintypes
    u = ctypes.windll.user32
    hs = fenetres_du_jeu(pid)
    if not hs:
        return None
    h = max(hs, key=lambda x: _surface(u, x))
    r = wintypes.RECT()
    u.GetClientRect(h, ctypes.byref(r))
    x, y = r.right - int(droite), int(haut)
    if methode == "souris":
        # vraie souris du bureau où tourne le bot : la fenêtre passe devant, le pointeur va au point, clic
        p = wintypes.POINT(x, y)
        u.ClientToScreen(h, ctypes.byref(p))
        u.keybd_event(0x12, 0, 0, 0)
        u.SetForegroundWindow(h)
        u.keybd_event(0x12, 0, 2, 0)
        time.sleep(0.2)
        u.SetCursorPos(p.x, p.y)
        time.sleep(0.1)
        u.mouse_event(0x2, 0, 0, 0, 0)        # MOUSEEVENTF_LEFTDOWN
        time.sleep(0.08)
        u.mouse_event(0x4, 0, 0, 0, 0)        # MOUSEEVENTF_LEFTUP
        return r.right, r.bottom
    lp = (y << 16) | (x & 0xFFFF)
    u.PostMessageW(h, 0x0200, 0, lp)          # WM_MOUSEMOVE
    time.sleep(0.05)
    u.PostMessageW(h, 0x0201, 1, lp)          # WM_LBUTTONDOWN
    time.sleep(0.08)
    u.PostMessageW(h, 0x0202, 0, lp)          # WM_LBUTTONUP
    return r.right, r.bottom


async def g_clic(bot, d, ctx):
    """clic droite=<px> haut=<px> | clic bouton=<nom de gestes_objets.clics> [methode=message|souris] : un clic dans la
    fenêtre du jeu lancé par ce bot. « message » : clic posté, sans prendre la souris (le jeu ne le voit pas : son
    entrée ne lit que la vraie souris, vu le 21/11) ; « souris » : la vraie souris du bureau séparé, à n'utiliser que
    quand la séance tient le bureau séparé (reserver). Avec le jeu seulement."""
    jeu = getattr(bot, "dofus", None)
    if jeu is None or jeu.poll() is not None:
        raise echec(C.BOT, "touche_sans_jeu", "touche : seulement avec le jeu (aucun jeu lancé par ce bot)")
    if d.get("bouton"):
        boutons = G("clics", {"inventaire": [12, 102]})
        if d["bouton"] not in boutons:
            raise echec(C.BOT, "bouton_inconnu", "bouton « {b} » inconnu (gestes_objets.clics : {l})", b=d["bouton"], l=sorted(boutons))
        droite, haut = boutons[d["bouton"]]
    else:
        droite, haut = entier(d, "droite"), entier(d, "haut")
    methode = str(d.get("methode", G("clic_methode", "message")))
    taille = await asyncio.to_thread(cliquer_poste, jeu.pid, droite, haut, methode)
    if not taille:
        raise echec(C.BOT, "touche_sans_fenetre", "touche : aucune fenêtre visible pour le jeu (processus {p})", p=jeu.pid)
    ctx.setdefault("clics", []).append({"droite": droite, "haut": haut, "fenetre": taille})
    bot.log(X("trace_clic", "clic posté à {d} px du bord droit, {h} px du haut (zone cliente {t})", d=droite, h=haut, t=taille))
    await asyncio.sleep(float(d.get("apres_s", G("touche.apres_s", 1.0))))


def _ecran():
    import sys
    return sys.modules.get("ecran")


async def g_fermer_fenetres(bot, d, ctx):
    """fermer-fenetres [noms=<A>,<B>…] : le mod du jeu ferme ces fenêtres (bouton Fermer, sinon cachée ; demande
    « fermer » d'EtatFenetres, V227) : celles qu'un cas précédent a laissées ouvertes (kla ne ferme pas la fenêtre du
    jeu). Sans noms : gestes_objets.fenetres_a_fermer (pas l'inventaire : caché par le mod, le jeu le croit encore
    ouvert et le clic suivant sur le sac le refermerait). Avec le jeu seulement ; sans jeu, rien à faire."""
    ecran = _ecran()
    if ecran is None or getattr(bot, "moteur", "avec-jeu") != "avec-jeu":
        return
    noms = [n for n in str(d.get("noms", "")).split(",") if n] or list(G("fenetres_a_fermer", ["FightResult", "GuildChest",
                                                                                             "Bank", "Craft", "LevelUp"]))
    await ecran.demander(bot, None, fermer=noms)
    await asyncio.sleep(float(G("apres_fermeture_s", 0.5)))


async def fermer_a_l_ecran(bot, d, ctx):
    """Après le geste « fermer » (kla) : le mod du jeu ferme à l'écran les fenêtres que kla ferme côté serveur
    (gestes_objets.fenetres_kla, ou fenetres=… du geste) ; sans jeu, rien. Pas l'HDV (AuctionHouse) : le mod n'y trouve pas
    de bouton Fermer et le cache seulement ; caché, le jeu ne le remontre plus au prochain clic sur l'HDV (vu le 21/11)."""
    ecran = _ecran()
    if ecran is None or getattr(bot, "moteur", "avec-jeu") != "avec-jeu" or not getattr(bot, "client", None):
        return
    noms = [n for n in str(d.get("fenetres", "")).split(",") if n] or list(G("fenetres_kla", [
        "drjf", "Bank", "GuildChest", "Craft", "SmithMagic"]))
    await ecran.demander(bot, None, fermer=noms)
    await asyncio.sleep(float(G("apres_fermeture_s", 0.5)))


async def g_inventaire(bot, d, ctx):
    """inventaire [methode=souris|touche|message] : ouvre l'inventaire. Vu le 21/11 dans le bureau séparé : le jeu ne voit
    ni une touche (même celle du bureau séparé) ni un clic posté ; seul un vrai clic de souris sur l'icône du sac l'ouvre
    (gestes_objets.clics.inventaire). « souris » (défaut) : à jouer quand la séance tient le bureau séparé. Les fenêtres
    qui couvrent le jeu (fin de combat, montée de niveau) sont fermées d'abord par le mod ; l'ouverture est vérifiée
    sur le relevé du mod, avec un second clic si le jeu croyait l'inventaire déjà ouvert (fenêtre cachée)."""
    methode = str(d.get("methode", G("inventaire_methode", "souris")))
    ecran = _ecran()
    nom = G("fenetre_inventaire", "PlayerInventory")

    async def ouvert():
        return bool(ecran and ecran.fenetres_ouvertes(await ecran.demander(bot, [nom]), nom))
    if await ouvert():
        return          # déjà ouvert : un clic de plus le refermerait
    if ecran:
        await ecran.demander(bot, None, fermer=list(G("fenetres_devant", ["FightResult", "LevelUp"])))
        await asyncio.sleep(float(G("apres_fermeture_s", 0.5)))
    for _essai in range(int(G("inventaire_clics_max", 2))):
        if methode == "touche":
            await g_touche(bot, {**d, "touche": d.get("touche", G("touche.inventaire", "i"))}, ctx)
        else:
            await g_clic(bot, {**d, "bouton": "inventaire", "methode": methode,
                                "apres_s": d.get("apres_s", G("inventaire_apres_clic_s", 2.5))}, ctx)
        if not ecran or await ouvert():
            return
    # pas ouvert : limite du bot (souris), pas un défaut du jeu ; le cas continue pour juger le reste (journal, base)
    ctx.setdefault("avertissements", []).append(X("inventaire_pas_ouvert", "inventaire pas ouvert par le clic du bot (souris "
                                                  "du bureau séparé, fenêtre cachée devant le jeu ?)"))


# ─── l'HDV ─────────────────────────────────────────────────────────────────────────────────

def lots_hdv(bot):
    kfw = descripteur(bot)
    if kfw:
        lots = proto.empaquetes(proto.premier(kfw, 10, 2, b""))
        if lots:
            return lots
    return list(G("hdv.lots", [1, 10, 100]))


def descripteur(bot):
    """kfw du dernier HDV ouvert (kdw { f1 kfw } onglet Acheter, kby { f3 kfw } onglet Vendre)."""
    dernier = None
    for op, champ in ((G("hdv.ouvert_achat", "kdw"), 1), (G("hdv.ouvert_vente", "kby"), 3)):
        v = getattr(bot, "_vus", {}).get(op)
        if v and (dernier is None or v[0] > dernier[0]):
            dernier = (v[0], proto.premier(v[1], champ, 2, None))
    return dernier[1] if dernier else None


async def hdv_categorie(bot, gid, d, ctx):
    t = entier(d, "type") or type_de(bot, gid)
    rep = G("hdv.categorie_reponse", "kda")
    corps = proto.Pb().var(4, t).fin()
    ev = await envoyer_et_attendre(bot, G("hdv.categorie_op", "kdk"), corps, [rep], G("hdv.reponse_s", 5))
    if ev is None or ev[0] != rep:
        raise echec(C.KO, "categorie_sans_reponse", "HDV : catégorie {t} sans réponse ({r}){x}", t=t, r=rep,
                    x=(" : " + ev[1]) if ev else "")
    gids = proto.empaquetes(proto.premier(ev[1], 1, 2, b""))
    ctx.setdefault("hdv", []).append({"categorie": t, "objets": len(gids)})
    return gids


async def hdv_objet(bot, gid, ctx):
    rep = G("hdv.objet_reponse", "kbt")
    ev = await envoyer_et_attendre(bot, G("hdv.objet_op", "keh"), proto.Pb().var(1, int(gid)).fin(), [rep],
                                   G("hdv.reponse_s", 5), test=lambda e: proto.premier(e[1], 2, 0, 0) == int(gid))
    if ev is None or ev[0] != rep:
        raise echec(C.KO, "objet_sans_reponse", "HDV : objet {o} sans liste d'offres ({r}){x}", o=gid, r=rep,
                    x=(" : " + ev[1]) if ev else "")
    lignes = []
    for kbr in proto.tous(ev[1], 3, 2):
        lignes.append({"uid": proto.premier(kbr, 1, 0, 0), "prix": proto.empaquetes(proto.premier(kbr, 6, 2, b""))})
    ctx.setdefault("hdv", []).append({"objet": gid, "lignes": lignes[:5]})
    return lignes


async def g_hdv_categorie(bot, d, ctx):
    """hdv-categorie objet=<n°> | type=<n°> : clic sur la catégorie de l'objet dans l'onglet Acheter (kdk { f4 type }) ;
    attend la liste des objets en vente (kda). Avec objet= : l'objet doit y être (sinon ❌, absent=ok pour l'inverse)."""
    gid = entier(d, "objet", 0)
    gids = await hdv_categorie(bot, gid, d, ctx)
    if gid and gid not in gids and str(d.get("absent", "ko")) != "ok":
        raise echec(C.KO, "objet_pas_en_vente", "HDV : objet {o} absent de sa catégorie ({n} objet(s) en vente)", o=gid, n=len(gids))


async def g_hdv_objet(bot, d, ctx):
    """hdv-objet objet=<n°> [categorie=1] : clic sur l'objet (kdk puis keh { f1 objet }) ; attend ses offres (kbt)."""
    gid = entier(d, "objet")
    if oui(d.get("categorie", "1")):
        await hdv_categorie(bot, gid, d, ctx)
    await hdv_objet(bot, gid, ctx)


async def g_hdv_acheter(bot, d, ctx):
    """hdv-acheter objet=<n°> [lot=1] [prix_max=<n>] : catégorie, objet, puis « acheter » le lot le moins cher de la
    ligne (kbm { f1 uid de la ligne kbr.f1, f2 prix vu, f3 lot }) ; attend la réponse (ivf / iua, ou un texte)."""
    gid, lot = entier(d, "objet"), entier(d, "lot", 1)
    if oui(d.get("categorie", "1")):
        await hdv_categorie(bot, gid, d, ctx)
    lignes = await hdv_objet(bot, gid, ctx)
    lots = lots_hdv(bot)
    if lot not in lots:
        raise echec(C.BOT, "lot_inconnu", "HDV : lot {l} absent des lots de l'HDV ({ls})", l=lot, ls=lots)
    i = lots.index(lot)
    prix_max = entier(d, "prix_max", 0)
    bonnes = [(x["prix"][i], x["uid"]) for x in lignes if i < len(x["prix"]) and x["prix"][i] > 0
              and (not prix_max or x["prix"][i] <= prix_max)]
    if not bonnes:
        raise echec(C.KO, "aucune_offre", "HDV : aucune offre de l'objet {o} par lot de {l}", o=gid, l=lot)
    prix, uid = min(bonnes)
    reps = G("hdv.achat_reponses", ["ivf", "iua", "ium"])
    ev = await envoyer_et_attendre(bot, G("hdv.acheter_op", "kbm"), proto.Pb().var(1, uid).var(2, prix).var(3, lot).fin(),
                                   reps, G("hdv.reponse_s", 5))
    ctx.setdefault("hdv", []).append({"achat": gid, "lot": lot, "prix": prix, "ligne": uid, "reponse": ev[0] if ev else None})
    if ev is None:
        raise echec(C.KO, "achat_sans_reponse", "HDV : achat de l'objet {o} (lot {l}, {p} kamas) sans réponse", o=gid, l=lot, p=prix)
    if ev[0] == "texte" and str(d.get("refus", "ko")) != "ok":
        raise echec(C.KO, "achat_refuse", "HDV : achat refusé : {t}", t=ev[1])
    ctx["mode"] = X("mode_achat", "HDV : objet {o} acheté (lot {l}, {p} kamas)", o=gid, l=lot, p=prix)
    await asyncio.sleep(float(G("hdv.apres_s", 0.8)))


async def g_hdv_prix(bot, d, ctx):
    """hdv-prix objet=<n°> prix=<n> : change le prix de sa dernière offre de cet objet (kch { f1 uid de l'offre,
    f2 prix, f3 quantité }) ; attend kes (l'offre revient dans « mes ventes ») ou un texte (refus)."""
    gid, prix = entier(d, "objet"), entier(d, "prix")
    uid, q = v_offre(bot, str(gid), ctx), v_quantite_offre(bot, str(gid), ctx)
    reps = G("hdv.prix_reponses", ["kes"])
    ev = await envoyer_et_attendre(bot, G("hdv.prix_op", "kch"), proto.Pb().var(1, uid).var(2, prix).var(3, q).fin(),
                                   reps, G("hdv.reponse_s", 5))
    ctx.setdefault("hdv", []).append({"prix": gid, "offre": uid, "nouveau": prix, "reponse": ev[0] if ev else None})
    if ev is None:
        raise echec(C.KO, "prix_sans_reponse", "HDV : changement de prix de l'offre {u} sans réponse", u=uid)
    if ev[0] == "texte" and str(d.get("refus", "ko")) != "ok":
        raise echec(C.KO, "prix_refuse", "HDV : changement de prix refusé : {t}", t=ev[1])
    await asyncio.sleep(float(G("hdv.apres_s", 0.8)))


async def g_hdv_retirer(bot, d, ctx):
    """hdv-retirer objet=<n°> : retire sa dernière offre de cet objet (kcr { f1 -quantité, f2 uid de l'offre }) ;
    attend ken (l'offre sort de « mes ventes »)."""
    gid = entier(d, "objet")
    uid, q = v_offre(bot, str(gid), ctx), v_quantite_offre(bot, str(gid), ctx)
    reps = G("hdv.retirer_reponses", ["ken"])
    ev = await envoyer_et_attendre(bot, G("hdv.retirer_op", "kcr"), proto.Pb().var(1, -q).var(2, uid).fin(), reps,
                                   G("hdv.reponse_s", 5))
    ctx.setdefault("hdv", []).append({"retirer": gid, "offre": uid, "reponse": ev[0] if ev else None})
    if ev is None or ev[0] == "texte":
        raise echec(C.KO, "retrait_refuse", "HDV : retrait de l'offre {u} : {t}", u=uid, t=ev[1] if ev else "aucune réponse")
    await asyncio.sleep(float(G("hdv.apres_s", 0.8)))


async def g_hdv_onglet(bot, d, ctx):
    """hdv-onglet onglet=acheter|vendre [element=<n°>] : change d'onglet (iov { f1 6|5, f2 carte, f3 élément de l'HDV
    = kfw.f1 }) ; attend l'onglet ouvert (kdw / kby)."""
    onglet = str(d.get("onglet", "acheter"))
    code, rep = (G("hdv.onglet_acheter", 6), G("hdv.ouvert_achat", "kdw")) if onglet == "acheter" else \
                (G("hdv.onglet_vendre", 5), G("hdv.ouvert_vente", "kby"))
    el = entier(d, "element")
    if not el:
        kfw = descripteur(bot)
        el = proto.premier(kfw, 1, 0, 0) if kfw else 0
    if not el:
        raise echec(C.BOT, "hdv_inconnu", "HDV : aucun HDV ouvert vu par le bot (kdw / kby) : element= manquant")
    ev = await envoyer_et_attendre(bot, G("hdv.onglet_op", "iov"), proto.Pb().var(1, code).var(2, int(bot.carte)).var(3, el).fin(),
                                   [rep], G("hdv.reponse_s", 5))
    if ev is None or ev[0] != rep:
        raise echec(C.KO, "onglet_sans_reponse", "HDV : onglet {o} sans réponse ({r})", o=onglet, r=rep)
    await asyncio.sleep(float(G("hdv.apres_onglet_s", 1.0)))


async def g_hdv_historique(bot, d, ctx):
    """hdv-historique : ouvre « Historique des ventes » (lar, vide) ; attend la liste (las) et note ventes / invendus."""
    rep = G("hdv.historique_reponse", "las")
    ev = await envoyer_et_attendre(bot, G("hdv.historique_op", "lar"), b"", [rep], G("hdv.reponse_s", 5))
    if ev is None or ev[0] != rep:
        raise echec(C.KO, "historique_sans_reponse", "HDV : historique sans réponse ({r})", r=rep)
    lignes = proto.tous(ev[1], 3, 2)
    vendus = sum(1 for l in lignes if proto.premier(l, 4, 0, 0) == 0)
    ctx["hdv_historique"] = {"vendus": vendus, "invendus": len(lignes) - vendus}
    await asyncio.sleep(float(G("hdv.apres_onglet_s", 1.0)))


# ─── le coffre de guilde ───────────────────────────────────────────────────────────────────

async def g_coffre_deplacer(bot, d, ctx):
    """coffre-deplacer objet=<n°> onglet=<arrivée> [de=<onglet>] [quantite=<n>|tout] : « Déplacer l'objet vers ›
    Coffre n » du menu clic droit de la pile (kgy { f1 uid de la pile dans le coffre, f2 onglet, f3 quantité })."""
    gid, vers = entier(d, "objet"), entier(d, "onglet")
    r = ligne_coffre(bot, gid, d.get("de"))
    if not r:
        raise echec(C.BOT, "coffre_absent", "objet {o} absent du coffre de la guilde (copie des bases)", o=gid)
    q = int(r[1]) if str(d.get("quantite", "tout")) == "tout" else int(d["quantite"])
    reps = G("coffre.reponses", ["itc", "itd", "ivj", "jll"])
    ev = await envoyer_et_attendre(bot, G("coffre.deplacer_op", "kgy"), proto.Pb().var(1, int(r[0])).var(2, vers).var(3, q).fin(),
                                   reps, G("coffre.reponse_s", 4))
    ctx.setdefault("coffre", []).append({"objet": gid, "uid": r[0], "de": r[2], "vers": vers, "quantite": q,
                                         "reponse": ev[0] if ev else None})
    await asyncio.sleep(float(G("coffre.apres_s", 0.8)))


# ─── contacts entre les deux joueurs ───────────────────────────────────────────────────────

def lgf(nom):
    """lgf { f4 lgc { f1 nom du personnage } } (ProtocoleSocial.LireLgf)."""
    return proto.Pb().msg(4, proto.Pb().octets(1, nom))


async def g_contact(bot, d, ctx):
    """contact [genre=ami|ennemi] [par=deux|moi|second] : ajoute l'autre joueur en contact (koq { f2 lgf }, deux fois =
    amis réciproques) ou en ennemi / bloqué (kok { f1 lgf }) par son nom de personnage."""
    await GP.g_second_etat(bot, {}, ctx)
    second, moi = ctx.get("_second_nom"), getattr(bot, "perso_nom", "")
    if not second or not moi:
        raise echec(C.BOT, "noms_inconnus", "contact : nom du personnage inconnu (moi « {m} », second « {s} »)", m=moi, s=second)
    genre = str(d.get("genre", "ami"))
    op, champ = (G("contact.ami_op", "koq"), 2) if genre == "ami" else (G("contact.ennemi_op", "kok"), 1)
    par = str(d.get("par", "deux"))
    if par in ("deux", "moi"):
        await bot.envoyer(op, proto.Pb().msg(champ, lgf(second)).fin())
        await asyncio.sleep(float(G("contact.apres_s", 1.0)))
    if par in ("deux", "second"):
        r = await C.ordre_au_second(bot, f"geste envoyer op={op} f{champ}.4.1={moi}", R("campagne.gestes_plus.second_delai_s", 30))
        if (r or {}).get("verdict") != C.OK:
            raise echec(C.BOT, "contact_second", "contact : le second n'a pas pu envoyer {op} ({d})", op=op, d=(r or {}).get("detail"))
        await asyncio.sleep(float(G("contact.apres_s", 1.0)))
    ctx["mode"] = X("mode_contact", "contact {g} ({p}) avec {s}", g=genre, p=par, s=second)


# ─── le serveur de la copie : redémarrer, revenir ─────────────────────────────────────────

async def port_ouvert(port):
    try:
        _r, w = await asyncio.wait_for(asyncio.open_connection("127.0.0.1", port), 2)
        w.close()
        return True
    except (OSError, asyncio.TimeoutError):
        return False


async def attendre_port(port, ouvert, delai):
    fin = time.monotonic() + delai
    while time.monotonic() < fin:
        if await port_ouvert(port) == ouvert:
            return True
        await asyncio.sleep(float(G("serveur.sondage_s", 1.0)))
    return False


def sans_jeu(bot):
    return getattr(bot, "moteur", "avec-jeu") == "sans-jeu" and getattr(bot, "client_sans_ecran", None)


async def revenir(bot, delai):
    """Attend que le serveur réponde de nouveau, puis rouvre la session (même personnage) et attend d'être en jeu."""
    if not await attendre_port(bot.p_jeu, True, delai):
        raise echec(C.KO, "serveur_pas_revenu", "le serveur de la copie ne répond plus après {s} s (port {p})", s=delai, p=bot.p_jeu)
    await asyncio.sleep(float(G("serveur.apres_retour_s", 3)))
    import personae
    for essai in range(int(G("serveur.essais_connexion", 3))):
        try:
            await bot.client_sans_ecran.reconnecter(pause=float(G("serveur.pause_reconnexion_s", 1)))
            if await personae.attendre_en_jeu(bot):
                return True
        except (OSError, ConnectionError, asyncio.TimeoutError) as e:
            bot.log(X("reconnexion_ratee", "reconnexion ratée ({e}), nouvel essai", e=type(e).__name__))
        await asyncio.sleep(float(G("serveur.entre_essais_s", 3)))
    raise echec(C.KO, "pas_revenu_en_jeu", "pas revenu en jeu après le redémarrage du serveur")


async def g_redemarrer_serveur(bot, d, ctx):
    """redemarrer-serveur [minutes=0] [second=1] : redémarre le serveur de la copie par sa commande du staff
    (.redemarrage <minutes> : le serveur s'arrête puis se relance lui-même, dans le même bureau ; le bot ne lance aucun
    programme), attend son retour et rentre en jeu ; second=1 : le second bot revient aussi (geste reconnecter).
    Mode sans jeu seulement (avec le jeu, la coupure ferme le jeu)."""
    if not sans_jeu(bot):
        raise echec(C.BOT, "redemarrer_avec_jeu", "redémarrer le serveur : seulement en mode sans jeu")
    minutes = entier(d, "minutes", 0)
    motif = str(d.get("motif", G("serveur.motif", "essai-bot")))
    await bot.commande(G("serveur.commande", ".redemarrage {m} {motif}").format(m=minutes, motif=motif))
    t0 = time.monotonic()
    if not await attendre_port(bot.p_jeu, False, minutes * 60 + float(G("serveur.arret_s", 90))):
        raise echec(C.KO, "serveur_pas_arrete", "le serveur de la copie ne s'est pas arrêté après « .redemarrage {m} »", m=minutes)
    await revenir(bot, float(G("serveur.retour_s", 240)))
    ctx["redemarrage"] = {"secondes": round(time.monotonic() - t0, 1)}
    if oui(d.get("second", "0")):
        r = await C.ordre_au_second(bot, "geste reconnecter", float(G("serveur.retour_s", 240)) + 30)
        if (r or {}).get("verdict") != C.OK:
            raise echec(C.BOT, "second_pas_revenu", "le second n'est pas revenu en jeu ({d})", d=(r or {}).get("detail"))
    ctx["mode"] = X("mode_redemarrage", "serveur redémarré en {s} s, revenu en jeu", s=ctx["redemarrage"]["secondes"])


async def g_reconnecter(bot, d, ctx):
    """reconnecter [s=<délai>] : (sans jeu) attend que le serveur réponde puis rouvre la session du même personnage."""
    if not sans_jeu(bot):
        raise echec(C.BOT, "redemarrer_avec_jeu", "redémarrer le serveur : seulement en mode sans jeu")
    await revenir(bot, float(d.get("s", G("serveur.retour_s", 240))))


# ─── branchement ───────────────────────────────────────────────────────────────────────────

def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES (appelé par gestes_plus.gestes)."""
    global C, GP
    import sys
    C = campagne
    GP = sys.modules["gestes_plus"]
    relire()
    GP.APRES_FERMER[:] = [fermer_a_l_ecran]
    GP.VALEURS.update({"offre": v_offre, "quantite-offre": v_quantite_offre, "coffre": v_coffre, "recent": v_recent, "banque": v_banque})
    return {"equiper": (g_equiper, "objet"), "desequiper": (g_desequiper, "objet"),
            "touche": (g_touche, "touche"), "inventaire": (g_inventaire, "methode"), "clic": (g_clic, "bouton"),
            "fermer-fenetres": (g_fermer_fenetres, "noms"),
            "hdv-categorie": (g_hdv_categorie, "objet"), "hdv-objet": (g_hdv_objet, "objet"),
            "hdv-acheter": (g_hdv_acheter, "objet"), "hdv-prix": (g_hdv_prix, "objet"),
            "hdv-retirer": (g_hdv_retirer, "objet"), "hdv-onglet": (g_hdv_onglet, "onglet"),
            "hdv-historique": (g_hdv_historique, "s"), "coffre-deplacer": (g_coffre_deplacer, "objet"),
            "contact": (g_contact, "genre"), "redemarrer-serveur": (g_redemarrer_serveur, "minutes"),
            "reconnecter": (g_reconnecter, "s")}
