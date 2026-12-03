"""Vérifie une fiche de cas sans rien jouer (D1a-55) : champs obligatoires, ids uniques, types
d'attendus et modes connus, gestes que le bot sait jouer. Schéma : SCHEMA.md.

    python cas\\verifier.py cas\\portes.json [autre.json …]
"""
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import campagne  # noqa: E402

CHAMPS_FICHE = ("categorie", "section", "cas")
CHAMPS_CAS = ("id", "titre", "etant_donne", "quand", "alors", "mode", "preuve_serveur", "source")
MODES = ("avec-jeu", "sans-jeu", "humain")
TYPES = {"carte": ("egal",), "case": ("pres_de",), "objet": ("objet",), "message": ("contient",), "journal": (),
         "base": ("requete",), "xp": (), "quete": ("quete",), "kamas": (),
         "http": (),             # D1a-82 tour 3 : réponse d une requête du launcher (gestes_lanceur.py)
         "ecran": ("fenetre",)}   # D1a-79 : attendu « ecran » (D1a-78) ; ses clés sont contrôlées par ..\verifier_ecran.py
SI_ECHEC = ("ko", "a-voir", "bot")


def verifier(f):
    erreurs, remarques = [], []
    try:
        fiche = json.loads(Path(f).read_text("utf-8"))
    except (OSError, ValueError) as e:
        return [f"illisible : {e}"], []
    for c in CHAMPS_FICHE:
        if c not in fiche:
            erreurs.append(f"champ « {c} » absent de la fiche")
    vus, phrases = set(), 0
    for i, cas in enumerate(fiche.get("cas", [])):
        nom = cas.get("id", f"cas n° {i + 1}")
        for c in CHAMPS_CAS:
            if c not in cas:
                erreurs.append(f"{nom} : champ « {c} » absent")
        if nom in vus:
            erreurs.append(f"{nom} : id en double")
        vus.add(nom)
        if cas.get("mode") not in MODES:
            erreurs.append(f"{nom} : mode « {cas.get('mode')} » inconnu ({', '.join(MODES)})")
        serveur = False
        for a in cas.get("alors", []):
            t = a.get("type")
            if t not in TYPES:
                erreurs.append(f"{nom} : type d'attendu « {t} » inconnu")
                continue
            for k in TYPES[t]:
                if k not in a:
                    erreurs.append(f"{nom} : attendu {t} sans « {k} »")
            if t == "journal" and not any(k in a for k in ("contient", "motif", "absent")):
                erreurs.append(f"{nom} : attendu journal sans contient, motif ni absent")
            if a.get("si_echec", "ko") not in SI_ECHEC:
                erreurs.append(f"{nom} : si_echec « {a.get('si_echec')} » inconnu")
            serveur = serveur or t in ("journal", "base", "xp", "quete", "kamas")
        if not serveur:
            remarques.append(f"{nom} : aucun attendu vérifié côté serveur (base ou journal)")
        for g in cas.get("quand", []):
            nom_g, _ = campagne.lire_geste(g)
            if nom_g is None:
                phrases += 1
    if phrases:
        remarques.append(f"{phrases} geste(s) en phrase libre : notés 🤖 « geste inconnu du bot » tant qu'ils ne sont pas jouables")
    return erreurs, remarques


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    code = 0
    for f in sys.argv[1:]:
        erreurs, remarques = verifier(f)
        n = len(json.loads(Path(f).read_text("utf-8")).get("cas", [])) if not erreurs or "illisible" not in erreurs[0] else 0
        print(f"{f} : {n} cas, {len(erreurs)} erreur(s), {len(remarques)} remarque(s)")
        for e in erreurs[:30]:
            print("  ERREUR " + e)
        for r in remarques[:10]:
            print("  remarque " + r)
        code = code or (1 if erreurs else 0)
    sys.exit(code)


if __name__ == "__main__":
    main()
