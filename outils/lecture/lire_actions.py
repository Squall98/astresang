"""Résume les actions non gérées du serveur d'Astresang (cahier 5.8 et 5.9).

Le serveur note dans paquetes.db (table ActionsNonGerees) tout ce qu'il ne sait pas faire,
regroupé : objet sans effet, effet de sort sans gestionnaire, PNJ muet, message du jeu que rien ne
traite. Une même chose qui rate mille fois = une ligne avec un compteur.

Affiche par type, de la plus fréquente à la moins fréquente : le nombre de fois, la clé (ce qui
regroupe), la dernière carte et les exemples. Les sorts et objets sont nommés par la base de
référence Dofus (reference-dofus) quand elle est là.

Lecture seule. Exemples :
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_actions.py
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_actions.py --type pnj --type objet
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_actions.py --base <atelier>\\bases\\paquetes.db
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_actions.py --depuis 2026-10-28 --cherche 1160
  "C:\\Program Files\\Python314\\python.exe" outils\\lire_actions.py --json   (tout en JSON, pour un autre outil)
"""
from __future__ import annotations

import argparse
import json
import re
import sqlite3
import sys
from pathlib import Path

BASE = r"bases\paquetes.db"
REFERENCE = Path(r"reference-dofus")

# Types écrits par le serveur (Journaux/ActionsNonGerees.cs) → titre affiché.
TYPES = {
    "objet": ("objeto", "Objets sans effet"),
    "effet": ("efecto", "Effets de sort sans gestionnaire"),
    "pnj": ("pnj", "PNJ muets"),
    "paquet": ("paquete", "Messages du jeu non traités"),
}
ORDRE = ["objeto", "efecto", "pnj", "paquete"]


def charger_noms() -> tuple[dict[int, str], dict[int, str]]:
    """Noms des sorts et des objets par identifiant, si la base de référence est là."""
    sorts: dict[int, str] = {}
    objets: dict[int, str] = {}
    try:
        for s in json.loads((REFERENCE / "sorts.json").read_text(encoding="utf-8")):
            sorts[int(s["id"])] = s.get("nom") or ""
        for o in json.loads((REFERENCE / "objets.json").read_text(encoding="utf-8")):
            objets[int(o["id"])] = o.get("nom") or ""
    except (OSError, ValueError, KeyError):
        pass
    return sorts, objets


def nommer(texte: str, sorts: dict[int, str], objets: dict[int, str]) -> str:
    """Ajoute le nom après « hechizo N » et « objeto N »."""
    def sort(m: re.Match) -> str:
        nom = sorts.get(int(m.group(1)))
        return f"{m.group(0)} ({nom})" if nom else m.group(0)

    def objet(m: re.Match) -> str:
        nom = objets.get(int(m.group(1)))
        return f"{m.group(0)} ({nom})" if nom else m.group(0)

    texte = re.sub(r"hechizo (\d+)", sort, texte)
    return re.sub(r"objeto (\d+)", objet, texte)


def lire(base: str) -> list[dict]:
    if not Path(base).exists():
        sys.exit(f"Base introuvable : {base}")
    c = sqlite3.connect(f"file:{base}?mode=ro", uri=True)
    c.row_factory = sqlite3.Row
    try:
        lignes = c.execute(
            "SELECT Tipo, Clave, Detalle, Ejemplos, Veces, Primera, Ultima, MapId, PersonajeId, Estado "
            "FROM ActionsNonGerees ORDER BY Veces DESC, Ultima DESC").fetchall()
    except sqlite3.OperationalError:
        sys.exit("Aucune action non gérée notée dans cette base (table ActionsNonGerees absente).")
    sortie = [dict(l) for l in lignes]
    c.close()
    return sortie


def main() -> None:
    p = argparse.ArgumentParser(description="Actions non gérées du serveur, regroupées.")
    p.add_argument("--base", default=BASE, help="paquetes.db à lire (défaut : le vrai serveur)")
    p.add_argument("--type", action="append", choices=sorted(TYPES), help="seulement ce type (répétable)")
    p.add_argument("--depuis", help="seulement ce qui est arrivé depuis cette date (AAAA-MM-JJ)")
    p.add_argument("--cherche", help="seulement les lignes dont la clé ou les exemples contiennent ce texte")
    p.add_argument("--max", type=int, default=30, help="lignes par type (défaut 30)")
    p.add_argument("--json", action="store_true", help="tout en JSON")
    a = p.parse_args()

    lignes = lire(a.base)
    if a.type:
        voulus = {TYPES[t][0] for t in a.type}
        lignes = [l for l in lignes if l["Tipo"] in voulus]
    if a.depuis:
        lignes = [l for l in lignes if l["Ultima"] >= a.depuis]
    if a.cherche:
        t = a.cherche.lower()
        lignes = [l for l in lignes if t in l["Clave"].lower() or t in l["Ejemplos"].lower()]

    if a.json:
        json.dump(lignes, sys.stdout, ensure_ascii=False, indent=1)
        print()
        return

    sorts, objets = charger_noms()
    titres = {v[0]: v[1] for v in TYPES.values()}
    total = sum(l["Veces"] for l in lignes)
    print(f"Actions non gérées : {len(lignes)} différentes, {total} fois en tout ({a.base})")
    for tipo in ORDRE + sorted({l["Tipo"] for l in lignes} - set(ORDRE)):
        du_type = [l for l in lignes if l["Tipo"] == tipo]
        if not du_type:
            continue
        print(f"\n== {titres.get(tipo, tipo)} : {len(du_type)} ({sum(l['Veces'] for l in du_type)} fois)")
        for l in du_type[: a.max]:
            derniere = l["Ultima"][:16].replace("T", " ")
            carte = f", carte {l['MapId']}" if l["MapId"] else ""
            print(f"  x{l['Veces']:<5} {nommer(l['Clave'], sorts, objets)}   [dernière {derniere} UTC{carte}]")
            if l["Ejemplos"]:
                print(f"         ex. : {nommer(l['Ejemplos'], sorts, objets)}")
        if len(du_type) > a.max:
            print(f"  … et {len(du_type) - a.max} autre(s) (--max)")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
