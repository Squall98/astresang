"""Vérifie une fiche de cas qui a des attendus « ecran » (D1a-78), sans rien jouer : comme cas\\verifier.py
(même contrôles), plus le type « ecran » et ses clés. À utiliser tant que cas\\verifier.py ne connaît pas
encore « ecran » (zone de la conversation principale).

    python verifier_ecran.py <fiche.json> [autre.json …]
"""
import importlib.util
import json
import sys
from pathlib import Path

ICI = Path(__file__).resolve().parent
sys.path.insert(0, str(ICI))
_spec = importlib.util.spec_from_file_location("verifier_cas", ICI / "cas" / "verifier.py")
V = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(V)

CLES_ECRAN = {"type", "fenetre", "ouverte", "element", "dans", "texte", "contient", "motif", "absent", "nombre",
              "compte", "visible", "actif", "source", "attente_s", "capture", "si_echec", "note"}
BORNES = {"egal", "min", "max"}
V.TYPES.setdefault("ecran", ("fenetre",))


def verifier_ecran(f):
    erreurs, remarques = V.verifier(f)
    try:
        fiche = json.loads(Path(f).read_text("utf-8"))
    except (OSError, ValueError):
        return erreurs, remarques
    for i, cas in enumerate(fiche.get("cas", [])):
        nom = cas.get("id", f"cas n° {i + 1}")
        ecrans = [a for a in cas.get("alors", []) if a.get("type") == "ecran"]
        for a in ecrans:
            inconnues = sorted(set(a) - CLES_ECRAN)
            if inconnues:
                erreurs.append(f"{nom} : attendu ecran, clé(s) inconnue(s) : {', '.join(inconnues)}")
            for k in ("nombre", "compte"):
                if k in a and (not isinstance(a[k], dict) or not a[k] or set(a[k]) - BORNES):
                    erreurs.append(f"{nom} : attendu ecran, « {k} » doit être {{\"egal\"|\"min\"|\"max\": n}}")
            if "absent" in a and not isinstance(a["absent"], list):
                erreurs.append(f"{nom} : attendu ecran, « absent » doit être une liste")
            if a.get("source", "mod") not in ("mod", "ocr"):
                erreurs.append(f"{nom} : attendu ecran, source « {a.get('source')} » inconnue (mod, ocr)")
        if ecrans and cas.get("mode") != "avec-jeu":
            erreurs.append(f"{nom} : attendu ecran dans un cas « {cas.get('mode')} » (il faut « avec-jeu »)")
    return erreurs, remarques


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    code = 0
    for f in sys.argv[1:]:
        erreurs, remarques = verifier_ecran(f)
        try:
            n = len(json.loads(Path(f).read_text("utf-8")).get("cas", []))
        except (OSError, ValueError):
            n = 0
        print(f"{f} : {n} cas, {len(erreurs)} erreur(s), {len(remarques)} remarque(s)")
        for e in erreurs[:30]:
            print("  ERREUR " + e)
        for r in remarques[:10]:
            print("  remarque " + r)
        code = code or (1 if erreurs else 0)
    sys.exit(code)


if __name__ == "__main__":
    main()
