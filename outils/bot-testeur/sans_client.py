"""Le moteur « sans jeu » du bot testeur (D1a-56) : le bot parle lui-même au serveur de la copie,
sans Dofus.exe ni bureau séparé.

    lancer-bot.cmd <atelier> --sans-client         (ou : python bot.py --atelier <atelier> --sans-client)

Il fournit à `bot` la même session que le proxy (`bot.amont`) : les gestes de `bot` (aller, marcher,
utiliser, passage_au_sol, commande…) et la campagne marchent tels quels. Ce que le vrai jeu envoie
seul (confirmation de fin de marche, chargement de carte, battement…) est décrit dans
`reglages.json`, clé `sans_client.envoie_seul` (rien de ce protocole n'est en dur ici, sauf les
enveloppes). Étude : developpement/D1a-56-…/essais/ce-que-le-client-envoie-seul.md.

Connexion, comme le jeu :
  1. serveur de connexion (port de jeu de la copie) : jeton du compte d'essai (le LauncherToken posé
     dans la copie par bot.preparer_compte), puis choix du serveur -> un ticket et une adresse ;
  2. serveur de jeu : kqz (ticket, langue) et krt, liste des personnages (kvi), choix (kvw), lqc ;
  3. chaque carte annoncée (jru) est demandée (kmv, jrh) : le serveur répond jss, puis lva.
Liaison : `sans_client.liaison` = "clair" (127.0.0.1, comme le jeu derrière le proxy) ou "tls" (le
terminal TLS de la copie, ALPN « jeu/1 », clé du serveur vérifiée par son empreinte : le fichier que
le serveur écrit pour le launcher, `chemins.empreinte_tls`).
"""
import asyncio
import base64
import hashlib
import ssl
import time
from pathlib import Path

import proto
from config import R, T


# ─── l'empreinte de la clé du serveur (comme LienTls.EmpreinteDe : SHA-256 du SubjectPublicKeyInfo, base64) ───

def _tlv(der, pos):
    """(début du contenu, fin) de l'élément DER qui commence à pos."""
    pos += 1
    n = der[pos]
    pos += 1
    if n & 0x80:
        k = n & 0x7F
        n = int.from_bytes(der[pos:pos + k], "big")
        pos += k
    return pos, pos + n


def empreinte_du_certificat(der):
    """SHA-256 (base64) de la clé publique d'un certificat X.509 en DER, sans bibliothèque."""
    debut, _ = _tlv(der, 0)                 # Certificate ::= SEQUENCE
    tbs, tbs_fin = _tlv(der, debut)         # tbsCertificate ::= SEQUENCE
    elements, pos = [], tbs
    while pos < tbs_fin:
        d, f = _tlv(der, pos)
        elements.append((pos, f))
        pos = f
    if der[elements[0][0]] == 0xA0:         # [0] version, facultatif
        elements = elements[1:]
    a, b = elements[5]                      # serial, signature, issuer, validity, subject, SPKI
    return base64.b64encode(hashlib.sha256(der[a:b]).digest()).decode()


class ClientSansEcran:
    """Le « jeu » du mode sans jeu : une seule session, celle du compte d'essai de la copie."""

    def __init__(self, bot):
        self.bot = bot
        self.liaison = None
        self.taches = []
        self.choix_fait = False
        self.marche_demandee = []          # chemins envoyés par le bot (jrw) : longueur pour le délai de jqi
        self.regles = [r for r in R("sans_client.envoie_seul", []) if r.get("actif", True)]
        self.empreinte_vue = None
        # D1a-57 : création d'un personnage (personae.py) et retour en combat après une déconnexion
        self.a_creer = None                # {"nom", "classe", "sexe"} : à créer à la prochaine liste (kvi)
        self.creation_envoyee = False
        self.creation_ratee = ""
        self.reprise = False               # le serveur propose de reprendre un combat (kvd vide après kvi)

    # ─── ouvrir une liaison (clair ou TLS) ───────────────────────────────────────────

    async def ouvrir(self, hote, port):
        mode = getattr(self.bot.args, "liaison", None) or R("sans_client.liaison", "clair")
        if mode != "tls":
            return await asyncio.open_connection(hote, port)
        ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        ctx.check_hostname = False
        ctx.verify_mode = ssl.CERT_NONE        # la confiance vient de l'empreinte, vérifiée juste après
        ctx.minimum_version = ssl.TLSVersion.TLSv1_2
        ctx.set_alpn_protocols([R("sans_client.alpn_jeu", "jeu/1")])
        port_tls = self.bot.p_tls
        r, w = await asyncio.open_connection(hote, port_tls, ssl=ctx, server_hostname=hote)
        sslobj = w.get_extra_info("ssl_object")
        der = sslobj.getpeercert(binary_form=True)
        vue = empreinte_du_certificat(der)
        attendue = self.bot.empreinte_tls()
        self.empreinte_vue = vue
        if not attendue or vue not in [e.strip() for e in attendue.replace(";", ",").split(",") if e.strip()]:
            w.close()
            raise ConnectionError(T("sans_client.empreinte_ko", "clé du serveur inconnue (empreinte {v}, attendue {a})",
                                    v=vue, a=attendue or "?"))
        self.bot.log(T("sans_client.tls_ok", "Liaison TLS {p} : ALPN {a}, empreinte du serveur vérifiée.",
                       p=port_tls, a=sslobj.selected_alpn_protocol()))
        return r, w

    # ─── la connexion, comme le jeu ──────────────────────────────────────────────────

    async def ecrire(self, w, contenu, op=None, marque="SEUL"):
        self.bot.trafic("C>S", contenu, op, marque=marque)
        w.write(proto.trame(contenu))
        await w.drain()

    async def lire(self, r, delai):
        t = await asyncio.wait_for(proto.lire_trame(r), delai)
        racine, op, contenu = proto.ouvrir(t)
        self.bot.trafic("S>C", t, op)
        return t, op, contenu

    async def connecter(self):
        bot = self.bot
        delai = R("sans_client.delai_reponse_s", 10)
        c = R("sans_client.connexion", {})
        # 1. Serveur de connexion : jeton, puis choix du serveur.
        r, w = await self.ouvrir("127.0.0.1", bot.p_jeu)
        ticket_auth = (proto.Pb().octets(1, str(c.get("machine", "bot-testeur-sans-client")))
                       .msg(3, proto.Pb().octets(1, bot.jeton).octets(2, ""))
                       .octets(5, str(c.get("version", "3.6.10.11"))))
        await self.ecrire(w, proto.Pb().msg(1, proto.Pb().octets(1, str(c.get("langue_auth", "0"))).msg(3, ticket_auth)).fin())
        fin = time.monotonic() + delai
        while True:
            t, _, _ = await self.lire(r, max(0.1, fin - time.monotonic()))
            res = proto.premier(t, 2, 2)
            resultat = proto.premier(res, 3, 2) if res is not None else None
            if resultat is not None:
                if proto.premier(resultat, 1, 2) is None:
                    raise ConnectionError(T("sans_client.auth_refusee", "authentification refusée par le serveur"))
                break
        bot.log(T("sans_client.auth_ok", "Sans jeu : authentification acceptée (compte {c}).", c=getattr(bot, "compte_nom", None) or bot.args.compte))
        choix = proto.Pb().msg(1, proto.Pb().octets(1, str(c.get("langue_choix", "1"))).msg(4, proto.Pb().var(1, bot.args.serveur)))
        await self.ecrire(w, choix.fin())
        hote, port, ticket = "127.0.0.1", bot.p_jeu, None
        fin = time.monotonic() + delai
        while ticket is None:
            t, _, _ = await self.lire(r, max(0.1, fin - time.monotonic()))
            res = proto.premier(t, 2, 2)
            choisi = proto.premier(res, 4, 2) if res is not None else None
            if choisi is not None:
                info = proto.premier(choisi, 1, 2)
                ticket = proto.premier(info, 1, 2, b"").decode("utf-8", "replace")
                hote = proto.premier(info, 2, 2, b"127.0.0.1").decode("utf-8", "replace") or "127.0.0.1"
                ports = proto.empaquetes(proto.premier(info, 3, 2, b""))
                port = ports[0] if ports else port
        w.close()
        bot.log(T("sans_client.ticket", "Sans jeu : serveur {s} choisi, le jeu se connecte à {h}:{p}.", s=bot.args.serveur, h=hote, p=port))
        # 2. Serveur de jeu : le ticket, la liste, le personnage.
        r, w = await self.ouvrir(hote, port)
        self.liaison = {"sr": r, "sw": w, "cw": None, "jeu": True, "verrou_c": asyncio.Lock(), "sans_client": True}
        bot.amont = self.liaison
        await self.envoyer_seul("kqz", proto.Pb().octets(2, ticket).octets(3, bot.args.langue).fin())
        await self.envoyer_seul("krt")
        self.taches.append(asyncio.get_running_loop().create_task(self.lecture()))
        self.taches.append(asyncio.get_running_loop().create_task(self.battement()))

    async def envoyer_seul(self, op, contenu=b""):
        """Un message que le jeu enverrait de lui-même (marqué SEUL dans trafic.log)."""
        if not self.liaison:
            return
        t = proto.du_client(op, contenu)
        self.bot.trafic("C>S", t, op, marque="SEUL")
        async with self.bot.verrou_amont:
            self.liaison["sw"].write(proto.trame(t))
            await self.liaison["sw"].drain()

    # ─── ce que dit le serveur, et ce que le jeu y répondrait seul ───────────────────

    async def lecture(self):
        bot, liaison = self.bot, self.liaison
        try:
            while True:
                t = await proto.lire_trame(liaison["sr"])
                bot.dernier_message_serveur = time.monotonic()
                racine, op, contenu = proto.ouvrir(t)
                bot.trafic("S>C", t, op)
                if op is None:
                    continue
                if op == "jsq" and racine == 3 and bot.jsq_a_avaler > 0:
                    bot.jsq_a_avaler -= 1     # réponse au jqi de secours du bot : rien à transmettre ici non plus
                await bot.du_serveur(op, contenu, liaison)
                await self.reagir(op, contenu)
        except (asyncio.IncompleteReadError, ConnectionError, ValueError, OSError) as e:
            bot.log(T("sans_client.ferme", "Sans jeu : session fermée par le serveur ({e}).", e=type(e).__name__))
        finally:
            if bot.amont is liaison:
                bot.amont = None
                bot.en_jeu.clear()

    def valeurs(self, op, contenu):
        """Les valeurs qu'une règle peut reprendre dans ce qu'elle envoie : {carte}, {perso}, {case}."""
        v = {"carte": self.bot.carte, "perso": self.bot.perso or getattr(self.bot, "perso_choisi", 0), "case": self.bot.case,
             "perso_choisi": getattr(self.bot, "perso_choisi", 0)}
        if op == "jru":
            v["carte"] = proto.premier(contenu, 2, 0, self.bot.carte)
        if op == "jwi" and contenu is not None:
            # D1a-57 : la fin de séquence (BuildSequenceEnd : f1 n° d'action, f2 auteur, f3 genre) ; le jeu l'accuse par jti f2
            v["action"] = proto.premier(contenu, 1, 0, 0)
        return v

    def contenu(self, envoi, valeurs):
        pb = proto.Pb()
        for num, val in sorted((envoi.get("champs") or {}).items(), key=lambda x: int(x[0])):
            if isinstance(val, str):
                val = int(val.format(**valeurs))
            pb.var(int(num), int(val))
        return pb.fin()

    def declenche(self, regle, op, contenu):
        """Rend le délai (s) si la règle répond à ce message, sinon None."""
        quand = regle.get("quand")
        if regle.get("hors_combat") and self.bot.combat.actif:
            return None
        if quand == "jsj-du-perso":
            if op != "jsj" or proto.signe(proto.premier(contenu, 5, 0, 0)) != self.bot.perso:
                return None
            n = len(proto.empaquetes(proto.premier(contenu, 1, 2, b"")))
            return float(regle.get("delai_s", 0.3)) + float(regle.get("delai_par_case_s", 0)) * max(0, n - 1)
        if quand == "liste-des-personnages":
            if op != "kvi" or self.choix_fait:
                return None
            return regle.get("delai_s", 0)
        if regle.get("vide") and contenu:
            return None
        if quand == op:
            return regle.get("delai_s", 0)
        return None

    async def reagir(self, op, contenu):
        if op == "kvi" and self.a_creer and not self.creation_envoyee:
            # D1a-57 : un personnage à créer (personae.py) : à la liste, le jeu envoie la création (kvz) au lieu du choix
            self.creation_envoyee = True
            asyncio.get_running_loop().create_task(self.creer_personnage())
            return
        if op == "kvb":
            self.lire_creation(contenu)
            return
        if op == "kvd" and not contenu:
            self.reprise = True            # « ne t'arrête pas ici » : un combat à reprendre (FightHandler, retour en combat)
        for regle in self.regles:
            d = self.declenche(regle, op, contenu)
            if d is None:
                continue
            if regle.get("quand") == "liste-des-personnages":
                self.choix_fait = True
            asyncio.get_running_loop().create_task(self.repondre(regle, d, self.valeurs(op, contenu)))

    async def repondre(self, regle, delai, valeurs):
        try:
            if delai:
                await asyncio.sleep(float(delai))
            if regle.get("sauf_si_reprise") and self.reprise:
                return                     # D1a-57 : retour en combat : c'est kwb qui choisit, pas kvw
            for envoi in regle.get("envoyer", []):
                if envoi.get("calme_s"):
                    await self.attendre_calme(float(envoi["calme_s"]), float(envoi.get("calme_max_s", 5)))
                await self.envoyer_seul(envoi["op"], self.contenu(envoi, valeurs))
            if regle.get("journal"):
                self.bot.log("  sans jeu : " + str(regle.get("journal")).format(**valeurs))
        except (ConnectionError, ValueError, KeyError, OSError) as e:
            self.bot.log(T("sans_client.regle_ratee", "Sans jeu : règle {r} ratée ({e}).", r=regle.get("id"), e=e))

    async def attendre_calme(self, calme, maxi):
        """Attend que le serveur se taise `calme` s (le jeu répond après avoir digéré une salve)."""
        fin = time.monotonic() + maxi
        while time.monotonic() < fin and time.monotonic() - self.bot.dernier_message_serveur < calme:
            await asyncio.sleep(0.05)

    async def battement(self):
        """Les règles « toutes les N s » (le battement kqo du jeu, une fois en jeu)."""
        periodiques = [r for r in self.regles if r.get("quand") == "periodique"]
        if not periodiques:
            return
        derniers = {id(r): time.monotonic() for r in periodiques}
        try:
            while self.liaison and self.bot.amont is self.liaison:
                await asyncio.sleep(0.5)
                if not self.bot.en_jeu.is_set():
                    continue
                for r in periodiques:
                    if time.monotonic() - derniers[id(r)] >= float(r.get("periode_s", 5)):
                        derniers[id(r)] = time.monotonic()
                        await self.repondre(r, 0, self.valeurs(None, b""))
        except asyncio.CancelledError:
            pass

    # ─── D1a-57 : créer un personnage, se reconnecter ───────────────────────────────

    async def creer_personnage(self):
        """Comme l'écran de création du jeu : kvz { f1 { f1 nom, f2 tête, f3 couleurs, f4 sexe, f5, f7 classe } }
        (CharacterCreationHandler). Le serveur répond kvb vide (oui) ou kvb { f2 motif }, puis la liste (kvi)."""
        c = self.a_creer
        await asyncio.sleep(float(R("personae.creation.delai_s", 0.5)))
        classe, sexe = int(c["classe"]), int(c.get("sexe", 0))
        tete = int(R("personae.creation.tete_base", 9)) + (classe - 1) * int(R("personae.creation.tete_par_classe", 16))
        couleurs = list(R("personae.creation.couleurs", [-1, -1, -1, -1, -1]))
        corps = (proto.Pb().octets(1, c["nom"]).var(2, tete).paquet(3, couleurs).var(4, sexe)
                 .var(5, int(R("personae.creation.f5", 26))).var(7, classe))
        await self.envoyer_seul("kvz", proto.Pb().msg(1, corps).fin())
        self.bot.log(T("personae.creation", "Sans jeu : création du personnage {n} (classe {c}, sexe {s}).", n=c["nom"], c=classe, s=sexe))

    def lire_creation(self, contenu):
        motif = proto.premier(contenu, 2, 0) if contenu else None
        c, self.a_creer = self.a_creer, None
        if motif is not None or not c:
            self.creation_ratee = T("personae.creation_refusee", "création refusée par le serveur (motif {m})", m=motif)
            self.bot.log("  " + self.creation_ratee)
            return
        import sqlite3
        f = self.bot.atelier / "bases" / "world.db"
        with sqlite3.connect(f"file:{f.as_posix()}?mode=ro", uri=True, timeout=10) as w:
            r = w.execute("select Id from Characters where Name=?", (c["nom"],)).fetchone()
        if r:
            self.bot.perso_choisi, self.bot.perso_nom = r[0], c["nom"]
            self.choix_fait = False        # la liste qui suit (kvi) choisit le nouveau, comme le jeu
            self.bot.log(T("personae.cree", "Personnage {n} créé ({i}).", n=c["nom"], i=r[0]))

    async def reconnecter(self, creer=None, pause=0.0):
        """Ferme la session et en ouvre une neuve (personnage choisi : bot.perso_choisi, ou `creer`)."""
        bot = self.bot
        self.fermer()
        bot.en_jeu.clear()
        bot.amont = None
        self.liaison, self.taches = None, []
        self.choix_fait, self.reprise = False, False
        self.a_creer, self.creation_envoyee, self.creation_ratee = creer, False, ""
        # le personnage d'un joueur a pour id de combat son n° de personnage (le jss qui le dit ne vient pas en combat)
        bot.perso, bot.carte, bot.case = bot.perso_choisi, 0, -1
        bot.combat.remettre()
        await asyncio.sleep(max(float(pause), float(R("personae.pause_reconnexion_s", 0.5))))
        await self.connecter()

    def fermer(self):
        for t in self.taches:
            t.cancel()
        if self.liaison:
            try:
                self.liaison["sw"].close()
            except Exception:
                pass
