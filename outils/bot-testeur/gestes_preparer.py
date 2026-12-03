"""Gestes de préparation (étape D1a-82, 2e tour, mission « bot », 22/11/2026).

    base-ecrire [base=auth|world|…] sql="<requête>" [minutes=<n>] [lignes=<n>|tout] [si_vide=bot|ko|ok]
    journal-attendre motif="<expression>" [s=<délai>] [si_absent=ko|bot|a-voir]

- `base-ecrire` : écrit dans la COPIE des bases de l'atelier (jamais les vraies : refus si le chemin n'est pas sous un
  dossier d'atelier, réglage `ateliers`), comme le panel ou une sanction l'écriraient (préparation d'un cas : gel
  d'un compte, sanction, offre d'HDV expirée…). Plusieurs requêtes séparées par « ; ». Valeurs nommées :
  `:perso`, `:compte`, `:carte` (le cas), `:compte_second`, `:perso_second` (le second bot, compte `compte.nom_second`),
  `:maintenant` et `:fin` (maintenant + `minutes`, au format des dates du serveur `2026-11-22T03:00:00.000Z`).
  `lignes=<n>` : au moins n lignes touchées, sinon `si_vide` (🤖 par défaut : la préparation n'a pas pris).
- `journal-attendre` : attend qu'une ligne du journal du serveur écrite depuis le début du cas corresponde au motif
  (minuteur du serveur, redémarrage, sanction appliquée…).

Branché par `autres_gestes` de gestes_plus.py. Réglages et textes : `gestes_preparer.json` à côté (clés « reglages »
et « textes ») ; s'il manque une clé : `reglages.json` (`campagne.gestes_preparer.*`) ou `textes.json`
(`gestes_preparer.*`), sinon la valeur de repli du code.
"""
import asyncio
import json
import re
import sqlite3
import time
from datetime import datetime, timedelta, timezone

from config import R, T, ICI

C = None
_FICHIER = ICI / "gestes_preparer.json"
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
    return R("campagne.gestes_preparer." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _chercher("textes", cle)
    if not isinstance(v, str):
        return T("gestes_preparer." + cle, repli, **valeurs)
    try:
        return v.format(**valeurs) if valeurs else v
    except (KeyError, IndexError, ValueError):
        return v


def echec(verdict, cle, repli, **valeurs):
    return C.EchecGeste(verdict, X(cle, repli, **valeurs))


def _iso(t):
    return t.strftime(G("format_date", "%Y-%m-%dT%H:%M:%S.")) + f"{t.microsecond // 1000:03d}Z"


def _sur_une_copie(bot, f):
    """Vrai si le fichier est dans un dossier d'atelier (jamais les vraies bases du serveur principal)."""
    chemin = str(f.resolve()).lower()
    vraies = str(R("chemins.vraies_bases", str(ICI.parents[1] / "bases"))).lower()
    if chemin.startswith(vraies.rstrip("\\") + "\\"):
        return False
    return any(m.lower() in chemin for m in G("ateliers", ["\\ateliers\\"]))


def _second(bot):
    """Compte et personnage du second bot, lus dans la copie (compte `compte.nom_second`)."""
    nom = R("compte.nom_second", "Testeur2")
    out = {"compte_second": None, "perso_second": None}
    try:
        fa = bot.atelier / "bases" / "auth.db"
        with sqlite3.connect(f"file:{fa.as_posix()}?mode=ro", uri=True, timeout=5) as c:
            r = c.execute(G("requete_compte_second", "SELECT Id FROM Accounts WHERE Nickname = ?"), (nom,)).fetchone()
        if r:
            out["compte_second"] = r[0]
            fw = bot.atelier / "bases" / "world.db"
            with sqlite3.connect(f"file:{fw.as_posix()}?mode=ro", uri=True, timeout=5) as c:
                p = c.execute(G("requete_perso_second",
                                "SELECT Id FROM Characters WHERE AccountId = ? ORDER BY LastConnection DESC LIMIT 1"),
                              (r[0],)).fetchone()
            out["perso_second"] = p[0] if p else None
    except sqlite3.Error:
        pass
    return out


def _requetes(sql):
    """Coupe « a ; b » en requêtes complètes (un « ; » dans un texte entre apostrophes ne coupe pas)."""
    out, cur = [], ""
    for morceau in sql.split(";"):
        cur = f"{cur};{morceau}" if cur else morceau
        if sqlite3.complete_statement(cur + ";"):
            if cur.strip():
                out.append(cur.strip())
            cur = ""
    if cur.strip():
        out.append(cur.strip())
    return out


async def g_base_ecrire(bot, d, ctx):
    base = str(d.get("base", G("base_defaut", "auth")))
    sql = str(d.get("sql", "")).strip()
    if not sql:
        raise echec(C.BOT, "sans_sql", "base-ecrire : sql= manquant")
    f = bot.atelier / "bases" / f"{base}.db"
    if not f.exists() or not _sur_une_copie(bot, f):
        raise echec(C.BOT, "pas_une_copie", "base-ecrire : refus, {f} n'est pas une copie d'atelier", f=f)
    maintenant = datetime.now(timezone.utc)
    valeurs = {"perso": bot.perso_choisi, "compte": bot.compte_id,
               "carte": ((getattr(bot, "cas_en_cours", None) or {}).get("etant_donne") or {}).get("carte") or bot.carte,
               "maintenant": _iso(maintenant),
               "fin": _iso(maintenant + timedelta(minutes=float(d.get("minutes", G("minutes_defaut", 30)))))}
    if ":compte_second" in sql or ":perso_second" in sql:
        valeurs.update(_second(bot))
    total = 0
    try:
        with sqlite3.connect(f, timeout=float(G("attente_verrou_s", 10))) as c:
            for q in _requetes(sql):
                cur = c.execute(q, {k: v for k, v in valeurs.items() if f":{k}" in q})
                total += max(cur.rowcount, 0)
            c.commit()
    except sqlite3.Error as e:
        raise echec(C.BOT, "erreur_sql", "base-ecrire : erreur SQLite « {e} »", e=e)
    bot.log(X("journal", "  base-ecrire ({b}) : {n} ligne(s) touchée(s)", b=base, n=total))
    voulu = str(d.get("lignes", G("lignes_defaut", "1")))
    if voulu != "tout" and total < int(voulu):
        if str(d.get("si_vide", C.BOT)) == C.OK:
            return
        raise echec(str(d.get("si_vide", C.BOT)), "rien_touche", "base-ecrire : {n} ligne(s) touchée(s) (au moins {m} attendue(s))",
                    n=total, m=voulu)
    ctx.setdefault("preparations", []).append({"base": base, "lignes": total})
    await asyncio.sleep(float(d.get("apres_s", G("apres_s", 0.3))))


async def g_journal_attendre(bot, d, ctx):
    motif = str(d.get("motif", ""))
    if not motif:
        raise echec(C.BOT, "sans_motif", "journal-attendre : motif= manquant")
    depart = ctx.get("_journal_depart")
    if depart is None:
        depart = ctx["_journal_depart"] = max(C.taille_journal(bot) - int(G("recul_octets", 0)), 0)
    fin = time.monotonic() + float(d.get("s", G("delai_s", 30)))
    while time.monotonic() < fin:
        if re.search(motif, C.journal_depuis(bot, depart)):
            return
        await asyncio.sleep(float(G("pas_s", 0.5)))
    if str(d.get("si_absent", C.KO)) == C.OK:      # toléré : on continue le cas (lever « ok » l'aurait fini là)
        bot.log("  " + X("journal_absent_tolere", "journal-attendre : « {m} » pas vu, toléré", m=motif))
        return
    raise echec(str(d.get("si_absent", C.KO)), "journal_absent", "journal du serveur : « {m} » pas vu en {s} s",
                m=motif, s=d.get("s", G("delai_s", 30)))


async def g_lancement(bot, d, ctx):
    """lancement [compte=moi|second|neuf|<nom>] [attendu=ok|refus|tout] : demande au serveur de la copie le lancement
    du jeu pour ce compte (POST /api/lanzamiento avec un jeton neuf, comme le launcher : c'est là que se fait le contrôle
    d'entrée, bêta fermée, plafond, file d'attente), sans lancer de jeu. La réponse (« bien », « motivo ») va dans les
    messages du cas (« lancement : ok » / « lancement refusé : <motif> ») ; attendu= juge le geste (❌ sinon)."""
    import personae
    qui = str(d.get("compte", "moi"))
    if qui == "neuf":
        nom, role, exact = R("personae.neuf.compte", "Novice"), int(R("personae.neuf.role", 1)), True
    elif qui == "second":
        nom, role, exact = R("compte.nom_second", "Testeur2"), int(R("compte.role", 5)), False
    elif qui == "moi":
        nom, role, exact = getattr(getattr(bot, "args", None), "compte", None) or R("compte.nom", "Testeur"), int(R("compte.role", 5)), False
    else:
        nom, role, exact = qui, int(d.get("role", G("role_autre", 1))), True
    _id, jeton = personae.preparer_compte(bot, nom, role, exact)
    loop = asyncio.get_running_loop()
    try:
        r = await loop.run_in_executor(None, lambda: bot.api(G("route_lancement", "lanzamiento"),
                                                              {"token": jeton, "idioma": getattr(bot.args, "langue", "fr")},
                                                              R("delais.api_lancement_s", 15)))
    except Exception as e:      # le serveur répond par une erreur HTTP : c'est sa réponse, notée
        r = {"bien": False, "motivo": f"{type(e).__name__}: {e}"}
    bien = bool(r.get("bien"))
    if bien and str(d.get("fermer", G("fermer_apres", "1"))) in ("1", "oui", "true"):
        # comme le launcher quand le jeu se ferme : sinon le compte reste « ouvert » 5 min (cuenta-ya-abierta)
        try:
            await loop.run_in_executor(None, lambda: bot.api("fin-de-lanzamiento", {"token": jeton}, R("delais.api_s", 5)))
        except Exception:
            pass
    texte = X("lancement_ok", "lancement : ok ({c})", c=nom) if bien else         X("lancement_refus", "lancement refusé ({c}) : {m}", c=nom, m=r.get("motivo"))
    ctx["messages"].append(texte)
    ctx.setdefault("lancements", []).append({"compte": nom, "bien": bien, "motivo": r.get("motivo")})
    bot.log("  " + texte)
    voulu = str(d.get("attendu", "tout"))
    if voulu == "ok" and not bien or voulu == "refus" and bien:
        raise echec(C.KO, "lancement_inattendu", "{t} (attendu : {v})", t=texte, v=voulu)


async def g_renforcer(bot, d, ctx):
    """renforcer [vitalite=<n>] [sagesse=<n>] [attente_s=3] : (sans jeu) le personnage du bot quitte le jeu, ses points de
    vitalité « parchemin » sont écrits dans la COPIE pendant qu'il est dehors (le serveur réécrit le personnage à la
    sortie : écrire pendant la session ne sert à rien), puis il revient et se fait soigner (.soigner). Pour les combats
    de quête que le personnage d'essai perd (vagues de quêtes, boss de quête)."""
    import personae
    if getattr(bot, "moteur", "avec-jeu") != "sans-jeu" or not getattr(bot, "client_sans_ecran", None):
        raise echec(C.BOT, "renforcer_avec_jeu", "renforcer : seulement en mode sans jeu")
    vit = int(d.get("vitalite", G("renforcer.vitalite", 20000)))
    sag = d.get("sagesse")
    f = bot.atelier / "bases" / "world.db"
    if not _sur_une_copie(bot, f):
        raise echec(C.BOT, "pas_une_copie", "base-ecrire : refus, {f} n'est pas une copie d'atelier", f=f)
    attente = float(d.get("attente_s", G("renforcer.attente_s", 3)))

    async def ecrire():
        await asyncio.sleep(attente)
        with sqlite3.connect(f, timeout=10) as c:
            c.execute("UPDATE Characters SET ScrolledVitality = ?, VieManquante = 0 WHERE Id = ?", (vit, bot.perso_choisi))
            if sag is not None:
                c.execute("UPDATE Characters SET ScrolledWisdom = ? WHERE Id = ?", (int(sag), bot.perso_choisi))
            c.commit()
    t = asyncio.ensure_future(ecrire())
    await bot.client_sans_ecran.reconnecter(pause=attente + float(G("renforcer.apres_ecriture_s", 1.5)))
    await t
    if not await personae.attendre_en_jeu(bot):
        raise echec(C.BOT, "pas_revenu", "renforcer : pas revenu en jeu")
    await bot.commande(R("commandes.soigner", ".soigner"))
    await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))
    ctx["mode"] = X("mode_renforce", "personnage renforcé ({v} en vitalité)", v=vit)


def cout_element(points, paliers):
    """Ce que coûte une caractéristique élémentaire montée à `points` (paliers [[jusqu'à, coût du point], …],
    comme StatsHandler.ElementalCost du serveur)."""
    cout, fait = 0, 0
    for jusqua, unite in paliers:
        if fait >= points:
            break
        n = min(points, jusqua if jusqua is not None else points) - fait
        if n > 0:
            cout += n * unite
            fait += n
    return cout


async def g_capital(bot, d, ctx):
    """capital [force=<n>] [intelligence=<n>] [chance=<n>] [agilite=<n>] [vitalite=<n>|reste] [sagesse=<n>] (D1a-82 tour 4) :
    répartit le capital du personnage comme dans sa fiche (message krc, valeurs voulues, pas des ajouts), puis .soigner.
    « reste » : ce qui reste du capital après les autres, en vitalité. Pour les cas « achever » (le personnage gonflé met
    tout en vitalité : ~200 par coup contre des boss de 5 000 à 9 600 PV). Le serveur refuse une répartition trop chère."""
    import proto
    champs = G("capital.champs", {"agilite": 1, "force": 2, "intelligence": 3, "vitalite": 4, "sagesse": 5, "chance": 6})
    paliers = G("capital.paliers", [[100, 1], [200, 2], [300, 3], [400, 4], [None, 5]])
    with sqlite3.connect(f"file:{(bot.atelier / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True, timeout=10) as c:
        r = c.execute("SELECT Level FROM Characters WHERE Id = ?", (bot.perso_choisi,)).fetchone()
    niveau = min(int(r[0]) if r else 1, int(G("capital.niveau_max_points", 200)))
    capital = max(0, (niveau - 1) * int(G("capital.points_par_niveau", 5)))
    voulu = {k: int(d[k]) for k in champs if k in d and str(d[k]) != "reste"}
    cout = sum(cout_element(v, paliers) for k, v in voulu.items() if k not in ("vitalite", "sagesse"))
    cout += voulu.get("vitalite", 0) + voulu.get("sagesse", 0) * int(G("capital.cout_sagesse", 3))
    if str(d.get("vitalite", "")) == "reste":
        voulu["vitalite"] = max(0, capital - cout)
        cout = capital
    if cout > capital:
        raise echec(C.BOT, "capital_trop_cher", "capital : {c} points demandés, {k} disponibles", c=cout, k=capital)
    m = proto.Pb()
    for k, v in voulu.items():
        m = m.var(champs[k], v)
    await bot.envoyer("krc", m.fin())
    await asyncio.sleep(float(G("capital.apres_s", 1.0)))
    await bot.commande(R("commandes.soigner", ".soigner"))
    await asyncio.sleep(bot.delai("apres_teleport_s", 0.5))
    bot.log(X("capital", "  capital : {v} ({c}/{k} points)", v=", ".join(f"{k} {v}" for k, v in voulu.items()), c=cout, k=capital))


def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES (appelé par gestes_plus.gestes)."""
    global C
    import sys
    C = campagne
    relire()
    sys.modules["gestes_plus"].AVEC_GUILLEMETS.update({"base-ecrire", "journal-attendre"})   # sql="… 'Muet' …"
    return {"base-ecrire": (g_base_ecrire, "sql"), "journal-attendre": (g_journal_attendre, "motif"),
            "lancement": (g_lancement, "compte"), "renforcer": (g_renforcer, "vitalite"), "capital": (g_capital, "force")}
