"""Relit un combat d'Astresang coup par coup, depuis ses journaux (cahier 5.8, étape D1a-14).

Le serveur note chaque combat dans bases\\combats.db (Journaux/Combats/JournalCombats.cs) : la case
de départ et la fiche de chaque combattant, chaque tour, chaque déplacement (le chemin case par
case), chaque sort (sa case, sa cible, critique ou non) et ce qu'il a changé (PV, cases, PA, PM,
morts), la fin et les gains. Les vieux combats à plusieurs ou signalés sont rangés dans
bases\\archives\\combats\\combats-AAAA-MM.db : ce script les y cherche aussi.

Les sorts sont nommés par la base de référence Dofus (reference-dofus)
quand elle est là. Lecture seule. Exemples :
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_combat.py              (les 20 derniers combats)
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_combat.py 12           (le combat n°12 en entier)
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_combat.py --personnage 4242 --nombre 50
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_combat.py 12 --base <atelier>\\bases\\combats.db
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_combat.py 12 --json   (tout en JSON, pour un autre outil)
"""
from __future__ import annotations

import argparse
import json
import sqlite3
import sys
from datetime import datetime, timezone
from pathlib import Path

BASE = r"bases\combats.db"
REFERENCE = Path(r"reference-dofus")

GENRES = {"monstres": "contre monstres", "defi": "défi", "kolizeum": "Kolizéum", "entrainement": "entraînement"}
EQUIPES = {0: "bleu", 1: "rouge"}


def charger_sorts() -> dict[int, str]:
    """Noms des sorts par identifiant, si la base de référence est là."""
    try:
        return {int(s["id"]): s.get("nom") or "" for s in
                json.loads((REFERENCE / "sorts.json").read_text(encoding="utf-8"))}
    except (OSError, ValueError, KeyError):
        return {}


def charger_monstres() -> dict[int, str]:
    """Noms des monstres par identifiant (le serveur ne connaît souvent que « Monster_4046 »)."""
    try:
        return {int(m["id"]): m.get("nom") or "" for m in
                json.loads((REFERENCE / "monstres.json").read_text(encoding="utf-8"))}
    except (OSError, ValueError, KeyError):
        return {}


def ouvrir(chemin: Path) -> sqlite3.Connection:
    c = sqlite3.connect(f"file:{chemin.as_posix()}?mode=ro", uri=True)
    c.row_factory = sqlite3.Row
    return c


def bases(base: Path) -> list[Path]:
    """La base vivante, puis les archives de la plus récente à la plus ancienne."""
    archives = base.parent / "archives" / "combats"
    liste = [base] if base.exists() else []
    if archives.is_dir():
        liste += sorted(archives.glob("combats-????-??.db"), reverse=True)
    return liste


def heure(texte: str | None) -> str:
    if not texte:
        return "?"
    d = datetime.strptime(texte, "%Y-%m-%dT%H:%M:%S.%fZ").replace(tzinfo=timezone.utc).astimezone()
    return d.strftime("%d/%m/%Y %H:%M:%S")


def duree(debut: str, fin: str | None) -> str:
    if not fin:
        return "pas fini"
    f = "%Y-%m-%dT%H:%M:%S.%fZ"
    s = int((datetime.strptime(fin, f) - datetime.strptime(debut, f)).total_seconds())
    return f"{s // 60} min {s % 60:02d} s"


def resultat(c: sqlite3.Row) -> str:
    if c["Gagnant"] == "bleu":
        return "gagné par les bleus"
    if c["Gagnant"] == "rouge":
        return "gagné par les rouges"
    if c["Gagnant"] == "annule":
        return "annulé par le staff (ni gagnant ni gain)"
    return "pas fini (serveur arrêté pendant le combat ?)"


def lister(base: Path, personnage: int, nombre: int) -> None:
    if not base.exists():
        sys.exit(f"Pas de base : {base}")
    with ouvrir(base) as c:
        sql = ("SELECT c.*, (SELECT COUNT(*) FROM Evenements e WHERE e.Combat = c.Id) AS Lignes, "
               "(SELECT GROUP_CONCAT(Nom || '|' || MonstreId, ',') FROM Combattants k WHERE k.Combat = c.Id AND k.Equipe = 1) AS Rouges, "
               "(SELECT IFNULL(MAX(Ronde), 0) FROM Evenements e WHERE e.Combat = c.Id) AS DerniereRonde "
               "FROM Combats c " + ("WHERE Personnages LIKE ? " if personnage else "") + "ORDER BY Id DESC LIMIT ?")
        args = ([f"% {personnage} %"] if personnage else []) + [nombre]
        lignes = c.execute(sql, args).fetchall()
    if not lignes:
        print("Aucun combat dans le journal.")
        return
    monstres = charger_monstres()

    def rouges(texte: str | None) -> str:
        noms = []
        for morceau in (texte or "").split(","):
            nom, _, mid = morceau.rpartition("|")
            noms.append(monstres.get(int(mid or 0)) if nom.startswith("Monster_") and monstres.get(int(mid or 0)) else nom)
        return ", ".join(n for n in noms if n) or "?"

    for r in lignes:
        garde = " · GARDÉ" if r["Garde"] else ""
        signale = " · signalé" if r["SignaleLe"] else ""
        print(f"n°{r['Id']:<6} {heure(r['Debut'])}  {GENRES.get(r['Genre'], r['Genre']):<15} "
              f"{max(r['Rondes'], r['DerniereRonde']):>3} ronde(s)  {resultat(r):<22} {r['Lignes']:>5} lignes  "
              f"contre : {rouges(r['Rouges'])}{garde}{signale}")


def trouver(base: Path, numero: int) -> tuple[Path, sqlite3.Connection, sqlite3.Row] | None:
    for chemin in bases(base):
        c = ouvrir(chemin)
        r = c.execute("SELECT * FROM Combats WHERE Id = ?", (numero,)).fetchone()
        if r:
            return chemin, c, r
        c.close()
    return None


def fiche_texte(k: dict, sorts: dict[int, str]) -> str:
    f = json.loads(k["Fiche"] or "{}")
    if k["Monstre"]:
        qui = f"monstre {k['MonstreId']}, grade {k['Grade']}"
    elif k["Personnage"]:
        qui = f"personnage {k['Personnage']}"
    else:
        qui = "invocation"
    morceaux = [f"{EQUIPES.get(k['Equipe'], k['Equipe']):<5} {k['Nom']} ({qui}, id {k['Id']}) niv. {k['Niveau']}",
                f"case {k['CaseDepart']}", f"{f.get('pv', '?')}/{f.get('pvMax', '?')} PV",
                f"{f.get('pa', '?')} PA", f"{f.get('pm', '?')} PM", f"initiative {f.get('initiative', '?')}"]
    texte = ", ".join(morceaux)
    if f.get("sorts"):
        texte += "\n        sorts : " + ", ".join(
            f"{sorts.get(s, '') or 'sort'} ({s} g{g})" for s, g in f["sorts"])
    return texte


def lire(base: Path, numero: int, en_json: bool) -> None:
    trouve = trouver(base, numero)
    if not trouve:
        sys.exit(f"Combat n°{numero} introuvable (ni dans {base}, ni dans ses archives).")
    chemin, c, combat = trouve
    combattants = c.execute("SELECT * FROM Combattants WHERE Combat = ? ORDER BY Equipe, Id", (numero,)).fetchall()
    evenements = c.execute("SELECT * FROM Evenements WHERE Combat = ? ORDER BY N", (numero,)).fetchall()
    c.close()

    if en_json:
        print(json.dumps({
            "fichier": str(chemin),
            "combat": dict(combat),
            "combattants": [dict(k) | {"Fiche": json.loads(k["Fiche"])} for k in combattants],
            "evenements": [dict(e) | {"Donnees": json.loads(e["Donnees"])} for e in evenements],
        }, ensure_ascii=False, indent=1))
        return

    sorts = charger_sorts()
    monstres = charger_monstres()
    combattants = [dict(k) for k in combattants]
    for k in combattants:
        if k["Monstre"] and monstres.get(k["MonstreId"]) and (not k["Nom"] or k["Nom"].startswith("Monster_")):
            k["Nom"] = monstres[k["MonstreId"]]
    # Deux monstres du même nom : on ajoute leur id pour les distinguer.
    vus = [k["Nom"] for k in combattants]
    noms = {k["Id"]: (f"{k['Nom']} {k['Id']}" if vus.count(k["Nom"]) > 1 else k["Nom"]) for k in combattants}

    def nom(i: int) -> str:
        return noms.get(i, f"#{i}") if i else "personne"

    def nom_sort(s: int) -> str:
        if s == 0:
            return "l'arme"
        n = sorts.get(s)
        return f"{n} ({s})" if n else f"sort {s}"

    print(f"Combat n°{numero} — {GENRES.get(combat['Genre'], combat['Genre'])}"
          f"{' (à plusieurs)' if combat['APlusieurs'] else ''} — {resultat(combat)}")
    print(f"  {heure(combat['Debut'])} → {heure(combat['Fin'])} ({duree(combat['Debut'], combat['Fin'])}), "
          f"{combat['Rondes']} ronde(s), carte {combat['Carte']} (monde {combat['CarteDuMonde']}), "
          f"n° du serveur {combat['CombatServeur']}")
    if chemin != base:
        print(f"  Rangé dans l'archive {chemin.name}")
    if combat["Garde"]:
        print(f"  GARDÉ sans limite par {combat['GardePar']}" + (f" : {combat['GardeMotif']}" if combat["GardeMotif"] else ""))
    if combat["SignaleLe"]:
        print(f"  Signalé le {heure(combat['SignaleLe'])}")
    if combat["SanctionJusquA"]:
        print(f"  Lié à une sanction jusqu'à {combat['SanctionJusquA']}")

    print("\nCombattants au départ")
    for k in combattants:
        print("  " + fiche_texte(k, sorts))

    ronde = None
    for e in evenements:
        d = json.loads(e["Donnees"])
        g = e["Genre"]
        if e["Ronde"] != ronde and g not in ("fin", "gains"):
            ronde = e["Ronde"]
            print(f"\nRonde {ronde}")
        qui = nom(e["Qui"])
        if g == "debut":
            ordre = " → ".join(nom(i) for i in d.get("ordre", []))
            print(f"  Début ({d.get('regles')}), ordre de jeu : {ordre}"
                  + (f", graine {d['graine']} (rejouable : voir docs/fight.md)" if "graine" in d else ""))
        elif g == "tour":
            print(f"  [{qui}] début du tour : {d['pv']} PV, {d['pa']} PA, {d['pm']} PM, case {d['case']}")
        elif g == "fin_tour":
            print(f"  [{qui}] fin du tour : {d['pv']} PV, {d['pa']} PA, {d['pm']} PM, case {d['case']}")
        elif g == "deplacement":
            chemin_txt = " → ".join(str(x) for x in d["chemin"])
            print(f"  [{qui}] marche : {chemin_txt} ({d['pm'][0] - d['pm'][1]} PM, reste {d['pm'][1]})")
        elif g in ("conduite", "piege"):
            cible = f" sur {nom(d['cible'])}" if d.get("cible") else ""
            quoi = "son sort de comportement" if g == "conduite" else "un piège ou un glyphe"
            print(f"  [{qui}] {quoi} : {nom_sort(d['sort'])}, grade {d['grade']}, case {d['case']}{cible}")
        elif g == "sort":
            cible = f" sur {nom(d['cible'])}" if d.get("cible") else " (case vide)"
            crit = ", CRITIQUE" if d.get("critique") else ""
            print(f"  [{qui}] lance {nom_sort(d['sort'])}, grade {d['grade']}, depuis la case {d.get('depuis')} "
                  f"vers la case {d['case']}{cible}{crit} ({d['pa'][0] - d['pa'][1]} PA, reste {d['pa'][1]})")
        elif g == "effets":
            for x in d:
                morceaux = []
                for cle, libelle in (("pv", "PV"), ("pvMax", "PV max"), ("case", "case"), ("pa", "PA"),
                                     ("pm", "PM"), ("bouclier", "bouclier")):
                    if cle in x:
                        morceaux.append(f"{libelle} {x[cle][0]} → {x[cle][1]}")
                if x.get("mort"):
                    morceaux.append("MORT")
                if x.get("revient"):
                    morceaux.append("revient à la vie")
                print(f"      → {nom(x['id'])} : {', '.join(morceaux)}")
        elif g == "arrivee":
            noms[e["Qui"]] = d.get("nom") or noms.get(e["Qui"], "")
            par = f", invoqué par {nom(d['invocateur'])}" if d.get("invocateur") else ""
            print(f"  + {nom(e['Qui'])} arrive en case {d['case']} (équipe {EQUIPES.get(d['equipe'], d['equipe'])}{par})")
        elif g == "depart":
            print(f"  - {qui} quitte le combat")
        elif g == "fin":
            print(f"\nFin : {'gagné par les bleus' if d['gagnant'] == 'bleu' else 'gagné par les rouges'}, "
                  f"{d['rondes']} ronde(s)")
        elif g == "gains":
            print(f"  Gains de {nom(d['personnage'])} : {'gagné' if d['gagne'] else 'perdu'}, "
                  f"+{d['xp']} XP, +{d['kamas']} kamas")
        elif g == "abandon":
            print(f"  [{qui}] ABANDONNE{' (depuis la liste des personnages)' if d.get('dehors') else ''}")
        elif g == "staff_gagne":
            print(f"  [staff] fait gagner les {'rouges' if d['camp'] == 'rouge' else 'bleus'} (.gagner)")
        elif g == "annule":
            print(f"\nFin : annulé par le staff (.annuler), ni gagnant ni gain, {d['rondes']} ronde(s)")
        else:
            print(f"  [{qui}] {g} : {e['Donnees']}")


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")
    p = argparse.ArgumentParser(description="Relit les journaux de combat d'Astresang.")
    p.add_argument("numero", nargs="?", type=int, help="le n° du combat à relire en entier")
    p.add_argument("--base", default=BASE, help=f"la base des combats (défaut : {BASE})")
    p.add_argument("--personnage", type=int, default=0, help="seulement les combats de ce personnage")
    p.add_argument("--nombre", type=int, default=20, help="combien de combats dans la liste")
    p.add_argument("--json", action="store_true", help="le combat en JSON")
    a = p.parse_args()

    base = Path(a.base)
    if a.numero is None:
        lister(base, a.personnage, a.nombre)
    else:
        lire(base, a.numero, a.json)


if __name__ == "__main__":
    main()
