"""Réglages du serveur posés DANS LA BASE DE LA COPIE (1/12/2026, après D1b-224).

Depuis D1b-224, le compte d'essai du bot (rôle 5) n'a plus le droit `serveur.regler` : `.reglage` lui répond « Vous
n'avez pas le droit d'utiliser .reglage. ». Décision : pas de nouveau droit ; le bot écrit le réglage dans
`bases\\reglages.db` de l'atelier (jamais `bases`, jamais le serveur principal), comme D1b-293 et
D1b-298b l'ont fait à la main. Le serveur lit cette base à son démarrage et garde les valeurs en mémoire (il n'a pas
de commande de relecture) : pour qu'un réglage changé compte, la copie redémarre (`.redemarrage 0`, droit
`serveur.piloter` que le rôle 5 garde, sans double validation pour le bot de test).

    reglage-base cle=<clé> valeur=<valeur>|defaut [redemarrer=oui|non] [second=auto|1|0]

- La valeur est écrite comme le serveur la range (oui/non… -> true/false, « 1 000 » -> 1000 ; « 1 » et « 0 »
  restent des nombres : pour un réglage oui/non, écrire true/false) ; « defaut » retire la
  ligne (valeur de départ). Une ligne d'historique est ajoutée (qui = bot-testeur), comme le ferait `.reglage`.
- Rien ne change (même valeur déjà en base, rien en attente) : pas de redémarrage.
- `redemarrer=oui` (défaut) : la copie redémarre tout de suite et le bot revient en jeu (mode sans jeu) ; le second
  bot revient aussi s'il est là (`second=auto`). Ensuite le journal du serveur est relu : une ligne « Valeur ignorée
  … : <clé> = … » (valeur que le serveur refuse) donne 🤖 avec la phrase du serveur.
- `redemarrer=non` : écrit seulement ; le redémarrage se fait au début du cas suivant (avant sa préparation). Pour
  les remises en fin de cas (le redémarrage effacerait l'état que les attendus regardent).
- Avec le jeu, la copie ne peut pas redémarrer sous le bot : si la valeur change, 🤖 « posé en base, redémarre la
  copie puis rejoue » (rejouer passe : la valeur est déjà là). Le mieux : poser avant le démarrage, en ligne de
  commande :

    python gestes_reglages.py <atelier> cle=valeur [cle=valeur …]      (serveur de la copie arrêté)
    python gestes_reglages.py <atelier> --liste

Réglages et textes : `gestes_reglages.json` à côté (« reglages », « textes »), puis reglages.json
`campagne.gestes_reglages.*` / textes.json `gestes_reglages.*`, puis le repli du code.
"""
import json
from contextlib import closing
import re
import sqlite3
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

from config import R, T, ICI

C = None
_FICHIER = ICI / "gestes_reglages.json"
_donnees = {}

OUI = {"true", "oui", "vrai", "1", "on", "si", "sí", "yes", "actif", "active", "allume"}
NON = {"false", "non", "faux", "0", "off", "no", "coupe", "coupé", "eteint"}
SCHEMA = ("CREATE TABLE IF NOT EXISTS Valeurs (Cle TEXT PRIMARY KEY NOT NULL, Valeur TEXT NOT NULL, "
          "ModifieLe TEXT NOT NULL, ModifiePar TEXT NOT NULL);"
          "CREATE TABLE IF NOT EXISTS Historique (Id INTEGER PRIMARY KEY AUTOINCREMENT, Quand TEXT NOT NULL, "
          "Cle TEXT NOT NULL, Avant TEXT NULL, Apres TEXT NULL, Qui TEXT NOT NULL, Motif TEXT NOT NULL);"
          "CREATE INDEX IF NOT EXISTS Historique_Cle ON Historique (Cle, Id);")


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
    return R("campagne.gestes_reglages." + cle, repli) if v is None else v


def X(cle, repli, **valeurs):
    v = _chercher("textes", cle)
    if not isinstance(v, str):
        return T("gestes_reglages." + cle, repli, **valeurs)
    try:
        return v.format(**valeurs) if valeurs else v
    except (KeyError, IndexError, ValueError):
        return v


class Refus(Exception):
    """Écriture refusée (pas une copie d'atelier, clé vide…)."""


# ─── le cœur, sans bot ni serveur (testé par test_reglages_base.py) ────────────────────────

def normaliser(cle, valeur):
    """La valeur comme le serveur la range (Reglage.Normaliser) ; None = « defaut » (la ligne est retirée)."""
    v = str(valeur if valeur is not None else "").strip()
    bas = v.lower()
    if bas in ("defaut", "défaut"):
        return None
    if cle in G("textes_libres", ["accueil.message", "identite.officiel.nom"]):
        return v
    # D1b-312 : un nombre d'abord. \u00ab 1 \u00bb et \u00ab 0 \u00bb restent des nombres (banque.prix_par_objet=1 devenait \u00ab true \u00bb,
    # que le serveur ignore pour un r\u00e9glage Entier) ; pour un r\u00e9glage oui/non, \u00e9crire true/false (ou oui/non).
    chiffres = re.sub(r"[\s_\u00a0\u202f]", "", v)
    if re.fullmatch(r"-?\d+", chiffres):
        return str(int(chiffres))
    if bas in OUI:
        return "true"
    if bas in NON:
        return "false"
    return v


def est_une_copie(f):
    """Vrai si la base est dans un dossier d'atelier, jamais sous les vraies bases du serveur principal."""
    chemin = str(Path(f).resolve()).lower()
    vraies = str(R("chemins.vraies_bases", str(ICI.parents[1] / "bases"))).lower().rstrip("\\/")
    if chemin.startswith(vraies + "\\") or chemin.startswith(vraies + "/"):
        return False
    ateliers = G("ateliers", R("campagne.gestes_preparer.ateliers", ["\\ateliers\\"]))
    return any(m.lower() in chemin for m in ateliers)


def base_de(atelier):
    return Path(atelier) / "bases" / G("base", "reglages.db")


def ecrire(f, cle, valeur, qui=None, motif=None, maintenant=None):
    """Écrit le réglage dans la base de la copie. Rend (avant, apres, change) ; apres None = ligne retirée."""
    cle = str(cle or "").strip()
    if not cle:
        raise Refus(X("sans_cle", "reglage-base : cle= manquant"))
    f = Path(f)
    if not est_une_copie(f):
        raise Refus(X("pas_une_copie", "reglage-base : refus, {f} n'est pas une copie d'atelier", f=f))
    if not f.parent.exists():
        raise Refus(X("sans_bases", "reglage-base : dossier {d} absent", d=f.parent))
    apres = normaliser(cle, valeur)
    quand = (maintenant or datetime.now(timezone.utc)).strftime("%Y-%m-%dT%H:%M:%S.%f") + "0Z"
    qui = qui or G("qui", "bot-testeur")
    motif = motif or G("motif", "geste reglage-base (bot)")
    with closing(sqlite3.connect(f, timeout=float(G("attente_verrou_s", 10)))) as c:
        c.executescript(SCHEMA)
        r = c.execute("SELECT Valeur FROM Valeurs WHERE Cle = ?", (cle,)).fetchone()
        avant = r[0] if r else None
        if avant == apres:
            return avant, apres, False
        if apres is None:
            c.execute("DELETE FROM Valeurs WHERE Cle = ?", (cle,))
        else:
            c.execute("INSERT INTO Valeurs (Cle, Valeur, ModifieLe, ModifiePar) VALUES (?, ?, ?, ?) "
                      "ON CONFLICT(Cle) DO UPDATE SET Valeur = excluded.Valeur, ModifieLe = excluded.ModifieLe, "
                      "ModifiePar = excluded.ModifiePar", (cle, apres, quand, qui))
        c.execute("INSERT INTO Historique (Quand, Cle, Avant, Apres, Qui, Motif) VALUES (?, ?, ?, ?, ?, ?)",
                  (quand, cle, avant, apres, qui, motif))
        c.commit()
    return avant, apres, True


def lister(f):
    if not Path(f).exists():
        return {}
    with closing(sqlite3.connect(f"file:{Path(f).as_posix()}?mode=ro", uri=True, timeout=10)) as c:
        try:
            return dict(c.execute("SELECT Cle, Valeur FROM Valeurs ORDER BY Cle").fetchall())
        except sqlite3.Error:
            return {}


def ignorees(texte, cles):
    """Les lignes « Valeur ignorée … : <clé> = … » du journal du serveur pour ces clés."""
    out = []
    for ligne in texte.splitlines():
        if "Valeur ignorée" in ligne and any(f": {k} = " in ligne for k in cles):
            out.append(ligne.strip())
    return out


# ─── le geste ──────────────────────────────────────────────────────────────────────────────

def _en_attente(bot):
    if not hasattr(bot, "_reglages_en_attente"):
        bot._reglages_en_attente = set()
    return bot._reglages_en_attente


def _journal(bot, depart):
    f = bot.atelier / R("chemins.journal_serveur", "logs/emulator_console.log")
    if not f.exists():
        return ""
    with open(f, "rb") as h:
        if f.stat().st_size < depart:      # journal neuf au redémarrage
            depart = 0
        h.seek(depart)
        return h.read().decode("utf-8", "replace")


async def redemarrer(bot, cles, ctx, second="auto"):
    """Redémarre la copie (geste redemarrer-serveur de gestes_objets.py), fait revenir le second s'il est là, puis
    regarde si le serveur a ignoré une des valeurs posées."""
    GO = sys.modules.get("gestes_objets")
    if GO is None or not GO.sans_jeu(bot):
        raise C.EchecGeste(C.BOT, X("avec_jeu", "réglage(s) {c} posé(s) dans bases\\reglages.db de la copie ; avec le jeu "
                                    "elle ne peut pas redémarrer sous le bot : redémarre la copie puis rejoue",
                                    c=", ".join(sorted(cles))))
    f = bot.atelier / R("chemins.journal_serveur", "logs/emulator_console.log")
    depart = f.stat().st_size if f.exists() else 0
    await GO.g_redemarrer_serveur(bot, {"minutes": 0, "second": "0", "motif": G("motif_redemarrage", "reglage-base")}, ctx)
    if str(second) != "0":
        try:
            r = await C.ordre_au_second(bot, "geste reconnecter", float(G("retour_second_s", 270)))
            if str(second) == "1" and (r or {}).get("verdict") != C.OK:
                raise C.EchecGeste(C.BOT, X("second_pas_revenu", "le second n'est pas revenu en jeu ({d})", d=(r or {}).get("detail")))
        except C.EchecGeste:
            if str(second) == "1":
                raise
    _en_attente(bot).clear()
    vues = ignorees(_journal(bot, depart), cles)
    if vues:
        raise C.EchecGeste(C.BOT, X("ignoree", "le serveur a ignoré le réglage : {l}", l=vues[0][:200]))


async def g_reglage_base(bot, d, ctx):
    cle = str(d.get("cle", "")).strip()
    try:
        avant, apres, change = ecrire(base_de(bot.atelier), cle, d.get("valeur", ""))
    except Refus as e:
        raise C.EchecGeste(C.BOT, str(e))
    except sqlite3.Error as e:
        raise C.EchecGeste(C.BOT, X("erreur_sql", "reglage-base : erreur SQLite « {e} »", e=e))
    bot.log("  " + X("journal", "reglage-base : {c} = {v} (avant : {a}){m}", c=cle, v=apres if apres is not None else "défaut",
                     a=avant if avant is not None else "défaut", m="" if change else " — déjà en place"))
    ctx.setdefault("reglages_base", []).append({"cle": cle, "avant": avant, "apres": apres, "change": change})
    attente = _en_attente(bot)
    if change:
        attente.add(cle)
    if str(d.get("redemarrer", "oui")).lower() in ("non", "0", "false", "plus-tard"):
        return
    if attente:
        await redemarrer(bot, set(attente), ctx, d.get("second", "auto"))


async def avant_cas(bot):
    """Avant chaque cas : des réglages écrits avec redemarrer=non attendent ; la copie redémarre maintenant."""
    attente = getattr(bot, "_reglages_en_attente", None)
    if not attente:
        return
    try:
        await redemarrer(bot, set(attente), {})
        bot.log("  " + X("avant_cas", "reglage-base : copie redémarrée pour {c}", c=", ".join(sorted(attente))))
    except Exception as e:      # ne juge jamais le cas suivant ; on réessaiera au prochain
        bot.log("  " + X("avant_cas_rate", "reglage-base : redémarrage d'avant cas raté ({e})", e=e))


def gestes(campagne):
    """Les gestes, à ajouter à campagne.GESTES (appelé par gestes_plus.gestes)."""
    global C
    C = campagne
    relire()
    sys.modules["gestes_plus"].AVEC_GUILLEMETS.add("reglage-base")      # valeur="Astropia Essai"
    campagne.AVANT_CAS["reglage-base"] = avant_cas
    return {"reglage-base": (g_reglage_base, "cle")}


# ─── en ligne de commande, serveur de la copie arrêté ─────────────────────────────────────

def main(argv):
    relire()
    if len(argv) < 2:
        print(__doc__)
        return 2
    f = base_de(argv[0])
    if argv[1] == "--liste":
        for k, v in lister(f).items():
            print(f"{k} = {v}")
        return 0
    code = 0
    for paire in argv[1:]:
        if "=" not in paire:
            print(X("cli_paire", "« {p} » : attendu cle=valeur", p=paire))
            code = 2
            continue
        k, v = paire.split("=", 1)
        try:
            avant, apres, change = ecrire(f, k, v)
            print(f"{k} : {avant if avant is not None else 'défaut'} -> {apres if apres is not None else 'défaut'}"
                  + ("" if change else " (déjà en place)"))
        except (Refus, sqlite3.Error) as e:
            print(e)
            code = 1
    return code


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
