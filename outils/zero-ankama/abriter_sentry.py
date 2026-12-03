"""Met à l'abri les rapports Sentry en attente du client Dofus (zéro Ankama, étape D0-01).

Le client garde dans %USERPROFILE%\\AppData\\LocalLow\\Ankama\\Dofus les rapports qu'il n'a pas pu
envoyer au Sentry d'Ankama (o89945.ingest.us.sentry.io) et les renvoie au lancement suivant.
Ils contiennent le nom du PC, son modèle, le fuseau et des morceaux du journal du jeu.

Ce script les déplace hors de portée du jeu, sans rien perdre :
copie -> vérification SHA-256 fichier par fichier -> seulement ensuite retrait de l'original.

    python abriter_sentry.py --vers <dossier>          # fait le déplacement
    python abriter_sentry.py --vers <dossier> --essai  # dit seulement ce qu'il ferait
"""
import argparse
import datetime
import hashlib
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

SOURCE = Path(os.environ["USERPROFILE"]) / "AppData" / "LocalLow" / "Ankama" / "Dofus"
# Ce que le SDK recrée tout seul au lancement suivant : on prend tout.
A_ABRITER = ["Sentry", "SentryNative", "sentry-unity.lock"]


def sha256(chemin: Path) -> str:
    h = hashlib.sha256()
    with chemin.open("rb") as f:
        for bloc in iter(lambda: f.read(1 << 20), b""):
            h.update(bloc)
    return h.hexdigest()


def jeu_lance() -> bool:
    sortie = subprocess.run(["tasklist", "/NH"], capture_output=True, text=True,
                            stdin=subprocess.DEVNULL).stdout.lower()
    return "dofus.exe" in sortie or "crashpad_handler.exe" in sortie


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    p = argparse.ArgumentParser()
    p.add_argument("--vers", required=True, help="dossier d'abri (créé s'il manque)")
    p.add_argument("--essai", action="store_true", help="ne rien déplacer")
    a = p.parse_args()

    if jeu_lance():
        print("Le jeu tourne : ferme Dofus.exe d'abord (sinon il réécrit ses rapports).")
        return 2

    fichiers = []
    for nom in A_ABRITER:
        racine = SOURCE / nom
        if racine.is_file():
            fichiers.append(racine)
        elif racine.is_dir():
            fichiers += [f for f in racine.rglob("*") if f.is_file()]
    if not fichiers:
        print("Rien à abriter : aucun rapport Sentry en attente.")
        return 0

    abri = Path(a.vers) / datetime.datetime.now().strftime("%Y-%m-%d_%H%M%S")
    print(f"{len(fichiers)} fichier(s), {sum(f.stat().st_size for f in fichiers)} octets -> {abri}")
    if a.essai:
        for f in fichiers:
            print("  ", f.relative_to(SOURCE))
        return 0

    liste = []
    for f in fichiers:
        rel = f.relative_to(SOURCE)
        cible = abri / rel
        cible.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(f, cible)
        avant, apres = sha256(f), sha256(cible)
        if avant != apres:
            print(f"ÉCHEC de la copie de {rel} : rien n'est retiré.")
            return 1
        liste.append({"fichier": str(rel), "octets": f.stat().st_size, "sha256": avant})

    (abri / "liste.json").write_text(json.dumps(liste, ensure_ascii=False, indent=1), encoding="utf-8")
    # Tout est copié et vérifié : on retire les originaux, puis les dossiers devenus vides.
    for f in fichiers:
        f.unlink()
    for nom in A_ABRITER:
        racine = SOURCE / nom
        if racine.is_dir():
            for d in sorted((d for d in racine.rglob("*") if d.is_dir()), key=lambda d: -len(d.parts)):
                d.rmdir()
            racine.rmdir()
    print(f"Fait : {len(liste)} fichier(s) copiés, vérifiés (SHA-256) puis retirés de la file du jeu.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
