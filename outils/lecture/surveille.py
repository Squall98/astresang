"""Lance un long essai et le surveille, pour qu'un plantage ne passe plus inaperçu pendant 20 minutes.

    python outils\\surveille.py --sortie essais\\lot.log [--journal autre.txt] [--silence 300] [--relances 1] -- commande args...

La sortie de la commande va dans --sortie ; l'état dans <sortie>.etat, à lire à tout moment :
EN-COURS, FINI, PLANTE-AU-DEMARRAGE, PLANTE ou SILENCE.
Ce script se termine dès que quelque chose demande de regarder : lancé en fond, sa fin réveille la conversation.

Code rendu :
    0  fini sans erreur
    2  planté dans la première minute : relancer ne sert à rien, le script est à corriger
    3  planté plus tard, relances épuisées
    4  rien de neuf depuis --silence secondes : la commande tourne encore, à regarder (pid dans .etat)
"""
import argparse
import subprocess
import sys
import time
from pathlib import Path

DEMARRAGE_S = 60


def fin_du_fichier(chemin, lignes=20):
    try:
        return "\n".join(Path(chemin).read_text("utf-8", errors="replace").splitlines()[-lignes:])
    except OSError:
        return ""


def taille(chemin):
    try:
        return Path(chemin).stat().st_size
    except OSError:
        return -1


def main():
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    ap = argparse.ArgumentParser(description="Lance un long essai et le surveille.")
    ap.add_argument("--sortie", required=True, help="fichier où va la sortie de la commande")
    ap.add_argument("--journal", help="autre fichier qui montre l'avancée, en plus de la sortie")
    ap.add_argument("--silence", type=int, default=300, help="secondes sans rien de neuf avant d'alerter")
    ap.add_argument("--relances", type=int, default=1, help="relances après un plantage hors du démarrage")
    ap.add_argument("commande", nargs=argparse.REMAINDER, help="-- puis la commande")
    a = ap.parse_args()
    commande = a.commande[1:] if a.commande[:1] == ["--"] else a.commande
    if not commande:
        ap.error("il manque la commande, après --")

    sortie = Path(a.sortie)
    sortie.parent.mkdir(parents=True, exist_ok=True)
    etat = Path(str(sortie) + ".etat")

    def dire(mot, detail=""):
        ligne = f"{time.strftime('%H:%M:%S')} {mot} {detail}".strip()
        etat.write_text(ligne + "\n", "utf-8")
        print(ligne, flush=True)

    relances = a.relances
    while True:
        debut = time.time()
        with open(sortie, "ab") as f:
            p = subprocess.Popen(commande, stdout=f, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
        dire("EN-COURS", f"pid {p.pid}")
        vu = (taille(sortie), taille(a.journal) if a.journal else -1)
        dernier = time.time()
        while p.poll() is None:
            time.sleep(5)
            neuf = (taille(sortie), taille(a.journal) if a.journal else -1)
            if neuf != vu:
                vu, dernier = neuf, time.time()
            elif time.time() - dernier > a.silence:
                dire("SILENCE", f"pid {p.pid}, rien de neuf depuis {a.silence} s")
                print(fin_du_fichier(sortie))
                return 4
        duree = time.time() - debut
        if p.returncode == 0:
            dire("FINI", f"en {int(duree)} s")
            return 0
        if duree < DEMARRAGE_S:
            dire("PLANTE-AU-DEMARRAGE", f"code {p.returncode} après {int(duree)} s : relancer ne sert à rien")
            print(fin_du_fichier(sortie))
            return 2
        if relances <= 0:
            dire("PLANTE", f"code {p.returncode} après {int(duree)} s, relances épuisées")
            print(fin_du_fichier(sortie))
            return 3
        relances -= 1
        print(f"{time.strftime('%H:%M:%S')} planté (code {p.returncode}), relance", flush=True)


if __name__ == "__main__":
    sys.exit(main())
