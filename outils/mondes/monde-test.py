"""Le monde de test d'Astresang (étape D1b-04) : le préparer et le lancer à côté de l'officiel.

Le monde de test est un second processus du même serveur, lancé depuis le même dossier que
l'officiel avec son propre fichier d'instance (variable ASTRESANG_INSTANCIA) :
  - ports de l'officiel + 50 (8938, 5605, ... sans instancia.json) ;
  - ses bases dans bases\\monde-test\\ (monde, personnages, réglages, journaux) ;
  - l'auth.db de l'officiel (mêmes comptes, tickets d'entrée partagés) ;
  - ses journaux dans logs\\monde-test\\.

Commandes :
  monde-test.py preparer [--racine <racine du serveur>] [--personnages-de <pseudo>] [--allumer]
      écrit instancia-monde-test.json, crée bases\\monde-test\\world.db (copie de l'officiel par
      l'API de sauvegarde de SQLite, jamais par-dessus une base qui existe déjà) ;
      --personnages-de : dans la COPIE du monde de test, les personnages de ce compte passent sur le
      monde de test (aperçu du futur « copier mon personnage vers le test ») ;
      --allumer : dans les réglages de l'officiel (serveur arrêté), monde de test montré au staff et
      port du monde de test écrit.
  monde-test.py lancer [--racine <racine du serveur>]
      lance « Astresang Server.exe » du monde de test (sans fenêtre de console à part).
  monde-test.py etat [--racine <racine du serveur>]

Dans le bureau séparé, passer par lancer-monde-test.cmd (même dossier).
"""
import argparse
import datetime as dt
import json
import os
import sqlite3
import subprocess
import sys
from pathlib import Path

FICHIER = "instancia-monde-test.json"
ECART = 50          # ports du monde de test = ceux de l'officiel + 50
ID_TEST = 291       # réglage identite.beta.id (291 = l'ancien Imagiro)
RACINE_DEPOT = Path(__file__).resolve().parents[2]  # le script est dans outils/mondes
VRAIES_BASES = (RACINE_DEPOT / "bases").resolve()


def instance_officielle(racine: Path) -> dict:
    f = racine / "instancia.json"
    return json.loads(f.read_text("utf-8-sig")) if f.exists() else {}


def preparer(racine: Path, personnages_de: str | None, allumer: bool) -> None:
    off = instance_officielle(racine)
    desfase = int(off.get("desfase", 0)) + ECART
    nom = (off.get("nombre", "") + "-" if off.get("nombre") else "") + "monde-test"
    bases_off = off.get("bases", "bases")
    inst = {"nombre": nom, "desfase": desfase, "bases": f"{bases_off}/monde-test", "auth": bases_off, "monde": "test"}
    (racine / FICHIER).write_text(json.dumps(inst, ensure_ascii=False, indent=2) + "\n", "utf-8")
    print(f"{FICHIER} : {inst}")

    dossier_off = (racine / bases_off).resolve()
    dossier_test = (racine / inst["bases"]).resolve()
    dossier_test.mkdir(parents=True, exist_ok=True)
    monde = dossier_test / "world.db"
    if monde.exists():
        print(f"{monde} existe déjà : gardé tel quel.")
    else:
        s = sqlite3.connect(f"file:{(dossier_off / 'world.db').as_posix()}?mode=ro", uri=True)
        d = sqlite3.connect(monde)
        s.backup(d)
        print(f"{monde} : copie du monde officiel ({d.execute('pragma quick_check').fetchone()[0]}).")
        d.close(); s.close()

    if personnages_de:
        a = sqlite3.connect(f"file:{(dossier_off / 'auth.db').as_posix()}?mode=ro", uri=True)
        r = a.execute("select Id from Accounts where Nickname=? or Login=?", (personnages_de, personnages_de)).fetchone()
        a.close()
        if not r:
            raise SystemExit(f"Compte « {personnages_de} » introuvable.")
        with sqlite3.connect(monde) as d:
            n = d.execute("update Characters set ServerId=? where AccountId=?", (ID_TEST, r[0])).rowcount
        print(f"Monde de test : {n} personnage(s) du compte {personnages_de} placé(s) sur le monde {ID_TEST} (copie seulement).")

    if allumer:
        port = 5555 + desfase
        maintenant = dt.datetime.now(dt.timezone.utc).isoformat()
        with sqlite3.connect(dossier_off / "reglages.db") as r:
            r.execute("create table if not exists Valeurs (Cle TEXT PRIMARY KEY NOT NULL, Valeur TEXT NOT NULL, "
                      "ModifieLe TEXT NOT NULL, ModifiePar TEXT NOT NULL)")
            for cle, val in (("mondes.test.actif", "true"), ("mondes.test.port", str(port))):
                r.execute("insert into Valeurs (Cle, Valeur, ModifieLe, ModifiePar) values (?, ?, ?, 'monde-test.py') "
                          "on conflict(Cle) do update set Valeur=excluded.Valeur, ModifieLe=excluded.ModifieLe, "
                          "ModifiePar=excluded.ModifiePar", (cle, val, maintenant))
        print(f"Réglages de l'officiel : mondes.test.actif = oui, mondes.test.port = {port} (à relire au démarrage).")


def lancer(racine: Path) -> None:
    if not (racine / FICHIER).exists():
        raise SystemExit(f"{FICHIER} absent : lancer d'abord « preparer ».")
    exe = racine / "Astresang Server.exe"
    env = dict(os.environ, ASTRESANG_INSTANCIA=FICHIER)
    p = subprocess.Popen([str(exe)], cwd=racine, env=env, stdin=subprocess.DEVNULL)
    print(f"Monde de test lancé (pid {p.pid}) ; journaux : {racine / 'logs' / 'monde-test'}")


def etat(racine: Path) -> None:
    f = racine / FICHIER
    print(f.read_text("utf-8") if f.exists() else f"{FICHIER} absent.")
    print("Journaux :", racine / "logs" / "monde-test")


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("commande", choices=["preparer", "lancer", "etat"])
    ap.add_argument("--racine", default=str(RACINE_DEPOT))
    ap.add_argument("--personnages-de")
    ap.add_argument("--allumer", action="store_true")
    a = ap.parse_args()
    racine = Path(a.racine).resolve()
    if a.commande == "preparer":
        if a.personnages_de and (racine / "bases").resolve() == VRAIES_BASES:
            raise SystemExit("--personnages-de : seulement sur une copie (atelier), pas sur le vrai serveur.")
        preparer(racine, a.personnages_de, a.allumer)
    elif a.commande == "lancer":
        lancer(racine)
    else:
        etat(racine)


if __name__ == "__main__":
    sys.exit(main())
