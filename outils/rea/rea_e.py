"""REA sur le lecteur E: (Dev Drive en ReFS).

REA 6.x refuse, pour Ghidra, tout fichier qui n'est pas sur un volume NTFS local
(module natif « fail closed », voir LISEZ-MOI.md). Cet outil passe par un sas sur C:
(NTFS) : il copie la cible, vérifie la copie par SHA-256, puis appelle REA dessus.
Les résultats (fichiers de sortie, instantanés) peuvent rester sur E:.

Usage :
  python rea_e.py copier <fichier>                 -> chemin de la copie dans le sas
  python rea_e.py decompiler <fichier> <fonction|0xadresse> [--sortie f.md] [--complet]
  python rea_e.py fonction <fichier> <fonction|0xadresse> [--sortie f.json]
  python rea_e.py rea <commande> <fichier> [args REA...]   (n'importe quelle commande REA)
  python rea_e.py liste                            -> copies du sas et leur source
  python rea_e.py vider                            -> efface les copies dont la source est intacte
  python rea_e.py doctor                           -> `rea doctor`

Rien d'autre que Python et Node. Dossier de REA : variable REA_DIR (défaut C:\\MCP\\rea-mcp).
"""
import hashlib
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

REA_DIR = Path(os.environ.get("REA_DIR", r"C:\MCP\rea-mcp"))
REA_MJS = REA_DIR / "node_modules" / "rea-agents" / "scripts" / "rea.mjs"
NODE = Path(r"C:\Program Files\nodejs\node.exe")
# Tout ce que le projet met sur C: est rangé dans C:\Astresang (LISEZ-MOI.md là-bas)
SUR_C = Path(r"C:\Astresang")
SAS = Path(os.environ.get("REA_SAS", str(SUR_C / "sas-rea")))
TEMP_REA = SUR_C / "temp-rea"
ENV_REA = {
    "GHIDRA_INSTALL_DIR": str(REA_DIR / "outils" / "ghidra_12.2_PUBLIC"),  # REA 6.10.1 (30/11/2026)
    "JAVA_HOME": str(REA_DIR / "outils" / "jdk-25.0.5.1+2"),
    # projets temporaires de Ghidra : dans C:\Astresang plutôt que dans le Temp de Windows
    "TEMP": str(TEMP_REA),
    "TMP": str(TEMP_REA),
}


def sha256(chemin: Path) -> str:
    h = hashlib.sha256()
    with open(chemin, "rb") as f:
        for bloc in iter(lambda: f.read(1 << 20), b""):
            h.update(bloc)
    return h.hexdigest()


def sur_ntfs(chemin: Path) -> bool:
    """Vrai si le fichier est déjà sur C: (seul volume NTFS du projet) : pas besoin de sas."""
    return chemin.drive.upper() == "C:"


def copier(source: Path) -> Path:
    """Copie la cible dans le sas (une seule fois par contenu) et renvoie le chemin de la copie."""
    source = source.resolve()
    if not source.is_file():
        sys.exit(f"Fichier introuvable : {source}")
    if sur_ntfs(source):
        return source
    empreinte = sha256(source)
    dossier = SAS / empreinte[:16]
    copie = dossier / source.name
    if copie.is_file() and sha256(copie) == empreinte:
        return copie
    dossier.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, copie)
    if sha256(copie) != empreinte:
        sys.exit(f"Copie différente de la source (SHA-256) : {copie}")
    (dossier / "source.json").write_text(
        json.dumps({"source": str(source), "sha256": empreinte}, ensure_ascii=False, indent=1),
        encoding="utf-8")
    return copie


def lancer_rea(args: list[str], sortie: Path | None = None, court: bool = False) -> int:
    """court=True : la sortie JSON de REA est réduite au pseudo-code ; une erreur reste complète."""
    TEMP_REA.mkdir(parents=True, exist_ok=True)
    env = dict(os.environ, **ENV_REA)
    r = subprocess.run([str(NODE), str(REA_MJS), *args], env=env, stdin=subprocess.DEVNULL,
                       capture_output=True, text=True, encoding="utf-8", errors="replace")
    texte = r.stdout + (("\n" + r.stderr) if r.stderr.strip() else "")
    if court and r.returncode == 0:
        try:
            d = json.loads(r.stdout)
            brut = d.get("raw_result") or {}
            limites = "\n".join("- " + x for x in brut.get("limitations") or [])
            texte = (f"<!-- {d.get('subject', {}).get('local_path')} -->\n\n```c\n{brut.get('value')}\n```\n"
                     + (f"\nLimites (REA) :\n{limites}\n" if limites else ""))
        except (ValueError, AttributeError):
            pass
    if sortie:
        sortie.parent.mkdir(parents=True, exist_ok=True)
        sortie.write_text(texte, encoding="utf-8")
        print(f"Résultat écrit dans {sortie} (code {r.returncode})")
    else:
        print(texte)
    return r.returncode


def option(args: list[str], nom: str) -> tuple[list[str], str | None]:
    if nom in args:
        i = args.index(nom)
        valeur = args[i + 1]
        return args[:i] + args[i + 2:], valeur
    return args, None


def liste() -> None:
    if not SAS.is_dir():
        print("Sas vide.")
        return
    for d in sorted(SAS.iterdir()):
        meta = d / "source.json"
        if meta.is_file():
            m = json.loads(meta.read_text(encoding="utf-8"))
            print(f"{d.name}  {m['source']}")


def vider() -> None:
    """Efface une copie seulement si sa source existe encore avec le même SHA-256."""
    if not SAS.is_dir():
        return
    for d in sorted(SAS.iterdir()):
        meta = d / "source.json"
        if not meta.is_file():
            print(f"gardé (sans source.json) : {d}")
            continue
        m = json.loads(meta.read_text(encoding="utf-8"))
        src = Path(m["source"])
        if src.is_file() and sha256(src) == m["sha256"]:
            shutil.rmtree(d)
            print(f"effacé : {d.name} (source intacte : {src})")
        else:
            print(f"gardé (source absente ou changée) : {d}")


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    a = sys.argv[1:]
    if not a or a[0] in ("-h", "--help", "aide"):
        print(__doc__)
        return 0
    cmd, a = a[0], a[1:]
    if cmd == "copier":
        print(copier(Path(a[0])))
        return 0
    if cmd in ("decompiler", "fonction"):
        a, sortie = option(a, "--sortie")
        copie = copier(Path(a[0]))
        rea_cmd = "decompile" if cmd == "decompiler" else "function"
        complet = "--complet" in a
        a = [x for x in a if x != "--complet"]
        fmt = ["--format", "md"] if cmd == "decompiler" and complet else ["--format", "json"]
        # decompiler : seulement le pseudo-code et ses limites ; --complet garde toute la preuve REA
        return lancer_rea([rea_cmd, str(copie), "--procedure=" + a[1], *fmt, *a[2:]],
                          Path(sortie) if sortie else None, court=cmd == "decompiler" and not complet)
    if cmd == "rea":
        a, sortie = option(a, "--sortie")
        copie = copier(Path(a[1]))
        return lancer_rea([a[0], str(copie), *a[2:]], Path(sortie) if sortie else None)
    if cmd == "liste":
        liste()
        return 0
    if cmd == "vider":
        vider()
        return 0
    if cmd == "doctor":
        return lancer_rea(["doctor"])
    sys.exit(f"Commande inconnue : {cmd} (voir --help)")


if __name__ == "__main__":
    sys.exit(main())
