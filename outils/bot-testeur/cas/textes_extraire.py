"""Refait textes.json à partir des appels T("clé", "texte de repli") du code, sans écraser un texte
déjà changé à la main dans textes.json (D1a-55).

    python cas\\textes_extraire.py          (depuis le dossier du bot)
"""
import ast
import json
from pathlib import Path

ICI = Path(__file__).resolve().parent.parent
FICHIER = ICI / "textes.json"


def appels(fichier):
    arbre = ast.parse(fichier.read_text("utf-8"))
    for n in ast.walk(arbre):
        if isinstance(n, ast.Call) and getattr(n.func, "id", None) == "T" and len(n.args) >= 2:
            cle, repli = n.args[0], n.args[1]
            if isinstance(cle, ast.Constant) and isinstance(repli, ast.Constant):
                yield cle.value, repli.value


def main():
    actuel = json.loads(FICHIER.read_text("utf-8")) if FICHIER.exists() else {}
    nouveau = {"_lisez_moi": "Textes affichés par le bot testeur (rapports, résumés de campagne). Clé = endroit du code ; "
                             "{nom} = valeur remplie par le code. Refait par cas\\textes_extraire.py, qui garde les textes changés ici."}
    n = 0
    for f in sorted(ICI.glob("*.py")):
        for cle, repli in appels(f):
            groupe, _, nom = cle.partition(".")
            ancien = actuel.get(groupe, {}).get(nom) if isinstance(actuel.get(groupe), dict) else None
            nouveau.setdefault(groupe, {})[nom] = ancien if isinstance(ancien, str) else repli
            n += 1
    FICHIER.write_text(json.dumps(nouveau, ensure_ascii=False, indent=1) + "\n", "utf-8")
    print(f"{FICHIER.name} : {sum(len(v) for k, v in nouveau.items() if isinstance(v, dict))} textes ({n} appels).")


if __name__ == "__main__":
    main()
