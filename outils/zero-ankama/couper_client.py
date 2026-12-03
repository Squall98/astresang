r"""Coupe, dans les fichiers d'un client Dofus 3.6.10.11, ce qu'un mod ne peut pas couper (étape D0-05).

Le mod AstresangFix bloque tout ce que le C# du jeu envoie hors du PC (garde Zéro Ankama). Restent trois
envois qui partent avant les mods ou en dehors d'eux (inventaire D0-01, RAPPORT.md) :

  E1/E3  Sentry, dans Dofus_Data\resources.assets (objet « SentryOptions ») : son option Enabled passe
         à faux (Sentry ne démarre plus du tout : ni rapport au lancement, ni crashpad_handler) et son
         adresse (DSN) est neutralisée vers 127.0.0.1:9, par sécurité. Remplacements de même longueur.
         Reprend missions\essai-rea-client\outils\couper_sentry.py (adresse seule, sur une copie).
  E6     MelonLoader, dans UserData\Loader.cfg : force_offline_generation = true.
  E5     Dofus_Data\StreamingAssets\version : ConfigUrl vers le serveur local (le mod la redirige déjà).
  E3/E14 (option --sans-rapporteurs) crashpad_handler.exe et UnityCrashHandler64.exe renommés en
         « .coupe » : plus aucun programme de rapport de plantage ne démarre.

Chaque fichier modifié est d'abord copié tel quel dans le dossier --sauvegarde (une seule fois : la
première copie reste celle d'origine), avec son SHA-256 dans sauvegarde.json. Sans --sauvegarde,
rien n'est modifié. --verifier dit seulement où en est chaque coupure.

Usage :
  couper_client.py <client> --verifier
  couper_client.py <client> --sauvegarde <dossier> [--sans-rapporteurs]
"""
import argparse
import hashlib
import json
import re
import shutil
import sys
from pathlib import Path

DSN = re.compile(rb"https://([0-9a-f]{16,64})@([a-z0-9.\-]*sentry\.io)/(\d+)")
DSN_COUPE = re.compile(rb"https://([0-9a-f]{16,64})@127\.0\.0\.1:9/(\d+)")
CONFIG_LOCALE = "ConfigUrl=http://127.0.0.1:8888/config/dofus3.json"
RAPPORTEURS = ("crashpad_handler.exe", "UnityCrashHandler64.exe")


def sha256(chemin):
    return hashlib.sha256(Path(chemin).read_bytes()).hexdigest()


class Client:
    def __init__(self, dossier, sauvegarde):
        self.dossier = Path(dossier)
        self.sauvegarde = Path(sauvegarde) if sauvegarde else None
        self.journal = []
        assert (self.dossier / "Dofus.exe").exists(), f"pas de Dofus.exe dans {self.dossier}"

    def garder(self, relatif):
        """Copie d'origine, une seule fois, avant toute modification."""
        source = self.dossier / relatif
        cible = self.sauvegarde / relatif
        liste = self.sauvegarde / "sauvegarde.json"
        etat = json.loads(liste.read_text(encoding="utf-8")) if liste.exists() else {"client": str(self.dossier), "fichiers": {}}
        if not cible.exists():
            cible.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, cible)
            assert sha256(cible) == sha256(source), f"copie de {relatif} différente"
            etat["fichiers"][relatif] = {"sha256": sha256(cible), "octets": cible.stat().st_size}
            liste.write_text(json.dumps(etat, ensure_ascii=False, indent=1), encoding="utf-8")

    # --- Sentry -------------------------------------------------------------------------------
    def sentry(self, modifier):
        relatif = "Dofus_Data/resources.assets"
        f = self.dossier / relatif
        data = bytearray(f.read_bytes())
        avant = hashlib.sha256(data).hexdigest()
        trouves = [(m, False) for m in DSN.finditer(data)] + [(m, True) for m in DSN_COUPE.finditer(data)]
        if not trouves:
            return "Sentry : aucune adresse trouvée (fichier inattendu, rien touché)"
        etats = []
        for m, deja_coupe in trouves:
            s = m.start()
            longueur = int.from_bytes(data[s - 4:s], "little")
            actif = data[s - 8:s - 4]
            # Champs de ScriptableSentryUnityOptions : Enabled (booléen aligné sur 4 octets), puis Dsn
            # (longueur sur 4 octets, puis le texte). Si ce n'est pas cette forme, on ne touche à rien.
            if longueur != len(m.group(0)) or actif not in (b"\x01\x00\x00\x00", b"\x00\x00\x00\x00"):
                etats.append(f"@{s:#x} forme inattendue, rien touché")
                continue
            etats.append(f"@{s:#x} Enabled={'vrai' if actif[0] else 'faux'}, "
                         f"adresse {'neutralisée' if deja_coupe else m.group(2).decode()}")
            if modifier:
                data[s - 8] = 0
                if not deja_coupe:
                    neuf = b"https://" + m.group(1) + b"@127.0.0.1:9/"
                    neuf += m.group(3).rjust(len(m.group(0)) - len(neuf), b"0")
                    assert len(neuf) == len(m.group(0))
                    data[m.start():m.end()] = neuf
        if modifier and hashlib.sha256(data).hexdigest() != avant:
            self.garder(relatif)
            f.write_bytes(data)
            self.journal.append(f"resources.assets : {avant[:16]} -> {hashlib.sha256(data).hexdigest()[:16]}")
        reste = data.count(b"sentry.io")
        return "Sentry : " + " ; ".join(etats) + f" ; « sentry.io » restant : {reste}"

    # --- MelonLoader --------------------------------------------------------------------------
    def melonloader(self, modifier):
        relatif = "UserData/Loader.cfg"
        f = self.dossier / relatif
        if not f.exists():
            return "MelonLoader : pas de Loader.cfg (rien touché)"
        texte = f.read_text(encoding="utf-8")
        hors_ligne = re.search(r"(?m)^force_offline_generation\s*=\s*true\s*$", texte) is not None
        if modifier and not hors_ligne:
            neuf, n = re.subn(r"(?m)^force_offline_generation\s*=\s*false\s*$", "force_offline_generation = true", texte)
            if n == 1:
                self.garder(relatif)
                f.write_text(neuf, encoding="utf-8", newline="")
                self.journal.append("Loader.cfg : force_offline_generation = true")
                hors_ligne = True
        return f"MelonLoader : {'hors ligne' if hors_ligne else 'CONTACTE son site au lancement'}"

    # --- Configuration du jeu -----------------------------------------------------------------
    def config(self, modifier):
        relatif = "Dofus_Data/StreamingAssets/version"
        f = self.dossier / relatif
        brut = f.read_bytes()
        texte = brut.decode("utf-8")
        ligne = re.search(r"(?m)^ConfigUrl=.*$", texte)
        if ligne is None:
            return "Configuration : pas de ligne ConfigUrl (rien touché)"
        locale = ligne.group(0).strip() == CONFIG_LOCALE
        if modifier and not locale:
            fin = "\r\n" if "\r\n" in texte else "\n"
            neuf = texte[:ligne.start()] + CONFIG_LOCALE + texte[ligne.end():].replace("\r" + fin, fin)
            self.garder(relatif)
            f.write_bytes(neuf.encode("utf-8"))
            self.journal.append("version : " + CONFIG_LOCALE)
            locale = True
        return f"Configuration : {'serveur local' if locale else ligne.group(0).strip()}"

    # --- Programmes de rapport de plantage ----------------------------------------------------
    def rapporteurs(self, modifier):
        etats = []
        for nom in RAPPORTEURS:
            exe, coupe = self.dossier / nom, self.dossier / (nom + ".coupe")
            if modifier and exe.exists() and not coupe.exists():
                self.garder(nom)
                exe.rename(coupe)
                self.journal.append(f"{nom} -> {nom}.coupe")
            etats.append(f"{nom} {'coupé' if coupe.exists() and not exe.exists() else 'présent'}")
        return "Rapporteurs : " + ", ".join(etats)


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    p = argparse.ArgumentParser(description="Coupures « zéro Ankama » dans les fichiers du client.")
    p.add_argument("client")
    p.add_argument("--sauvegarde", help="dossier où garder les fichiers d'origine (obligatoire pour modifier)")
    p.add_argument("--verifier", action="store_true", help="dire seulement où en est chaque coupure")
    p.add_argument("--sans-rapporteurs", action="store_true", help="renommer aussi crashpad_handler et UnityCrashHandler64")
    a = p.parse_args()
    modifier = not a.verifier
    if modifier and not a.sauvegarde:
        p.error("--sauvegarde est obligatoire pour modifier (ou --verifier)")
    c = Client(a.client, a.sauvegarde)
    print(c.sentry(modifier))
    print(c.melonloader(modifier))
    print(c.config(modifier))
    print(c.rapporteurs(modifier and a.sans_rapporteurs))
    for ligne in c.journal:
        print("  modifié :", ligne)
    if modifier and not c.journal:
        print("  rien à modifier : tout était déjà coupé")


if __name__ == "__main__":
    main()
