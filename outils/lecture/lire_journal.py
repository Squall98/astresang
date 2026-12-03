"""Résume le journal du client d'Astresang (mod AstresangJournal, cahier 11.3).

Lit <client>\\UserData\\Journal\\ : les sessions (session-AAAAMMJJ-HHMMSS.log et .json, 10 au
plus) et affiche :
  1. une ligne par session : début, durée, fin (normale, anormale, en cours), en jeu ou non,
     nombre d'erreurs, réseau (connexions / ratées / coupures / échecs d'authentification), gels,
     temps des étapes du lancement, durée de la fermeture ;
  2. les erreurs regroupées sur toutes les sessions (une ligne « (xN depuis …) » du journal compte
     pour N), avec leur signature : niveau, catégorie et 3 premières fonctions de la pile, nommées
     par la carte du client (missions\\carte-du-client\\carte\\carte.db) quand elle est là.

Lecture seule. Exemples :
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_journal.py
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_journal.py --client "<copie du client>"
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_journal.py --dossier <un dossier Journal> --erreurs 40
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_journal.py --json   (tout en JSON, pour un autre outil)
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sqlite3
import sys
from collections import OrderedDict
from dataclasses import dataclass, field

CLIENT = r"Cliente 3.6.10.11"
CARTE = r"carte.db"

LIGNE = re.compile(r"^(?P<h>\d\d:\d\d:\d\d\.\d{3}) \| (?P<niv>[A-Z]+) \| (?P<cat>[a-z]+) \| (?P<txt>.*?)(?: \| carte=(?P<carte>\d+))?$")
COMPTE = re.compile(r"^(?P<base>.*) \(x(?P<n>\d+) depuis (?P<depuis>\d\d:\d\d:\d\d)\)$")
PILE = "    à "
NIVEAUX_ERREUR = ("GEL", "EXCEPTION", "ERREUR", "AVERT")

# Étapes du lancement montrées dans le tableau (nom dans le résumé → en-tête de colonne).
ETAPES = OrderedDict([
    ("melonloader_mods", "mods"),
    ("mods_initialises", "il2cpp"),
    ("premiere_image", "image"),
    ("donnees_chargees", "données"),
    ("ecran_selection", "sélection"),
    ("premiere_carte", "en jeu"),
])


@dataclass
class Erreur:
    niveau: str
    categorie: str
    texte: str
    pile: list[str] = field(default_factory=list)
    total: int = 0
    sessions: set = field(default_factory=set)
    premiere: str = ""
    derniere: str = ""
    cartes: set = field(default_factory=set)


def cle_texte(t: str) -> str:
    """Le texte sans ce qui change d'une fois à l'autre (numéros de connexion, durées)."""
    t = re.sub(r"#\d+", "", t)
    t = re.sub(r"\b\d+ ms\b", "N ms", t)
    return t


def lire_log(chemin: str, session: str, erreurs: dict[str, Erreur]) -> dict:
    """Lit un journal : ses erreurs (dans `erreurs`) et quelques repères (renvoyés)."""
    infos = {"lignes": 0, "etapes": [], "premiere": None, "derniere": None, "plafonne": False}
    serie_cle, serie_n = None, 0
    courante: Erreur | None = None
    with open(chemin, encoding="utf-8", errors="replace") as f:
        for brute in f:
            l = brute.rstrip("\r\n")
            if l.startswith("# …"):
                infos["plafonne"] = True
                continue
            if l.startswith(PILE):
                if courante is not None and len(courante.pile) < 12 and serie_n == 1:
                    courante.pile.append(l[len(PILE):])
                continue
            m = LIGNE.match(l)
            if not m:
                continue
            infos["lignes"] += 1
            h, niv, cat, txt = m["h"], m["niv"], m["cat"], m["txt"]
            infos["premiere"] = infos["premiere"] or h
            infos["derniere"] = h
            if niv == "ETAPE":
                infos["etapes"].append((h, cat, txt))
            if niv not in NIVEAUX_ERREUR:
                courante = None
                serie_cle, serie_n = None, 0
                continue
            c = COMPTE.match(txt)
            if c:
                cle = f"{niv}|{cat}|{cle_texte(c['base'])}"
                n = int(c["n"])
                if cle == serie_cle and cle in erreurs:
                    e = erreurs[cle]
                    e.total += n - serie_n
                    e.derniere = f"{session[8:]} {h}"
                    serie_n = n
                    continue
                txt = c["base"]  # compte sans sa première ligne (journal plafonné) : on le prend tel quel
            cle = f"{niv}|{cat}|{cle_texte(txt)}"
            e = erreurs.get(cle)
            if e is None:
                e = erreurs[cle] = Erreur(niv, cat, txt, premiere=f"{session[8:]} {h}")
            n = int(c["n"]) if c else 1
            e.total += n
            e.sessions.add(session)
            e.derniere = f"{session[8:]} {h}"
            if m["carte"]:
                e.cartes.add(m["carte"])
            courante = e if not e.pile else None
            serie_cle, serie_n = cle, n
    return infos


class Carte:
    """Noms des fonctions d'une pile, pris dans la carte du client (si elle est là)."""

    def __init__(self, chemin: str):
        self.db = None
        if chemin and os.path.exists(chemin):
            try:
                self.db = sqlite3.connect(f"file:{chemin}?mode=ro", uri=True)
            except sqlite3.Error:
                self.db = None

    def nommer(self, fonction: str) -> str:
        """« ecg.vpl (UnityWebRequest a) » → « ecg.vpl [Il2Cpp.ecg, RVA 0x15ED160, « texte utilisé »] »."""
        if self.db is None:
            return fonction
        tete = fonction.split(" (")[0].split("(")[0]
        m = re.match(r"^(?P<type>.+?)[.:](?P<meth><?[\w`<>]+>?\w*)$", tete)
        if not m:
            return fonction
        type_complet, meth = m["type"], m["meth"]
        nom_court = re.split(r"[.+]", type_complet)[-1]
        try:
            r = self.db.execute(
                "SELECT t.complet, t.nom_mod, m.rva FROM methodes m JOIN types t ON t.id = m.type_id "
                "WHERE t.nom = ? AND m.nom = ? AND m.rva > 0 ORDER BY (t.complet = ?) DESC LIMIT 1",
                (nom_court, meth, type_complet)).fetchone()
            if not r:
                return fonction
            complet, nom_mod, rva = r
            texte = self.db.execute(
                "SELECT x.texte FROM textes_utilises u JOIN textes x ON x.id = u.texte_id WHERE u.de = ? "
                "ORDER BY length(x.texte) DESC LIMIT 1", (rva,)).fetchone()
            sup = f"{nom_mod or complet}, RVA 0x{rva:X}"
            if texte and texte[0].strip():
                t = texte[0].strip().replace("\n", " ")
                sup += f", « {t[:60]}{'…' if len(t) > 60 else ''} »"
            return f"{fonction}  [{sup}]"
        except sqlite3.Error:
            return fonction


def signature(e: Erreur) -> list[str]:
    """Les 3 premières fonctions de la pile (le séparateur « --- » sauté)."""
    return [f for f in e.pile if f != "---"][:3]


def secondes(v) -> str:
    if v is None:
        return "-"
    return f"{v:.1f}"


def resumer(dossier: str, nb: int, carte: Carte) -> dict:
    noms = sorted(f[:-4] for f in os.listdir(dossier) if f.startswith("session-") and f.endswith(".log"))[-nb:]
    erreurs: dict[str, Erreur] = {}
    sessions = []
    for nom in noms:
        log = os.path.join(dossier, nom + ".log")
        infos = lire_log(log, nom, erreurs)
        resume = {}
        js = os.path.join(dossier, nom + ".json")
        if os.path.exists(js):
            try:
                with open(js, encoding="utf-8") as f:
                    resume = json.load(f)
            except (OSError, ValueError):
                resume = {}
        sessions.append({"session": nom, "resume": resume, "log": infos})
    return {"dossier": dossier, "sessions": sessions, "erreurs": erreurs, "carte": carte}


def reseau(j: dict) -> str:
    """« 3c 1r 2d 0a » : connexions, ratées, coupures, échecs d'authentification (étape 2 du journal)."""
    n = j.get("reseau")
    if n is None:
        return "-"
    return (f"{n.get('connexions', 0)}c {n.get('connexions_ratees', 0)}r "
            f"{n.get('deconnexions', 0)}d {n.get('echecs_authentification', 0)}a")


def gels(j: dict) -> str:
    g = j.get("gels")
    if g is None:
        return "-"
    if not g.get("nombre"):
        return "0"
    return f"{g['nombre']} (max {g.get('plus_long_s', 0):.1f} s)"


def afficher(r: dict, nb_erreurs: int) -> None:
    sessions = r["sessions"]
    print(f"Journal du client : {r['dossier']}  ({len(sessions)} session(s))\n")
    if not sessions:
        print("Aucune session : le mod AstresangJournal n'est pas posé, ou le jeu n'a pas été lancé.")
        return

    entetes = ["session", "durée", "fin", "jeu", "erreurs", "réseau", "gels"] + list(ETAPES.values()) + ["fermeture"]
    lignes = []
    for s in sessions:
        j, log = s["resume"], s["log"]
        err = j.get("erreurs", {})
        lanc = j.get("lancement", {})
        fin = j.get("fin") or "sans résumé"
        if fin == "en_cours":
            fin = "en cours"
        if log["plafonne"]:
            fin += " (plafonné)"
        lignes.append([
            s["session"][8:],
            f"{j.get('duree_s', 0):.0f} s" if j else "-",
            fin,
            "oui" if j.get("en_jeu") else "non",
            f"{err.get('EXCEPTION', 0)}X {err.get('ERREUR', 0)}E {err.get('AVERT', 0)}A",
            reseau(j),
            gels(j),
            *[secondes(lanc.get(k)) for k in ETAPES],
            secondes(j.get("fermeture_s")),
        ])
    larg = [max(len(str(x)) for x in col) for col in zip(entetes, *lignes)]
    print("  ".join(h.ljust(w) for h, w in zip(entetes, larg)))
    print("  ".join("-" * w for w in larg))
    for l in lignes:
        print("  ".join(str(x).ljust(w) for x, w in zip(l, larg)))
    print("(étapes du lancement en secondes depuis le lancement du processus ; fermeture = de la demande au dernier signe de vie ;")
    print(" réseau = connexions, ratées, coupures, échecs d'authentification ; les derniers messages réseau sont dans le .log, sous chaque erreur et chaque gel)")

    anormales = [s for s in sessions if s["resume"].get("fin") == "anormale"]
    for s in anormales:
        print(f"\n! {s['session'][8:]} : {s['resume'].get('fin_detail')}")

    erreurs = sorted(r["erreurs"].values(), key=lambda e: (NIVEAUX_ERREUR.index(e.niveau), -e.total))
    print(f"\nErreurs regroupées ({len(erreurs)} différentes, {sum(e.total for e in erreurs)} en tout) :")
    for e in erreurs[:nb_erreurs]:
        cartes = f", cartes {', '.join(sorted(e.cartes)[:3])}" if e.cartes else ""
        print(f"\n  {e.niveau:<9} {e.categorie:<8} x{e.total} dans {len(e.sessions)} session(s) ({e.premiere} → {e.derniere}{cartes})")
        print(f"    {e.texte[:300]}")
        for f in signature(e):
            print(f"      à {r['carte'].nommer(f)}")
    if len(erreurs) > nb_erreurs:
        print(f"\n  … et {len(erreurs) - nb_erreurs} autre(s) (--erreurs N pour tout voir)")


def en_json(r: dict) -> str:
    return json.dumps({
        "dossier": r["dossier"],
        "sessions": [{"session": s["session"], **s["resume"], "lignes": s["log"]["lignes"], "plafonne": s["log"]["plafonne"]} for s in r["sessions"]],
        "erreurs": [{
            "niveau": e.niveau, "categorie": e.categorie, "texte": e.texte, "total": e.total,
            "sessions": len(e.sessions), "premiere": e.premiere, "derniere": e.derniere,
            "signature": [r["carte"].nommer(f) for f in signature(e)], "cartes": sorted(e.cartes),
        } for e in sorted(r["erreurs"].values(), key=lambda e: -e.total)],
    }, ensure_ascii=False, indent=2)


def main() -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except (AttributeError, ValueError):
        pass
    p = argparse.ArgumentParser(description="Résume le journal du client (UserData\\Journal).")
    p.add_argument("--client", default=CLIENT, help=f"dossier du client (défaut : {CLIENT})")
    p.add_argument("--dossier", help="dossier Journal à lire directement (remplace --client)")
    p.add_argument("--sessions", type=int, default=10, help="nombre de sessions (défaut : 10)")
    p.add_argument("--erreurs", type=int, default=15, help="nombre d'erreurs regroupées affichées (défaut : 15)")
    p.add_argument("--carte", default=CARTE, help="carte du client pour nommer les fonctions ('' pour s'en passer)")
    p.add_argument("--json", action="store_true", help="sortie JSON")
    a = p.parse_args()

    dossier = a.dossier or os.path.join(a.client, "UserData", "Journal")
    if not os.path.isdir(dossier):
        print(f"Dossier introuvable : {dossier}", file=sys.stderr)
        return 1
    r = resumer(dossier, a.sessions, Carte(a.carte))
    if a.json:
        print(en_json(r))
    else:
        afficher(r, a.erreurs)
    return 0


if __name__ == "__main__":
    sys.exit(main())
