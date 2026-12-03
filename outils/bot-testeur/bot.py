"""Bot testeur d'Astresang : un proxy entre le jeu et une COPIE du serveur, qui joue à la place
d'un testeur. Mode d'emploi : LISEZ-MOI.md (même dossier).

    python bot.py --atelier <atelier>

Il fait tout seul, sans souris : session de lancement créée dans la copie des bases, serveur de
la copie démarré si besoin, jeu lancé avec ses ports, choix du serveur et du personnage. Puis il
écoute ses ordres sur la porte de contrôle (une ligne par connexion TCP, voir ordre.py).
À lancer DANS LE BUREAU SÉPARÉ : le serveur et le jeu qu'il démarre y restent (pas de son).
"""
import argparse
import asyncio
import datetime as dt
import http.server
import json
import os
import secrets
import sqlite3
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
from pathlib import Path

import campagne
import carte
import combat
import config
import personae
import protections
import proto
import sans_client
import scenarios
from config import R, T

ICI = Path(__file__).resolve().parent
VRAIES_BASES = Path(R("chemins.vraies_bases", str(config.RACINE_DEPOT / "bases"))).resolve()

# Rôles du serveur (Astresang.Contract/Roles.cs) : 4 = GameMaster (.teleport, .oficios, .level),
# 5 = Administrador (.item, pour la clé d'un donjon). Donné au compte d'essai DANS LA COPIE seulement.
ROLE_BOT = int(R("compte.role", 5))

# D1b-45 : les gestes envers un autre joueur (Bot.ordre_a_deux).
ORDRES_A_DEUX = ("inviter", "accepter-groupe", "groupe", "defier", "accepter-defi", "combat-resultat", "chats",
                 "jouer-combat")   # D1a-76 : entrer dans le combat du groupe et y jouer


class Bot:
    def __init__(self, args):
        self.args = args
        self.atelier = Path(args.atelier).resolve()
        self.client = Path(args.client).resolve() if args.client else self.atelier.parent / R("chemins.client_a_cote_de_l_atelier", "Cliente 3.6.10.11")
        bases = self.atelier / "bases"
        if bases.resolve() == VRAIES_BASES or not (bases / "auth.db").exists():
            raise SystemExit(f"Refusé : {bases} n'est pas une copie des bases (règle 19).")
        inst = json.loads((self.atelier / "instancia.json").read_text("utf-8-sig"))
        self.instance_nom = inst.get("nombre", "")
        d = int(inst.get("desfase", 0))
        p = inst.get("puertos", {})
        # D1b-45 : un second bot sur le même atelier (--second) a son propre nom (ports-<atelier>-b.json,
        # ordre.py --bot <atelier>-b) et ses ports décalés de --decalage (50) : proxy, relais, Zaap, contrôle.
        self.nom = inst.get("nombre", "bot") + (args.suffixe or "")
        dec = args.decalage or 0
        self.p_haapi = int(p.get("haapi", R("ports.haapi_defaut", 8888) + d))
        self.p_zaap = int(p.get("zaap", R("ports.zaap_defaut", 15881) + d))
        self.p_jeu = int(p.get("juego", R("ports.jeu_defaut", 5555) + d))
        self.p_proxy = args.port_proxy or self.p_jeu + R("ports.proxy_plus", 5) + dec
        self.p_relais = self.p_haapi + R("ports.relais_plus", 5) + dec
        self.p_zaap_bot = self.p_zaap + R("ports.zaap_plus", 5) + dec
        self.p_controle = args.port_controle or self.p_jeu + R("ports.controle_plus", 35) + dec
        # D1a-56 : le terminal TLS de la copie (liaison « tls » du mode sans jeu)
        self.p_tls = int(p.get("tls", R("ports.tls_defaut", 7443) + d))
        # D1a-56 : le moteur. « avec-jeu » : le proxy et le vrai jeu ; « sans-jeu » : le bot parle seul au serveur.
        self.moteur = "sans-jeu" if args.sans_client else "avec-jeu"
        self.client_sans_ecran = None
        self.dernier_message_serveur = time.monotonic()

        jour = dt.datetime.now().strftime("%Y-%m-%d_%H-%M-%S")
        self.sorties = Path(args.sorties) if args.sorties else ICI   # --sorties : lecteur E: plein (D1a-53)
        if args.suffixe:
            jour += args.suffixe        # D1a-89 : plusieurs bots du même atelier lancés à la même seconde
        self.journaux = self.sorties / R("chemins.journaux", "journaux") / jour
        self.journaux.mkdir(parents=True, exist_ok=True)
        self._log = open(self.journaux / "bot.log", "a", encoding="utf-8")
        self._trafic = open(self.journaux / "trafic.log", "a", encoding="utf-8", buffering=1)
        self.dernier_message_client = time.monotonic()
        self.monde = carte.Monde(self.atelier)
        self.combat = combat.Combat(self)

        # ce que le bot sait de la partie
        self.carte = 0
        self.case = -1
        self.perso = 0
        self.elements = {}          # élément -> {type, actifs, inactifs, case, etat}
        self.acteurs = {}           # id -> case (joueurs, PNJ, monstres)
        self.groupes = {}           # id (négatif) -> {monstres, chef}  groupes de monstres de la carte
        self.pnj = {}               # id (négatif) -> modèle de PNJ
        self.dialogue = None        # dernière question d'un PNJ : (message, [réponses])
        self.vie, self.vie_max = 0, 0   # lues à l'entrée en combat (kuq) et pendant (jxw)
        self.en_jeu = asyncio.Event()
        self.evenements = asyncio.Queue()
        self.messages = []          # derniers textes du serveur (commandes, avertissements)
        self.amont = None           # connexion au serveur de la session de jeu
        self.cible_suivante = None  # (hôte, port) où envoyer la prochaine connexion du jeu (D1b-04)
        self.verrou_amont = asyncio.Lock()
        # D1b-45 (deux bots) : ce que le serveur a envoyé, gardé à part de la file d'événements que
        # les scénarios vident : invitations de groupe (ijz), défis (hqc, hpv), lignes de chat (kti), groupe (ing, ink).
        self.invitations, self.defis, self.reponses_defi, self.chats, self.groupe = [], [], [], [], []
        self.tache_combat = None
        self.jsq_a_avaler = 0
        self.scenario = None
        self.etat_scenario = {}
        self.dofus = None
        self.serveur = None
        # D1a-55 : marche confirmée par le serveur (jsj du personnage) et registre d'un cas de campagne
        # (objets reçus, textes du serveur) pour juger ses attendus.
        self.marche_vue = asyncio.Event()
        self.registre = None
        # D1a-57 : le personnage en jeu (personae.py) et le joueur pressé (gestes sans attendre le serveur)
        self.persona = ("admin", None)
        self.presse = False

    # ─── journal ────────────────────────────────────────────────────────────────────

    def log(self, texte):
        ligne = f"{dt.datetime.now():%H:%M:%S.%f}"[:-3] + " " + texte
        # D1a-51 : sans console, « → » levait une erreur en plein tour de combat (cp1252).
        print(ligne.encode(sys.stdout.encoding or "utf-8", "replace").decode(sys.stdout.encoding or "utf-8"), flush=True)
        self._log.write(ligne + "\n")
        self._log.flush()
        if self.scenario and self.scenario.get("log"):
            self.scenario["log"].write(ligne + "\n")
            self.scenario["log"].flush()

    def trafic(self, sens, trame, op, injecte=False, marque=None):
        # D1a-56 : « SEUL » = ce que le moteur sans jeu envoie à la place du jeu (sans_client.envoie_seul)
        ligne = f"{dt.datetime.now():%H:%M:%S.%f}"[:-3] + f" {sens} {op or '-'} {len(trame)}" + (" BOT" if injecte else "") \
            + (f" {marque}" if marque else "")
        self._trafic.write(ligne + "\n")
        if self.scenario and self.scenario.get("trafic"):
            self.scenario["trafic"].write(ligne + "\n")

    # ─── préparation : compte de la copie, serveur, lancement ───────────────────────

    def preparer_compte(self):
        """Donne au compte d'essai, DANS LA COPIE, le rôle du bot et une session de lancement neuve."""
        jeton = secrets.token_hex(32)
        with sqlite3.connect(self.atelier / "bases" / "auth.db") as c:
            r = c.execute("select Id, Role from Accounts where Nickname=?", (self.args.compte,)).fetchone()
            if not r and self.args.creer:
                r = self.creer_compte(c)
            if not r:
                raise SystemExit(f"Compte « {self.args.compte} » absent de la copie (--creer pour le faire d'après « Testeur »).")
            c.execute("update Accounts set Role=max(Role, ?), LauncherToken=? where Id=?", (ROLE_BOT, jeton, r[0]))
            # L'étiquette « compte de test » (D1a-30) : épargné par la coupure pour paquets impossibles,
            # sauf --vrai-joueur. La colonne peut manquer tant que le serveur de la copie n'a pas démarré.
            if "CompteTest" not in [l[1] for l in c.execute("pragma table_info(Accounts)")]:
                c.execute("alter table Accounts add column CompteTest integer not null default 0")
            c.execute("update Accounts set CompteTest=? where Id=?", (0 if self.args.vrai_joueur else 1, r[0]))
        with sqlite3.connect(f"file:{(self.atelier / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True) as c:
            perso = c.execute("select Id, Name from Characters where AccountId=? order by Id", (r[0],)).fetchone()
        if not perso:
            raise SystemExit(f"Le compte « {self.args.compte} » n'a pas de personnage dans la copie.")
        self.compte_id, self.perso_choisi, self.perso_nom = r[0], perso[0], perso[1]
        self.perso_depart = perso[0]          # D1a-57 : le personnage « admin » (personae.py)
        self.log(f"Compte {self.args.compte} (copie) : rôle >= {ROLE_BOT}, personnage {self.perso_nom} ({self.perso_choisi}).")
        return jeton

    def creer_compte(self, c):
        """D1b-45 : le compte du second bot, DANS LA COPIE seulement : une ligne de compte recopiée de
        « Testeur » (même mot de passe chiffré, autre nom), et son personnage recopié du premier
        personnage de Testeur (même carte, même classe, sa barre de sorts), nommé --perso-nom."""
        cols = [l[1] for l in c.execute("pragma table_info(Accounts)")]
        modele = c.execute("select * from Accounts where Nickname=?", (R("compte.modele_a_recopier", "Testeur"),)).fetchone()
        if not modele:
            return None
        ligne = dict(zip(cols, modele))
        nouvel = c.execute("select max(Id) + 1 from Accounts").fetchone()[0]
        ligne.update({"Id": nouvel, "Login": self.args.compte.lower(), "Nickname": self.args.compte,
                      "GameToken": None, "LauncherToken": None})
        for k in ("Email", "EmailCanonique", "EmailRessemblance", "PseudoCanon"):
            if k in ligne and ligne[k]:
                ligne[k] = f"{self.args.compte.lower()}.{ligne[k]}" if k != "PseudoCanon" else self.args.compte.lower()
        c.execute(f"insert into Accounts ({','.join(cols)}) values ({','.join('?' * len(cols))})", [ligne[k] for k in cols])
        with sqlite3.connect(self.atelier / "bases" / "world.db") as w:
            pcols = [l[1] for l in w.execute("pragma table_info(Characters)")]
            p = w.execute("select * from Characters where AccountId=? order by Id", (modele[cols.index("Id")],)).fetchone()
            if p:
                perso = dict(zip(pcols, p))
                ancien = perso["Id"]
                perso.update({"Id": w.execute("select max(Id) + 1 from Characters").fetchone()[0],
                              "AccountId": nouvel, "Name": self.args.perso_nom})
                w.execute(f"insert into Characters ({','.join(pcols)}) values ({','.join('?' * len(pcols))})",
                          [perso[k] for k in pcols])
                bcols = [l[1] for l in w.execute("pragma table_info(CharacterSpellBar)")]
                for b in w.execute("select * from CharacterSpellBar where CharacterId=?", (ancien,)).fetchall():
                    b = dict(zip(bcols, b))
                    b["CharacterId"] = perso["Id"]
                    if "Id" in b:
                        b["Id"] = None
                    w.execute(f"insert into CharacterSpellBar ({','.join(bcols)}) values ({','.join('?' * len(bcols))})",
                              [b[k] for k in bcols])
        self.log(f"Compte {self.args.compte} créé dans la copie (d'après Testeur), personnage {self.args.perso_nom}.")
        return (nouvel, ligne.get("Role", 1))

    def api(self, verbe, corps=None, delai=None):
        delai = delai or R("delais.api_s", 5)
        req = urllib.request.Request(f"http://127.0.0.1:{self.p_haapi}/api/{verbe}",
                                     data=json.dumps(corps or {}).encode(), method="POST",
                                     headers={"Content-Type": "application/json"})
        with urllib.request.urlopen(req, timeout=delai) as r:
            return json.loads(r.read().decode("utf-8") or "{}")

    def serveur_vivant(self):
        try:
            self.api("estado", delai=2)
            return True
        except Exception:
            return False

    def demarrer_serveur(self):
        if self.serveur_vivant():
            self.log(f"Serveur de la copie déjà là (HAAPI {self.p_haapi}).")
            return
        exe = self.atelier / "Astresang Server.exe"
        fin = time.time() + R("delais.demarrage_serveur_s", 240)
        # D1a-56 (règle dure du 17/11) : le bot ne lance plus le serveur ; on le lance par le bureau séparé
        # (l'outil de bureau séparé). Repli = ne rien lancer, attendre qu'il réponde. « serveur.lancer_par_le_bot »
        # à true remet l'ancien comportement (à n'utiliser que si le bot tourne lui-même dans le bureau séparé).
        if R("serveur.lancer_par_le_bot", False):
            self.log(f"Démarrage du serveur de la copie : {exe}")
            self.serveur = subprocess.Popen([str(exe)], cwd=self.atelier, stdin=subprocess.DEVNULL)
        else:
            self.log(T("serveur.attente", "Serveur de la copie absent : lance-le par le bureau séparé ({exe}) ; j'attends qu'il réponde.", exe=exe))
        while time.time() < fin:
            if self.serveur_vivant():
                self.log("Serveur prêt.")
                return
            time.sleep(1)
        raise SystemExit(T("serveur.absent", "Le serveur de la copie ne répond pas (HAAPI {port}).", port=self.p_haapi))

    def lancer_jeu(self, jeton):
        r = self.api("lanzamiento", {"token": jeton, "idioma": self.args.langue}, delai=R("delais.api_lancement_s", 15))
        if not r.get("bien"):
            # D1a-57 : écrit aussi au journal (sinon seulement dans la console, qui se ferme) ; « cuenta-ya-abierta » :
            # le lancement d'avant n'est oublié qu'après 5 min sans signe de vie (ClientLaunchRegistry)
            self.log(f"Lancement refusé par le serveur : {r.get('motivo')}")
            raise SystemExit(f"Lancement refusé par le serveur : {r.get('motivo')}")
        exe = self.client / "Dofus.exe"
        a = self.args
        arguments = [
            "-force-d3d11", "-screen-fullscreen", "0", "-screen-width", str(a.largeur), "-screen-height", str(a.hauteur),
            "--melonloader.hideconsole", "--melonloader.disablestartscreen",
            "--port", str(self.p_zaap_bot), "--gameName", "dofus", "--gameRelease", "dofus3",
            "--instanceId", str(r["instancia"]), "--hash", r["hash"], "--canLogin", "true",
            "--langCode", a.langue, "--autoConnectType", "1", "--connectionPort", str(self.p_proxy)]
        env = dict(os.environ)
        env.update({"ZAAP_PORT": str(self.p_zaap_bot), "ASTRESANG_HAAPI_PORT": str(self.p_relais),
                    "ASTRESANG_GAME_PORT": str(self.p_proxy), "ZAAP_HASH": r["hash"], "ZAAP_GAME": "dofus",
                    "ZAAP_RELEASE": "dofus3", "ZAAP_INSTANCE_ID": str(r["instancia"]), "ZAAP_CAN_AUTH": "true",
                    "ASTRESANG_ACCOUNT_ROLE": str(r.get("rol", 1))})
        # La clé du serveur de la copie (D1a-28) : sans elle, le mod refuse le chat.
        env["ASTRESANG_TLS_PIN"] = self.empreinte_tls()
        # D1a-79 : le nom du bot (atelier + suffixe) dans le titre de la fenêtre du jeu (patch EtatFenetresTitre du mod)
        variable = R("jeu.titre.variable", "ASTRESANG_TITRE_COPIE")
        if variable and R("jeu.titre.actif", True):
            env[variable] = R("jeu.titre.copie", "{nom}").format(nom=self.nom)
        self.dofus =subprocess.Popen([str(exe)] + arguments, cwd=self.client, env=env, stdin=subprocess.DEVNULL)
        self.log(f"Jeu lancé (pid {self.dofus.pid}), il parle au bot sur {self.p_proxy}, le bot au serveur sur {self.p_jeu}.")

    def reconnaitre_le_personnage(self):
        """D1a-57 : avec le jeu, c'est le jeu qui choisit le personnage (le dernier joué du compte) : le bot lit lequel
        dans la copie, pour jouer les cas de ce personnage (admin, ou admin:<classe> si c'est un autre que le premier)."""
        if self.moteur != "avec-jeu" or not self.perso or self.perso == self.perso_choisi:
            return
        with sqlite3.connect(f"file:{(self.atelier / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True) as c:
            r = c.execute("select Name, Breed from Characters where Id=?", (self.perso,)).fetchone()
        if r:
            self.perso_choisi, self.perso_nom = self.perso, r[0]
            self.persona = ("admin", r[1]) if self.perso != getattr(self, "perso_depart", 0) else ("admin", None)
            self.log(f"Le jeu a choisi {r[0]} ({self.perso}) : cas « admin:{r[1]} » joués avec le jeu.")

    # ─── D1a-76 : changer de personnage avec le jeu (comme un joueur qui quitte et relance) ─────────

    async def fermer_le_jeu(self):
        """Ferme le jeu qu'il a lancé, attend la fin de la session, et dit au serveur que ce lancement est fini
        (/api/fin-de-lanzamiento, ce que fait le launcher quand le jeu se ferme : sinon « cuenta-ya-abierta » 5 min)."""
        if self.dofus and self.dofus.poll() is None:
            self.dofus.terminate()
            try:
                await asyncio.to_thread(self.dofus.wait, R("delais.fermeture_jeu_s", 20))
            except subprocess.TimeoutExpired:
                self.dofus.kill()
        fin = time.monotonic() + R("delais.session_fermee_s", 10)
        while self.amont is not None and time.monotonic() < fin:
            await asyncio.sleep(0.2)
        try:
            await asyncio.to_thread(self.api, "fin-de-lanzamiento", {"token": self.jeton})
        except Exception as e:
            self.log(T("relance.fin_ratee", "Fin de lancement non dite au serveur ({e}).", e=f"{type(e).__name__}: {e}"))
        self.en_jeu.clear()
        self.combat.remettre()
        self.carte, self.case, self.perso = 0, -1, 0
        self.log(T("relance.ferme", "Jeu fermé pour changer de personnage."))

    def liste_reduite(self, trame, contenu, perso):
        """La liste des personnages (kvi { f1 (rep) { f1 détails, f2 id } }) réduite au seul personnage `perso`,
        enveloppe gardée (racine, id de réponse). Personnage absent : la liste reste entière."""
        garde = [v for n, t, v in proto.champs(contenu) if n == 1 and t == 2 and proto.premier(v, 2, 0) == perso]
        if not garde:
            self.log(T("relance.liste_sans_perso", "Liste des personnages : {p} absent, liste laissée entière.", p=perso))
            return trame, contenu
        nouveau = proto.Pb()
        for g in garde:
            nouveau.octets(1, g)
        for n, t, v in proto.champs(contenu):
            if n != 1:
                nouveau.octets(n, v) if t == 2 else nouveau.var(n, v)
        nouveau = nouveau.fin()

        def refaire(buf, profondeur):
            out = proto.Pb()
            for n, t, v in proto.champs(buf):
                if t == 2 and profondeur == 0 and n in (1, 2, 3):
                    out.octets(n, refaire(v, 1))
                elif t == 2 and profondeur == 1 and n == 1:
                    out.octets(n, refaire(v, 2))
                elif t == 2 and profondeur == 2 and n == 2:
                    out.octets(n, nouveau)
                elif t == 2:
                    out.octets(n, v)
                elif t == 0:
                    out.var(n, v)
                else:
                    raise ValueError("champ fixe dans l'enveloppe")
            return out.fin()
        self.log(T("relance.liste_reduite", "Liste des personnages montrée au jeu : seulement {p}.", p=perso))
        return refaire(trame, 0), nouveau

    async def relancer_le_jeu(self, jeton):
        """Relance le jeu (même copie, même bureau que le bot) avec une session de lancement neuve ; il choisit seul le
        dernier personnage joué du compte (LastConnection), comme au premier lancement. Rend True une fois en jeu."""
        self.jeton = jeton
        self.en_jeu.clear()
        await asyncio.to_thread(self.lancer_jeu, jeton)
        try:
            await asyncio.wait_for(self.en_jeu.wait(), R("delais.relance_jeu_s", 300))
        except asyncio.TimeoutError:
            return False
        await asyncio.sleep(R("delais.apres_relance_s", 3))
        return True

    def empreinte_tls(self):
        """L'empreinte de la clé du serveur de la copie, écrite par lui pour le launcher (D1a-28)."""
        fichier = Path(os.environ["APPDATA"]) / R("chemins.empreinte_tls", "Astresang/tls-{instance}.empreinte").format(instance=self.instance_nom)
        return fichier.read_text("utf-8").strip() if fichier.exists() else ""

    def delai(self, cle, repli):
        """D1a-56 : un délai de reglages.json (« delais.<cle> ») ; en mode sans jeu, « sans_client.delais.<cle> » passe devant.
        D1a-57 : le joueur pressé (personae) n'attend pas : « personae.presse.delais » passe devant tout."""
        if self.presse:
            v = R(f"personae.presse.delais.{cle}")
            if v is not None:
                return v
        if self.moteur == "sans-jeu":
            v = R(f"sans_client.delais.{cle}")
            if v is not None:
                return v
        return R(f"delais.{cle}", repli)

    def demarrer_relais(self):
        """Relais HTTP devant le HAAPI du serveur. La configuration du jeu (config/dofus3.json)
        y donne l'adresse du serveur de connexion (« connectionHosts », « login.ports ») : le relais
        la remplace par celle du bot, sinon le jeu irait droit au serveur. Le reste passe tel quel."""
        bot = self

        class Relais(http.server.BaseHTTPRequestHandler):
            def _passer(self):
                n = int(self.headers.get("Content-Length") or 0)
                corps = self.rfile.read(n) if n else None
                entetes = {k: v for k, v in self.headers.items() if k.lower() not in ("host", "content-length", "connection")}
                req = urllib.request.Request(f"http://127.0.0.1:{bot.p_haapi}{self.path}", data=corps,
                                             method=self.command, headers=entetes)
                try:
                    with urllib.request.urlopen(req, timeout=R("delais.relais_http_s", 30)) as r:
                        code, rentetes, donnees = r.status, r.getheaders(), r.read()
                except urllib.error.HTTPError as e:
                    code, rentetes, donnees = e.code, e.headers.items(), e.read()
                if "dofus3.json" in self.path:
                    avant = donnees
                    donnees = (donnees.replace(f"127.0.0.1:{bot.p_jeu}".encode(), f"127.0.0.1:{bot.p_proxy}".encode())
                               .replace(f"[{bot.p_jeu}]".encode(), f"[{bot.p_proxy}]".encode()))
                    bot.log(f"Configuration du jeu relayée : port {bot.p_jeu} -> {bot.p_proxy}"
                            + ("" if donnees != avant else " (RIEN À REMPLACER)"))
                self.send_response(code)
                for k, v in rentetes:
                    if k.lower() not in ("content-length", "transfer-encoding", "connection"):
                        self.send_header(k, v)
                self.send_header("Content-Length", str(len(donnees)))
                self.end_headers()
                self.wfile.write(donnees)

            do_GET = do_POST = do_PUT = do_DELETE = _passer

            def log_message(self, *a):
                pass

        srv = http.server.ThreadingHTTPServer(("127.0.0.1", self.p_relais), Relais)
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        self.log(f"Relais HTTP sur {self.p_relais} devant le HAAPI {self.p_haapi}.")

    async def connexion_zaap(self, cr, cw):
        """Relais du Zaap (Thrift, le « launcher » vu du jeu). Le serveur répond « 0 » au réglage
        autoConnectType ; le bot répond --connexion-auto à la place, et c'est alors le jeu lui-même
        qui choisit le serveur et le personnage, une fois chargé (choisir à sa place pendant son
        chargement le fige sur l'écran de chargement)."""
        sr, sw = await asyncio.open_connection("127.0.0.1", self.p_zaap)
        attendu = {"ac": False}
        motif = b"\x0b\x00\x00\x00\x00\x00\x01"   # réponse Thrift : champ 0, chaîne de 1 caractère
        reponse = bytearray()

        async def pomper(r, w, sens):
            try:
                while True:
                    bloc = await r.read(65536)
                    if not bloc:
                        break
                    if self.args.debug_zaap:
                        self.log(f"Zaap {sens} {bloc[:200].hex()}")
                    if sens == ">" and b"autoConnectType" in bloc:
                        attendu["ac"] = True
                        reponse.clear()
                    elif sens == "<" and attendu["ac"]:
                        # Le serveur écrit sa réponse champ par champ, en morceaux de quelques
                        # octets : on la regroupe jusqu'à voir la valeur, puis on la réécrit.
                        reponse.extend(bloc)
                        i = reponse.find(motif)
                        exception = reponse.startswith(b"\x80\x01\x00\x03")
                        if not exception and (i < 0 or len(reponse) <= i + len(motif)) and len(reponse) < 400:
                            continue
                        attendu["ac"] = False
                        bloc = bytes(reponse)
                        if i >= 0 and not exception and self.args.auto:
                            v = i + len(motif)
                            bloc = bloc[:v] + str(self.args.connexion_auto)[:1].encode() + bloc[v + 1:]
                            self.log(f"Zaap : connexion automatique du jeu : {chr(reponse[v])} -> {self.args.connexion_auto}.")
                    w.write(bloc)
                    await w.drain()
            except ConnectionError:
                pass
            finally:
                w.close()

        await asyncio.gather(pomper(cr, sw, ">"), pomper(sr, cw, "<"))

    # ─── le proxy ───────────────────────────────────────────────────────────────────

    async def connexion_client(self, cr, cw):
        # D1b-04 (deux mondes) : après le choix d'un serveur, la connexion suivante va là où le
        # serveur renvoyait le jeu (le monde de test a son propre port), pas toujours au port de la copie.
        hote, port = self.cible_suivante or ("127.0.0.1", self.p_jeu)
        self.cible_suivante = None
        try:
            sr, sw = await asyncio.open_connection(hote, port)
            if port != self.p_jeu:
                self.log(f"Connexion vers le serveur choisi : {hote}:{port} (pas la copie, {self.p_jeu}).")
        except OSError as e:
            self.log(f"Serveur injoignable sur {hote}:{port} : {e}")
            cw.close()
            return
        liaison = {"sr": sr, "sw": sw, "cw": cw, "jeu": False, "verrou_c": asyncio.Lock()}
        self.log("Le jeu ouvre une connexion.")

        async def montant():
            try:
                while True:
                    t = await proto.lire_trame(cr)
                    racine, op, contenu = proto.ouvrir(t)
                    if op:
                        liaison["jeu"] = True
                    self.trafic("C>S", t, op)
                    self.dernier_message_client = time.monotonic()
                    # D1a-82 tour 4 : aussi pendant les gestes d'un cas (combat de quête lancé en parlant, sans
                    # geste « combat ») : le jeu passait chaque tour 15 ms après « à toi » (jyj), le bot ne voyait
                    # plus son tour (« le tour du joueur ne vient pas », grands combats à vagues)
                    pendant_cas = (self.registre is not None and R("combat.retenir_jxy_du_jeu_pendant_un_cas", True)
                                   and time.monotonic() - getattr(self.combat, "jyj_t", 0) < R("combat.jxy_du_jeu_s", 0.5))
                    if (op == "jxy" and self.combat.actif and self.combat.tour_de == self.perso
                            and (self.combat.pilote or pendant_cas) and not self.args.laisser_passer):
                        # Le jeu passe seul le tour du joueur au début d'un tour (vu le 29/10 après un
                        # tour où tous les PA et PM ont été dépensés) : le bot joue, il garde la main.
                        self.combat.jxy_du_jeu += 1
                        self.log("  combat : « fin de tour » envoyé par le jeu lui-même au début du tour : retenu")
                        continue
                    async with self.verrou_amont if liaison is self.amont else asyncio.Lock():
                        sw.write(proto.trame(t))
                        await sw.drain()
            except (asyncio.IncompleteReadError, ConnectionError, ValueError):
                pass
            finally:
                sw.close()

        async def descendant():
            try:
                while True:
                    t = await proto.lire_trame(sr)
                    racine, op, contenu = proto.ouvrir(t)
                    self.trafic("S>C", t, op)
                    if op is None:
                        t = self.phase_connexion(t, liaison)
                        if t is None:
                            continue
                    else:
                        if self.amont is not liaison:
                            self.amont = liaison
                        if op == "jsq" and racine == 3 and self.jsq_a_avaler > 0:
                            self.jsq_a_avaler -= 1
                            continue
                        if op == "kvi" and getattr(self, "kvi_seul", None):
                            # D1a-76 : relance pour changer de personnage : le jeu reprend seul un personnage de la
                            # liste (pas forcément le dernier joué) ; on ne lui montre que celui voulu
                            t, contenu = self.liste_reduite(t, contenu, self.kvi_seul)
                        await self.du_serveur(op, contenu, liaison)
                    async with liaison["verrou_c"]:
                        cw.write(proto.trame(t))
                        await cw.drain()
            except (asyncio.IncompleteReadError, ConnectionError, ValueError):
                pass
            finally:
                cw.close()
                if self.amont is liaison:
                    self.amont = None
                    self.en_jeu.clear()
                    self.log("Session de jeu fermée.")

        await asyncio.gather(montant(), descendant())

    def phase_connexion(self, t, liaison):
        """Connexion (sans enveloppe) : choix du serveur automatique, adresse du jeu réécrite."""
        try:
            res = proto.premier(t, 2, 2)
            if res is None:
                return t
            choisi = proto.premier(res, 4, 2)
            if choisi is not None:
                info = proto.premier(choisi, 1, 2)
                ports = proto.empaquetes(proto.premier(info, 3, 2, b""))
                nouvelle = proto.Pb()
                for n, ty, v in proto.champs(info):
                    if n == 3:
                        nouvelle.paquet(3, [self.p_proxy for _ in ports])
                    elif ty == 0:
                        nouvelle.var(n, v)
                    else:
                        nouvelle.octets(n, v)
                nres = proto.Pb()
                for n, ty, v in proto.champs(res):
                    if n == 4:
                        nres.msg(4, proto.Pb().msg(1, nouvelle))
                    elif ty == 0:
                        nres.var(n, v)
                    else:
                        nres.octets(n, v)
                hote = proto.premier(info, 2, 2, b"127.0.0.1").decode("utf-8", "replace") or "127.0.0.1"
                if ports:
                    self.cible_suivante = (hote, ports[0])   # D1b-04 : la suite va au serveur choisi
                self.log(f"Serveur choisi : le jeu est renvoyé vers le bot ({hote} {ports} -> {self.p_proxy}).")
                return proto.Pb().msg(2, nres).fin()
            resultat = proto.premier(res, 3, 2)
            if resultat is not None and proto.premier(resultat, 1, 2) is not None and self.args.choix_force:
                # Authentification acceptée : le bot choisit le serveur à la place du joueur.
                choix = proto.Pb().msg(1, proto.Pb().msg(4, proto.Pb().var(1, self.args.serveur))).fin()
                asyncio.get_running_loop().create_task(self._envoyer_brut(liaison, choix, delai=1.5))
                self.log(f"Authentification acceptée ; choix du serveur {self.args.serveur} dans 1,5 s.")
        except ValueError:
            pass
        return t

    async def _envoyer_brut(self, liaison, contenu, delai=0):
        await asyncio.sleep(delai)
        self.trafic("C>S", contenu, None, injecte=True)
        liaison["sw"].write(proto.trame(contenu))
        await liaison["sw"].drain()

    async def envoyer(self, op, contenu=b""):
        if not self.amont:
            raise RuntimeError("pas de session de jeu")
        if op == "jxy" and self.combat.actif and R("combat.jxy_hors_tour", "retenir") == "retenir" and not self.combat.peut_passer():
            # D1a-82 tour 4 : une « fin de tour » envoyée juste après que le tour est fini (sort refusé, minuteur) :
            # le serveur finit alors le tour de celui qui joue (un monstre), voir essais\tour2-defauts.md
            self.log(T("combat.jxy_hors_tour", "  combat : « fin de tour » du bot hors de son tour (tour de {q}) : pas envoyée",
                       q=self.combat.tour_de))
            return
        t = proto.du_client(op, contenu)
        self.trafic("C>S", t, op, injecte=True)
        async with self.verrou_amont:
            self.amont["sw"].write(proto.trame(t))
            await self.amont["sw"].drain()

    # ─── ce que dit le serveur ──────────────────────────────────────────────────────

    async def du_serveur(self, op, c, liaison):
        try:
            self.combat.recevoir(op, c)
            protections.recevoir(self, op, c)       # D1a-89 : code PIN, alerte d'agression
            if op in R("campagne.ops_evenements", ["hng"]):     # D1a-64 : réponses attendues par un geste (variante : hng)
                self.evenements.put_nowait((op, c))
            if op == "kvi":
                self.amont = liaison
            if op == "kvi" and self.args.choix_force:
                # Le jeu charge alors l'écran des personnages ; choisir trop tôt (1,5 s) le bloque
                # sur l'écran de chargement. On attend qu'il ait fini de parler (krt, kvc, krv),
                # puis une pause de joueur.
                self.log(f"Liste des personnages reçue ; le bot choisira {self.perso_nom} "
                         f"{self.args.pause_perso} s après la fin des messages du jeu.")
                self.amont = liaison
                self.dernier_message_client = time.monotonic()
                asyncio.get_running_loop().create_task(self._choisir_perso())
            elif op == "jru":
                self.carte = proto.premier(c, 2, 0, 0)
                self.elements, self.acteurs, self.groupes, self.pnj = {}, {}, {}, {}
                self.en_jeu.clear()
                self.evenements.put_nowait(("carte", self.carte))
            elif op == "jsn":     # D1a-57 : un acteur ajouté (groupe posé par .monstre, joueur qui arrive) : f1 { acteur }
                for a in proto.tous(c, 1, 2):
                    self.lire_acteur(a)
                self.evenements.put_nowait(("jsn",))
            elif op == "jss":
                self.lire_jss(c)
                self.en_jeu.set()
                self.evenements.put_nowait(("jss", self.carte))
            elif op == "jsj":
                cases = proto.empaquetes(proto.premier(c, 1, 2, b""))
                qui = proto.signe(proto.premier(c, 5, 0, 0))
                if cases:
                    self.acteurs[qui] = cases[-1] & 0xFFF
                    if qui == self.perso:
                        self.case = cases[-1] & 0xFFF
                        self.marche_vue.set()
            elif op == "iwf":
                e = proto.premier(c, 1, 2, b"")
                el = proto.premier(e, 3, 0, 0)
                etat = proto.premier(e, 4, 0, 0)
                if el in self.elements:
                    self.elements[el]["etat"] = etat
                self.evenements.put_nowait(("iwf", el, etat))
            elif op == "iwm":
                self.lire_declaration(c)
            elif op == "iwn":   # geste de récolte : f2 élément (l'iwn d'un zaap n'a pas de f3)
                self.evenements.put_nowait(("iwn", proto.premier(c, 2, 0, 0), proto.premier(c, 3, 0, 0)))
            elif op == "iwi":
                self.evenements.put_nowait(("iwi", proto.premier(c, 1, 0, 0)))
            elif op == "itn":
                self.evenements.put_nowait(("itn", proto.premier(c, 1, 0, 0), proto.premier(c, 2, 0, 0)))
                if self.registre is not None:
                    self.registre["objets"].append((proto.premier(c, 1, 0, 0), proto.premier(c, 2, 0, 0)))
            elif op == "ios":     # question d'un PNJ : f1 message, f2 { f1 réponse }
                self.dialogue = (proto.premier(c, 1, 0, 0), [proto.premier(r, 1, 0, 0) for r in proto.tous(c, 2, 2)])
                self.evenements.put_nowait(("ios",) + self.dialogue)
            elif op == "jsq":     # « vas-y » du serveur (passage, attaque)
                self.evenements.put_nowait(("jsq",))
            elif op == "hjj":     # liste des destinations d'un zaap ou d'un zaapi
                self.evenements.put_nowait(("hjj",))
            elif op == "kld":     # dialogue fermé
                self.dialogue = None
                self.evenements.put_nowait(("kld",))
            elif op == "ijz":     # invitation de groupe : f1 invité, f2 hôte, f5 groupe, f7 nom de l'hôte
                inv = {"groupe": proto.premier(c, 5, 0, 0), "hote": proto.premier(c, 2, 0, 0),
                       "nom": proto.premier(c, 7, 2, b"").decode("utf-8", "replace"), "t": time.time()}
                self.invitations.append(inv)
                self.log(f"Invitation de groupe : {inv['nom']} (groupe {inv['groupe']}).")
            elif op in ("ing", "ink"):   # le groupe entier (ing) ou un membre qui entre (ink)
                self.groupe.append({"op": op, "noms": self._textes(c), "t": time.time()})
                self.log(f"Groupe ({op}) : " + ", ".join(self._textes(c)[:6]))
            elif op == "hqc":     # défi : f1 qui défie, f2 qui est défié, f3 n° du défi
                d = {"de": proto.premier(c, 1, 0, 0), "a": proto.premier(c, 2, 0, 0), "id": proto.premier(c, 3, 0, 0),
                     "t": time.time()}
                self.defis.append(d)
                self.log(f"Défi n° {d['id']} : {d['de']} défie {d['a']}.")
            elif op == "hpv":     # réponse au défi : f3 = 1 s'il est accepté
                r = {"de": proto.premier(c, 1, 0, 0), "id": proto.premier(c, 2, 0, 0),
                     "accepte": proto.premier(c, 3, 0, 0) == 1, "a": proto.premier(c, 4, 0, 0), "t": time.time()}
                self.reponses_defi.append(r)
                self.log(f"Défi n° {r['id']} " + ("accepté." if r["accepte"] else "refusé."))
            elif op == "kti":     # ligne de chat : f4 qui, f5 son personnage, f7 texte, f9 canal (absent = 0)
                l = {"qui": proto.premier(c, 4, 2, b"").decode("utf-8", "replace"), "perso": proto.premier(c, 5, 0, 0),
                     "texte": proto.premier(c, 7, 2, b"").decode("utf-8", "replace"), "canal": proto.premier(c, 9, 0, 0),
                     "t": time.time()}
                self.chats = (self.chats + [l])[-50:]
                self.log(f"Chat (canal {l['canal']}) {l['qui']} : {l['texte']}")
                # D1a-82 tour 2 : l'attendu « message » lit aussi les lignes de chat (marque [MJ] du staff, annonces…)
                if self.registre is not None and R("campagne.message_lit_le_chat", True):
                    self.registre["messages"].append(f"{l['qui']} : {l['texte']}")
            elif op == "lqn":
                textes = self._textes(c)
                if textes:
                    self.messages = (self.messages + textes)[-30:]
                    self.evenements.put_nowait(("texte", " | ".join(textes)))
                    if self.registre is not None:
                        self.registre["messages"].extend(textes)
                    self.log("Serveur : " + " | ".join(textes))
                    # D1b-233 : une vague annoncée : les monstres posés juste avant ne sont pas des invocations
                    if getattr(self, "combat", None) is not None and hasattr(self.combat, "vague_annoncee"):
                        self.combat.vague_annoncee(" | ".join(textes))
        except ValueError as e:
            self.log(f"Message {op} illisible : {e}")

    def _textes(self, c):
        out = []
        for n, t, v in proto.champs(c):
            if t == 2:
                try:
                    # Un texte sur plusieurs lignes (.taux…) se lit sur une seule (D1b-21).
                    s = v.decode("utf-8").replace("\r", "").replace("\n", " / ")
                    # D1a-82 tour 2 : les espaces insécables du français (« 1 234 XP ») ne sont pas « imprimables »
                    # pour Python : le message entier était ignoré (gain d'XP du familier en fin de combat)
                    s = s.replace(" ", " ").replace(" ", " ")
                    if s.isprintable() and len(s) > 1:
                        out.append(s)
                        continue
                except UnicodeDecodeError:
                    pass
                try:
                    out += self._textes(v)
                except ValueError:
                    pass
        return out

    async def _choisir_perso(self):
        tard = time.monotonic() + R("delais.choix_perso_max_s", 60)
        while time.monotonic() - self.dernier_message_client < self.args.pause_perso and time.monotonic() < tard:
            await asyncio.sleep(0.5)
        self.log(f"Choix du personnage {self.perso_nom}.")
        await self.envoyer("kvw", proto.Pb().var(1, self.perso_choisi).fin())

    def lire_jss(self, c):
        self.carte = proto.premier(c, 2, 0, self.carte)
        moi = True
        for a in proto.tous(c, 5, 2):
            ident, case = self.lire_acteur(a)
            if moi:     # le joueur lui-même vient toujours en premier (BuildMapActors)
                self.perso, self.case, moi = ident, case, False
        for d in proto.tous(c, 11, 2):
            self.lire_declaration_bloc(d)
        for p in proto.tous(c, 15, 2):
            el = proto.premier(p, 3, 0, 0)
            e = self.elements.setdefault(el, {"type": 0, "actifs": [], "inactifs": [], "etat": 0, "case": -1})
            e["case"] = proto.premier(p, 2, 0, -1)
            e["etat"] = proto.premier(p, 4, 0, 0)

    def lire_acteur(self, a):
        """Un acteur de la carte (jss f5, jsn f1) : rend (id, case) ; note les groupes de monstres et les PNJ."""
        pos = proto.premier(a, 1, 2, b"")
        case = proto.premier(pos, 1, 0, -1)
        ident = proto.signe(proto.premier(a, 3, 0, 0))
        self.acteurs[ident] = case
        genre = proto.premier(proto.premier(a, 2, 2, b""), 1, 2, b"")
        g = proto.premier(genre, 4, 2)
        if g is not None:      # un groupe de monstres (BuildMapActors : f2.f1.f4)
            creatures = proto.premier(g, 2, 2, b"")
            # f1 : les suivants, f2 : le chef (le groupe compte donc len(monstres) + 1 monstres)
            self.groupes[ident] = {"monstres": [proto.premier(m, 1, 0, 0) for m in proto.tous(creatures, 1, 2)],
                                   "chef": proto.premier(proto.premier(creatures, 2, 2, b""), 1, 0, 0)}
        n = proto.premier(genre, 7, 2)
        if n is not None:      # un PNJ : f7 { f5 modèle }
            self.pnj[ident] = proto.premier(n, 5, 0, 0)
        return ident, case

    def lire_declaration(self, c):
        for d in proto.tous(c, 3, 2):     # iwm : f3 { la déclaration } (BuildElementRedeclared)
            self.lire_declaration_bloc(d)
        if proto.premier(c, 5, 0) is not None:
            self.lire_declaration_bloc(c)

    def lire_declaration_bloc(self, d):
        el = proto.premier(d, 5, 0, 0)
        if not el:
            return
        e = self.elements.setdefault(el, {"type": 0, "actifs": [], "inactifs": [], "etat": 0, "case": -1})
        e["type"] = proto.premier(d, 6, 0, 0)
        e["actifs"] = [(proto.premier(s, 1, 0, 0), proto.premier(s, 2, 0, 0)) for s in proto.tous(d, 4, 2)]
        e["inactifs"] = [(proto.premier(s, 1, 0, 0), proto.premier(s, 2, 0, 0)) for s in proto.tous(d, 3, 2)]

    # ─── gestes de joueur ──────────────────────────────────────────────────────────

    def vider_evenements(self):
        while not self.evenements.empty():
            self.evenements.get_nowait()

    async def attendre(self, test, delai):
        fin = time.monotonic() + delai
        while True:
            reste = fin - time.monotonic()
            if reste <= 0:
                return None
            try:
                ev = await asyncio.wait_for(self.evenements.get(), reste)
            except asyncio.TimeoutError:
                return None
            if test(ev):
                return ev

    async def commande(self, texte):
        await self.envoyer("ktm", proto.Pb().octets(2, texte).var(3, 0).fin())

    async def aller(self, carte_id, delai=None):
        """Téléportation par la commande .teleport, puis attente de la carte chargée."""
        if self.carte == carte_id and self.en_jeu.is_set():
            return True
        self.vider_evenements()
        await self.commande(R("commandes.teleport", ".teleport {carte}").format(carte=carte_id))
        ev = await self.attendre(lambda e: e[0] == "jss" and e[1] == carte_id, delai or self.delai("teleport_s", 20))
        await asyncio.sleep(self.delai("apres_teleport_s", 0.5))
        return ev is not None

    async def marcher(self, vers):
        """Marche jusqu'à la case vers. Rend le chemin si le serveur a confirmé la marche (son jsj
        pour le personnage, sur la case visée), [] s'il ne l'a pas confirmée (refusée ou tronquée :
        la case connue reste celle que le serveur a dite), None s'il n'y a aucun chemin (D1a-55 :
        avant, la case était posée sans attendre le serveur)."""
        if self.case == vers:
            return [vers]
        pis = self.monde.pisables.get(self.carte, set())
        ch = carte.chemin(self.case, vers, pis)
        if not ch:
            return None
        self.marche_vue.clear()
        await self.envoyer("jrw", proto.Pb().var(1, self.carte).paquet(2, carte.pas_du_chemin(ch)).fin())
        if self.presse:
            # D1a-57 : le joueur pressé n'attend pas la confirmation : il enchaîne (le serveur doit suivre)
            return ch
        try:
            await asyncio.wait_for(self.marche_vue.wait(), self.delai("marche_confirmation_s", 3))
        except asyncio.TimeoutError:
            pass
        if self.case != vers:
            self.log(f"  marche vers {vers} : " + (f"tronquée par le serveur (case {self.case})" if self.marche_vue.is_set()
                                                    else "non confirmée par le serveur"))
            return []
        # le jeu anime la marche puis la confirme lui-même : laisser le temps du trajet
        await asyncio.sleep(self.delai("marche_base_s", 0.4) + self.delai("marche_par_case_s", 0.3) * (len(ch) - 1))
        return ch

    async def marcher_a_cote(self, case_cible):
        """Va sur la case pisable la plus proche, voisine de la cible."""
        pis = self.monde.pisables.get(self.carte, set())
        evite = self._cases_a_eviter()
        autour = [v for v, _ in carte.voisins(case_cible) if v in pis and v not in evite]
        autour.sort(key=lambda v: carte.distance(self.case, v))
        if self.case in autour:
            return [self.case]
        for v in autour:
            ch = await self.marcher(v)
            if ch:
                return ch
        return None

    def _cases_a_eviter(self):
        """D1a-73 : cases de passage de la carte (finir une marche dessus change de carte), réglage
        campagne.eviter_cases_de_passage ; le bot ne s'y arrête pas pour s'approcher d'une cible."""
        if not R("campagne.eviter_cases_de_passage", True):
            return set()
        try:
            return self.monde.cases_de_passage(self.carte, R("fabrique.portes.passages_a_la_main",
                                                             "content/interactives/teleports.json"))
        except Exception as e:   # données illisibles : on marche comme avant
            self.log(f"  cases de passage illisibles : {e}")
            return set()

    async def marcher_au_plus_pres(self, case_cible):
        """Va sur la case atteignable la plus proche de la cible ; rend cette case, ou None."""
        pis = self.monde.pisables.get(self.carte, set()) - self._cases_a_eviter()
        for v in sorted(pis, key=lambda v: (carte.distance(v, case_cible), carte.distance(self.case, v))):
            if v == self.case:
                return v
            if await self.marcher(v):
                return v
        return None

    async def utiliser(self, element, instance):
        await self.envoyer("iwo", proto.Pb().var(1, instance).var(2, element).fin())

    async def parler(self, pnj):
        """Clic « parler » sur un PNJ (iov { f1: 3, f2: carte, f3: PNJ }), comme NpcHandler l'attend."""
        self.dialogue = None
        await self.envoyer("iov", proto.Pb().var(1, 3).var(2, self.carte).var(3, pnj).fin())

    async def repondre(self, reponse):
        await self.envoyer("ioy", proto.Pb().var(1, reponse).fin())

    async def passage_au_sol(self):
        self.jsq_a_avaler += 1
        await self.envoyer("jqi")

    # ─── porte de contrôle ─────────────────────────────────────────────────────────

    async def controle(self, r, w):
        try:
            ligne = (await asyncio.wait_for(r.readline(), R("delais.lecture_ordre_s", 10))).decode("utf-8").strip()
            rep = await self.ordre(ligne, w)
        except Exception as e:
            rep = {"erreur": f"{type(e).__name__}: {e}"}
        w.write((json.dumps(rep, ensure_ascii=False) + "\n").encode("utf-8"))
        await w.drain()
        w.close()

    def etat(self):
        return {"carte": self.carte, "case": self.case, "perso": self.perso, "nom": getattr(self, "perso_nom", ""),
                "en_jeu": self.en_jeu.is_set(), "moteur": self.moteur,
                "elements": len(self.elements), "groupes": {str(k): v for k, v in self.groupes.items()},
                "pnj": {str(k): v for k, v in self.pnj.items()}, "en_combat": self.combat.actif,
                "scenario": self.etat_scenario,
                "derniers_messages": self.messages[-5:], "ports": {"proxy": self.p_proxy, "jeu": self.p_jeu,
                                                                   "controle": self.p_controle}}

    async def ordre(self, ligne, w):
        self.log(f"Ordre : {ligne}")
        mot, _, reste = ligne.partition(" ")
        mot = mot.lower()
        if mot == "etat":
            return self.etat()
        if mot == "attendre":
            if self.tache and not self.tache.done():
                await self.tache
            return {"fini": self.etat_scenario}
        if mot == "chat":
            await self.commande(reste)
            return {"envoye": reste}
        if mot == "brut":
            # Un message forgé, pour essayer les contrôles du serveur : brut <op> <hexa ou -> [fois] [ms entre deux]
            a = reste.split()
            op, contenu = a[0], bytes.fromhex(a[1]) if len(a) > 1 and a[1] != "-" else b""
            fois, ms = int(a[2]) if len(a) > 2 else 1, int(a[3]) if len(a) > 3 else 0
            for i in range(fois):
                await self.envoyer(op, contenu)
                if ms:
                    await asyncio.sleep(ms / 1000)
            return {"envoye": fois, "op": op}
        if mot == "va":
            return {"arrive": await self.aller(int(reste))}
        if mot == "marche":
            return {"chemin": await self.marcher(int(reste))}
        if mot == "stop":
            if self.tache and not self.tache.done():
                self.tache.cancel()
            return {"arrete": True}
        if mot == "recharger":
            # reprendre le code des combats et des scénarios sans relancer le jeu (hors scénario)
            if self.tache and not self.tache.done():
                return {"erreur": "un scénario tourne (stop d'abord)"}
            import importlib
            config.relire()
            importlib.reload(combat)
            importlib.reload(personae)
            importlib.reload(protections)
            importlib.reload(campagne)
            importlib.reload(scenarios)
            self.combat = combat.Combat(self)
            if self.client_sans_ecran:      # D1a-56 : les règles « envoie_seul » relues aussi
                self.client_sans_ecran.regles = [r for r in R("sans_client.envoie_seul", []) if r.get("actif", True)]
            return {"recharge": ["reglages", "textes", "combat", "personae", "campagne", "scenarios"]}
        if mot == "quitter":
            asyncio.get_running_loop().call_later(0.5, self.fermer)
            return {"quitte": True}
        if mot == "parler":
            # D1b-08 : parler [pnj] : va à côté du PNJ (le premier de la carte sans argument), lui
            # parle et rend la question et les réponses offertes, sans en choisir aucune.
            if not self.pnj and not reste.strip():
                return {"erreur": "aucun PNJ sur la carte"}
            pnj = int(reste) if reste.strip() else next(iter(self.pnj))
            case = self.acteurs.get(pnj, -1)
            if case >= 0:
                await self.marcher_a_cote(case)
            self.vider_evenements()
            await self.parler(pnj)
            ev = await self.attendre(lambda e: e[0] == "ios", R("delais.parler_s", 6))
            return {"pnj": pnj, "question": ev[1] if ev else None, "reponses": ev[2] if ev else None}
        if mot == "repondre":
            # D1b-08 : repondre <réponse> : donne cette réponse et rend ce qui suit (carte chargée ou question).
            self.vider_evenements()
            await self.repondre(int(reste))
            ev = await self.attendre(lambda e: e[0] in ("jss", "ios"), R("delais.parler_s", 6))
            return {"apres": [ev[0], ev[1]] if ev else None, "carte": self.carte,
                    "messages": self.messages[-3:]}
        if mot in ORDRES_A_DEUX:
            return await self.ordre_a_deux(mot, reste)
        if mot == "geste":
            # D1a-57 : un geste de fiche joué tel quel (« geste recolter element=… ») : le second joueur d'un cas à deux
            return await campagne.geste_seul(self, reste.strip())
        if mot == "campagne":
            # D1a-55 : campagne <catégorie> [filtres] : joue toutes les fiches de cas/<catégorie>.json
            cat, _, reste = reste.strip().partition(" ")
            if not cat:
                return {"erreur": T("campagne.sans_categorie", "campagne <catégorie> : catégorie manquante")}
            if self.tache and not self.tache.done():
                return {"erreur": "un scénario tourne déjà (stop pour l'arrêter)"}
            params = dict(p.split("=", 1) for p in reste.split() if "=" in p)
            params["categorie"] = cat
            self.tache = asyncio.get_running_loop().create_task(scenarios.lancer(self, "campagne", params))
            return {"lance": "campagne", "params": params}
        if mot in scenarios.TOUS:
            if self.tache and not self.tache.done():
                return {"erreur": "un scénario tourne déjà (stop pour l'arrêter)"}
            params = dict(p.split("=", 1) for p in reste.split() if "=" in p)
            self.tache = asyncio.get_running_loop().create_task(scenarios.lancer(self, mot, params))
            return {"lance": mot, "params": params}
        return {"erreur": f"ordre inconnu : {mot}", "ordres": ["etat", "attendre", "campagne <catégorie>", "chat <texte>", "va <carte>",
                                                              "marche <case>", "stop", "recharger", "quitter"]
                + list(ORDRES_A_DEUX) + list(scenarios.TOUS)}

    # ─── à deux (D1b-45) : ce qu'un bot fait quand l'autre le lui demande ─────────────

    async def ordre_a_deux(self, mot, reste):
        """Gestes d'un joueur envers un autre, donnés par ordre (le scénario « duo » du premier bot les
        envoie au second par sa porte de contrôle) :
          inviter <nom>            invitation de groupe (ime { f1 { f4 { f1 nom } } })
          accepter-groupe [s]      attend une invitation (ijz) et l'accepte (ijx { f1 groupe })
          groupe <texte>           une ligne dans le canal du groupe (ktm canal 4)
          defier <id du perso>     défi en duel (hph { f1 id, f2 1, f3 0 })
          accepter-defi [s]        attend un défi qui le vise (hqc), l'accepte (hpu { f1 n°, f2 1 }) et joue le combat
          combat-resultat [s]      attend la fin du combat joué par accepter-defi et rend son résultat
          chats [depuis]           les lignes de chat reçues (depuis = horodatage)"""
        a = reste.split()
        if mot == "inviter":
            nom = reste.strip()
            await self.envoyer("ime", proto.Pb().msg(1, proto.Pb().msg(4, proto.Pb().octets(1, nom))).fin())
            return {"invite": nom}
        if mot == "accepter-groupe":
            fin = time.time() + (float(a[0]) if a else 15)
            while time.time() < fin:
                if self.invitations:
                    inv = self.invitations.pop()
                    await asyncio.sleep(0.5)
                    await self.envoyer("ijx", proto.Pb().var(1, inv["groupe"]).fin())
                    await asyncio.sleep(1.0)
                    return {"accepte": inv, "groupe_recu": self.groupe[-1:] if self.groupe else []}
                await asyncio.sleep(0.2)
            return {"accepte": None, "erreur": "aucune invitation reçue"}
        if mot == "groupe":
            await self.envoyer("ktm", proto.Pb().octets(2, reste).var(3, 4).fin())
            return {"envoye": reste, "canal": 4}
        if mot == "defier":
            await self.envoyer("hph", proto.Pb().var(1, int(a[0])).var(2, 1).var(3, 0).fin())
            return {"defie": int(a[0])}
        if mot == "accepter-defi":
            fin = time.time() + (float(a[0]) if a else 15)
            while time.time() < fin:
                pour_moi = [d for d in self.defis if d["a"] == self.perso]
                if pour_moi:
                    d = pour_moi[-1]
                    self.defis.clear()
                    self.combat.remettre()
                    await asyncio.sleep(0.8)
                    await self.envoyer("hpu", proto.Pb().var(1, d["id"]).var(2, 1).fin())
                    ev = await self.attendre(lambda e: e[:2] == ("combat", "placement"), 15)
                    if ev is None:
                        return {"defi": d, "erreur": "le combat ne commence pas"}
                    self.tache_combat = asyncio.get_running_loop().create_task(self.combat.jouer(600))
                    return {"defi": d, "combat": "commencé"}
                await asyncio.sleep(0.2)
            return {"defi": None, "erreur": "aucun défi reçu"}
        if mot == "combat-resultat":
            if not self.tache_combat:
                return {"erreur": "aucun combat en cours"}
            try:
                res = await asyncio.wait_for(asyncio.shield(self.tache_combat), float(a[0]) if a else 600)
            except asyncio.TimeoutError:
                return {"erreur": "combat pas fini", "tours": self.combat.tours}
            return {"resultat": res, "tours": self.combat.tours, "lances": self.combat.lances,
                    "degats": self.combat.degats_faits, "journal": self.combat.journal[-40:]}
        if mot == "jouer-combat":
            # D1a-76 : jouer-combat [s] [passif=1] [abandon=placement|tour] [placement=…] : le premier lance un combat sur
            # la carte ; ce bot, dans son groupe, y entre avec lui (CombatsGroupe) ; il attend le placement puis joue le
            # combat (passif=1 : passe ses tours ; abandon=placement : abandonne pendant le placement ; abandon=tour : à
            # son premier tour). Le résultat se lit ensuite par « combat-resultat ».
            delai = float(a[0]) if a and a[0].replace(".", "").isdigit() else 40
            opts = dict(x.split("=", 1) for x in a if "=" in x)
            fin = time.time() + delai
            while not self.combat.actif and time.time() < fin:
                await asyncio.sleep(0.2)
            if not self.combat.actif:
                return {"combat": None, "erreur": "pas entré dans le combat du groupe"}
            self.options_combat = {k: v for k, v in opts.items() if k not in ("passif", "abandon")}
            self.combat.passif = opts.get("passif") in ("1", "oui", "true")
            if opts.get("abandon") == "placement":
                await asyncio.sleep(R("pauses.jouer_combat.avant_abandon_s", 1.0))
                await self.envoyer("kme")
                return {"combat": "abandonné au placement"}
            self.combat.abandonner = opts.get("abandon") == "tour"
            self.tache_combat = asyncio.get_running_loop().create_task(self.combat.jouer(R("delais.combat_s", 600)))
            return {"combat": "commencé", "passif": self.combat.passif}
        if mot == "chats":
            depuis = float(a[0]) if a else 0
            return {"chats": [l for l in self.chats if l["t"] >= depuis]}
        return {"erreur": f"ordre inconnu : {mot}"}

    def fermer(self):
        self.log("Fin : jeu fermé" + (", serveur de la copie arrêté." if self.serveur else "."))
        if self.client_sans_ecran:
            self.client_sans_ecran.fermer()
        for p in (self.dofus, self.serveur):
            if p and p.poll() is None:
                p.terminate()
        if self.dofus and getattr(self, "jeton", None):
            # D1a-76 : comme le launcher quand le jeu se ferme ; sinon le compte reste « ouvert » 5 min (cuenta-ya-abierta)
            try:
                self.api("fin-de-lanzamiento", {"token": self.jeton}, delai=R("delais.api_s", 5))
            except Exception:
                pass
        asyncio.get_running_loop().stop()

    async def principal(self):
        self.tache = None
        jeton = self.jeton = self.preparer_compte()
        await asyncio.to_thread(self.demarrer_serveur)
        if self.moteur == "avec-jeu":
            self.demarrer_relais()
            await asyncio.start_server(self.connexion_client, "127.0.0.1", self.p_proxy)
            await asyncio.start_server(self.connexion_zaap, "127.0.0.1", self.p_zaap_bot)
        await asyncio.start_server(self.controle, "127.0.0.1", self.p_controle)
        (self.sorties / "journaux" / f"ports-{self.nom}.json").write_text(json.dumps(
            {"controle": self.p_controle, "proxy": self.p_proxy, "jeu": self.p_jeu, "pid": os.getpid(),
             "journal": str(self.journaux), "moteur": self.moteur}), "utf-8")
        self.log(f"Moteur {self.moteur} ; " + (f"proxy sur {self.p_proxy}, " if self.moteur == "avec-jeu" else "")
                 + f"porte de contrôle sur {self.p_controle}.")
        if self.moteur == "sans-jeu":
            # D1a-56 : pas de jeu : le bot se connecte lui-même (sans_client.py).
            self.client_sans_ecran = sans_client.ClientSansEcran(self)
            try:
                await self.client_sans_ecran.connecter()
            except (OSError, ConnectionError, asyncio.TimeoutError) as e:
                self.log(T("sans_client.connexion_ratee", "Sans jeu : connexion impossible ({e}).", e=f"{type(e).__name__}: {e}"))
        elif self.args.lancer_jeu:
            await asyncio.to_thread(self.lancer_jeu, jeton)
        try:
            await asyncio.wait_for(self.en_jeu.wait(), self.args.delai_connexion)
            self.reconnaitre_le_personnage()
            self.log(f"EN JEU : {self.perso_nom} sur la carte {self.carte}, case {self.case}. Connexion faite seul.")
        except asyncio.TimeoutError:
            self.log("Pas en jeu après le délai ; le bot attend quand même ses ordres.")
        while True:
            await asyncio.sleep(3600)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--atelier", required=True, help="copie de Astresang avec instancia.json et bases copiées")
    ap.add_argument("--sorties", help="dossier des journaux et rapports (défaut : celui du bot)")
    ap.add_argument("--client", help="copie du jeu (défaut : « Cliente 3.6.10.11 » à côté de l'atelier)")
    ap.add_argument("--compte", help="surnom du compte d'essai dans la copie (défaut : Testeur, Testeur2 avec --second)")
    ap.add_argument("--second", action="store_true",
                    help="D1b-45 : second bot sur le même atelier : compte Testeur2 (créé s'il manque), "
                         "ports décalés de 50, nom <atelier>-b, fenêtre 960 x 540")
    ap.add_argument("--allie", help="1/12 après-midi : un allié du groupe (c ou d) : compte Testeur3 / Testeur4 (créé s'il "
                    "manque), ports décalés de 100 / 150, nom <atelier>-c / -d (gestes_groupe.py)")
    ap.add_argument("--decalage", type=int, help="ajouté à tous les ports du bot (proxy, relais, Zaap, contrôle)")
    ap.add_argument("--suffixe", help="ajouté au nom du bot (ports-<atelier><suffixe>.json, ordre.py --bot)")
    ap.add_argument("--creer", action="store_true", help="créer le compte dans la copie s'il manque (d'après Testeur)")
    ap.add_argument("--perso-nom", default=R("compte.perso_second", "Essaiun"), help="nom du personnage d'un compte créé (--creer)")
    ap.add_argument("--serveur", type=int, default=R("compte.serveur", 290))
    ap.add_argument("--langue", default=R("compte.langue", "fr"))
    ap.add_argument("--largeur", type=int)
    ap.add_argument("--hauteur", type=int)
    ap.add_argument("--port-proxy", type=int)
    ap.add_argument("--port-controle", type=int)
    ap.add_argument("--delai-connexion", type=int, default=R("delais.connexion_s", 600))
    ap.add_argument("--connexion-auto", type=int, default=R("compte.connexion_auto", 2),
                    help="réponse du bot au réglage autoConnectType du jeu")
    ap.add_argument("--debug-zaap", action="store_true")
    ap.add_argument("--choix-force", action="store_true",
                    help="choisir serveur et personnage à la place du jeu (le fige s'il charge encore)")
    ap.add_argument("--pause-perso", type=float, default=R("delais.pause_perso_s", 10),
                    help="secondes de calme du jeu avant de choisir le personnage")
    ap.add_argument("--laisser-passer", action="store_true",
                    help="laisser passer la « fin de tour » que le jeu envoie seul en combat")
    ap.add_argument("--sans-jeu", dest="lancer_jeu", action="store_false", help="ne pas lancer le jeu (le proxy attend un jeu lancé à la main)")
    ap.add_argument("--sans-client", action="store_true",
                    help="D1a-56 : mode sans jeu : le bot parle lui-même au serveur (sans Dofus.exe ni bureau séparé)")
    ap.add_argument("--liaison", choices=["clair", "tls"],
                    help="D1a-56 : mode sans jeu : liaison au serveur (défaut : sans_client.liaison de reglages.json)")
    ap.add_argument("--vrai-joueur", action="store_true", help="sans l'étiquette « compte de test » : le serveur peut le couper")
    ap.add_argument("--manuel", dest="auto", action="store_false", help="ne pas choisir serveur et personnage")
    args = ap.parse_args()
    if args.second:
        args.compte = args.compte or R("compte.nom_second", "Testeur2")
        args.decalage = R("ports.decalage_second", 50) if args.decalage is None else args.decalage
        args.suffixe = "-b" if args.suffixe is None else args.suffixe
        args.creer = True
    if args.allie and not args.second:
        rang = ord(args.allie.strip().lower()[:1]) - ord("a") + 1          # c -> 3, d -> 4
        args.compte = args.compte or f"Testeur{rang}"
        args.decalage = R("ports.decalage_second", 50) * (rang - 1) if args.decalage is None else args.decalage
        args.suffixe = "-" + args.allie.strip().lower()[:1] if args.suffixe is None else args.suffixe
        args.perso_nom = args.perso_nom if args.perso_nom != R("compte.perso_second", "Essaiun") else             {3: "Essaitrois", 4: "Essaiquatre"}.get(rang, "Essaiautre")
        args.creer = True
    args.compte = args.compte or R("compte.nom", "Testeur")
    fenetre = R("compte.fenetre_second", [960, 540]) if args.second or args.allie else R("compte.fenetre", [1280, 720])
    args.largeur = args.largeur or fenetre[0]
    args.hauteur = args.hauteur or fenetre[1]
    bot = Bot(args)
    try:
        asyncio.run(bot.principal())
    except (KeyboardInterrupt, RuntimeError):
        pass


if __name__ == "__main__":
    sys.path.insert(0, str(ICI))
    main()
