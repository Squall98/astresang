"""Réglages et textes du bot, sortis du code (D1a-55).

    import config
    config.R("delais.teleport_s", 20)          # un réglage (reglages.json), avec sa valeur de repli
    config.T("verdict.ok", "OK")               # un texte (textes.json), avec son texte de repli
    config.T("portes.arrive", "arrivé sur {carte}", carte=123)

Les clés sont des chemins pointés dans le JSON. Un fichier absent ou illisible, une clé absente :
la valeur de repli donnée par le code sert, et le bot tourne quand même (un avertissement une fois).
Les fichiers sont relus à chaque `recharger` (ordre.py) : `config.relire()`.
"""
import json
from pathlib import Path

ICI = Path(__file__).resolve().parent
# Racine du dépôt (le bot est rangé dans outils/bot-testeur) : ses bases sont les « vraies ».
RACINE_DEPOT = ICI.parents[1]
FICHIERS = {"reglages": ICI / "reglages.json", "textes": ICI / "textes.json"}
_donnees = {}
_avertis = set()


def relire():
    for nom, f in FICHIERS.items():
        try:
            _donnees[nom] = json.loads(f.read_text("utf-8"))
        except (OSError, ValueError) as e:
            _donnees[nom] = {}
            if nom not in _avertis:
                _avertis.add(nom)
                print(f"[config] {f.name} illisible ({e}) : valeurs de repli du code.")


def _chercher(nom, cle):
    if nom not in _donnees:
        relire()
    v = _donnees.get(nom, {})
    for morceau in cle.split("."):
        if not isinstance(v, dict) or morceau not in v:
            return None
        v = v[morceau]
    return v


def R(cle, repli=None):
    """Un réglage de reglages.json (ou la valeur de repli)."""
    v = _chercher("reglages", cle)
    return repli if v is None else v


def T(cle, repli="", **valeurs):
    """Un texte de textes.json (ou le texte de repli), rempli avec les valeurs données."""
    v = _chercher("textes", cle)
    modele = repli if not isinstance(v, str) else v
    try:
        return modele.format(**valeurs) if valeurs else modele
    except (KeyError, IndexError, ValueError):
        return repli.format(**valeurs) if valeurs else repli


def chemin(cle, repli, base=ICI):
    """Un chemin de reglages.json, relatif au dossier du bot s'il n'est pas absolu."""
    p = Path(R(cle, repli))
    return p if p.is_absolute() else (base / p)
