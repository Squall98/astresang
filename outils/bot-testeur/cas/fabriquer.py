"""Fabrique une fiche de cas depuis les données du serveur d'un atelier, avant de la figer (D1a-55).

    python cas\\fabriquer.py portes  --atelier <atelier> [--sortie cas\\portes.json]
    python cas\\fabriquer.py recolte --atelier <atelier>

Une fiche figée (« fabrique.fige » à true) n'est jamais réécrite : --forcer pour le faire quand
même (l'ancienne est alors gardée à côté, en .avant-<date>.json). Lecture seule des bases.
Les ids des cas suivent l'ordre des données (carte puis élément) : une fois la fiche figée, ils ne
bougent plus ; un cas qui disparaît des données passe « actif: false » à la main, jamais supprimé.
"""
import argparse
import datetime as dt
import json
import sqlite3
import sys
from pathlib import Path

ICI = Path(__file__).resolve().parent
sys.path.insert(0, str(ICI))
sys.path.insert(0, str(ICI.parent))
from config import R  # noqa: E402


def base(atelier):
    return sqlite3.connect(f"file:{(Path(atelier) / 'bases' / 'world.db').as_posix()}?mode=ro", uri=True)


def sous_zones(c):
    return {r[0]: r[1] for r in c.execute("select MapId, SubAreaId from MapPositions")}


def portes(atelier, ancienne=None):
    """D1b-82 : les numéros des cas restent ceux de la fiche d'avant (carte, élément) ; un passage qui n'est plus actif
    y reste en « actif: false » ; un nouveau prend le numéro suivant. Une porte posée dans une autre partie de la carte
    que celle où .teleport pose est jouée par l'entrée d'un vrai joueur (gestes bord / porte, cas/entrees.py) ; une
    porte sans case marchable collée par « de_loin=ok ». Les passages posés à la main (content/) en font partie."""
    import entrees as ent
    E = ent.Entrees(atelier)
    with base(atelier) as c:
        zones = sous_zones(c)
        lignes = c.execute(
            "select SourceMapId, ElementId, SourceCellId, InteractiveType, SkillId, DestinationMapId, DestinationCellId "
            "from InteractiveTeleports where Enabled=1 order by SourceMapId, ElementId").fetchall()
    a_la_main = {(p[0], p[1]): p for p in ent.passages_a_la_main(atelier)}
    lignes = [l for l in lignes if (l[0], l[1]) not in a_la_main]
    types = R("fabrique.portes.type_a_la_main", 0)
    lignes += [(m, e, c, types, hab, dm, dc) for (m, e), (_, _, c, hab, dm, dc) in sorted(a_la_main.items())]
    vieux = {}
    for o in (ancienne or {}).get("cas", []):
        k = (o.get("porte") or {}).get("carte"), (o.get("porte") or {}).get("element")
        if k[0] is None:  # fiches d'avant D1b-82 : la carte de départ est celle de la porte, l'élément dans le geste
            g = [x for x in o.get("quand", []) if str(x).startswith("porte ")]
            el = int(g[-1].split("element=")[1].split()[0]) if g else None
            k = ((o.get("etant_donne") or {}).get("carte"), el)
        vieux[k] = o
    suivant = 1 + max([int(o["id"].split("-")[1]) for o in vieux.values()] or [0])
    cas, vus, stats = [], set(), {"entree": 0, "de_loin": 0, "sans_entree": 0, "nouveaux": 0, "retires": 0}
    for src, el, case, typ, hab, dst, dcase in lignes:
        vus.add((src, el))
        sol = typ == -1
        if (src, el) in vieux:
            ident = vieux[(src, el)]["id"]
        else:
            ident = f"portes-{suivant:04d}"; suivant += 1; stats["nouveaux"] += 1
        geste = f"porte element={el} habilite={hab} case={case}"
        etiquettes = ["sol"] if sol else ["clic"]
        if not sol and E.sans_case_collee(src, case):
            geste += " de_loin=ok"; etiquettes.append("de-loin"); stats["de_loin"] += 1
        depart, avant = src, []
        trouve = E.entree(src, case)
        if trouve and trouve[1]:
            depart, avant = trouve; etiquettes.append("entree"); stats["entree"] += 1
        elif trouve is None:
            etiquettes.append("sans-entree"); stats["sans_entree"] += 1
        titre = (f"Le passage au sol (élément {el}, case {case}) de la carte {src} mène à la carte {dst}, case {dcase}"
                 if sol else f"La porte {el} de la carte {src} mène à la carte {dst}, case {dcase}")
        if avant:
            titre += " (en y entrant " + " puis ".join(avant) + ")"
        source = f"world.db InteractiveTeleports (carte {src}, élément {el}, type {typ}, habileté {hab})"
        if (src, el) in a_la_main:
            source = f"content/interactives/teleports.json (carte {src}, élément {el}, habileté {hab})"
            etiquettes.append("a-la-main")
        cas.append({
            "id": ident, "titre": titre,
            "etant_donne": {"personnage": "admin", "carte": depart, "monstres": [], "objets": [], "quete": None},
            "quand": avant + [geste],
            "alors": [
                {"type": "carte", "egal": dst},
                {"type": "case", "pres_de": dcase, "ecart_max": 3, "marchable": True, "si_echec": "a-voir"},
                {"type": "base", "requete": "SELECT MapId FROM Characters WHERE Id = :perso", "attendu": dst},
                {"type": "journal", "contient": f"[Teleport] Al mapa {dst},", "si_echec": "a-voir"},
            ],
            "mode": "avec-jeu",
            "preuve_serveur": "Characters.MapId (TeleportHandler.ToMapAsync l'écrit) + journal [Teleport]",
            "source": source, "graine": None, "zone": zones.get(src), "etiquettes": etiquettes,
            "porte": {"carte": src, "element": el},
        })
    for k, o in vieux.items():
        if k not in vus:
            r = json.loads(json.dumps(o)); r["actif"] = False; stats["retires"] += 1
            r["porte"] = {"carte": k[0], "element": k[1]}
            r["retire"] = R("fabrique.portes.motif_retire", "passage plus actif dans les données du serveur (Enabled=0)")
            cas.append(r)
    cas.sort(key=lambda o: int(o["id"].split("-")[1]))
    print("portes :", stats)
    return {"section": "monde.portes", "titre": "Portes et passages entre cartes",
            "source": "world.db InteractiveTeleports (Enabled=1) + content/interactives/teleports.json", "cas": cas,
            "note": "D1b-82 : numéros stables (carte, élément) ; « porte » dit le passage testé quand le cas part d'une "
                    "autre carte (entrée d'un vrai joueur : gestes bord / porte) ; étiquettes entree, de-loin, "
                    "sans-entree (aucune entrée trouvée à 5 gestes : le cas part de la carte de la porte), a-la-main."}


def espece_du_serveur(fichier):
    """Ce que le serveur donne pour chaque ressource, lu comme Resources.Initialize (D1b-87) : le dessin (« recursos »)
    donne l'objet, mais « elementos » (« carte:élément » -> compétence de « habilidades ») gagne : un même dessin de
    pêche sert à plusieurs poissons, le serveur donne toujours celui de l'élément. « no_recurso » : un passage, pas
    une ressource."""
    rec = fichier["recursos"]
    hab = fichier.get("habilidades", {})
    propres = {}
    for k, comp in fichier.get("elementos", {}).items():
        h = hab.get(str(comp))
        m, _, el = k.partition(":")
        if h and m.isdigit() and el.isdigit():
            propres[(int(m), int(el))] = {"objeto": h["objeto"], "oficio": h["oficio"], "nivel": h["nivel"],
                                          "habilidad": int(comp)}
    passages = set()
    for k in fichier.get("no_recurso", []):
        m, _, el = str(k).partition(":")
        if m.isdigit() and el.isdigit():
            passages.add((int(m), int(el)))
    return rec, propres, passages


def recolte(atelier, ancienne=None):
    """D1b-87 : l'objet attendu est celui que le serveur donne vraiment (espece_du_serveur) ; une ressource posée sur
    une carte que le serveur ne charge pas (pas de MapPositions : « .teleport » répond « Aucune carte ne porte le
    numéro », et aucun bord, porte ni zaap n'y mène) ou un passage « no_recurso » reste dans la fiche en
    « actif: false » avec sa raison ; les numéros des cas restent ceux de la fiche d'avant (clé carte, élément)."""
    d = Path(atelier) / "datos"
    rec, propres, passages = espece_du_serveur(json.loads((d / "recursos_3.6.10.10.json").read_text("utf-8")))
    elements = json.loads((d / "interactive_elements.json").read_text("utf-8"))
    with base(atelier) as c:
        zones = sous_zones(c)
    chargees = set(zones)
    vieux = {}
    for o in (ancienne or {}).get("cas", []):
        g = [x for x in o.get("quand", []) if str(x).startswith("recolter ")]
        if g:
            # D1a-73 : la clé est la ressource (carte, élément), même quand le cas part d'une autre carte
            r = o.get("ressource") or {}
            k = (r.get("carte"), r.get("element")) if r else (
                (o.get("etant_donne") or {}).get("carte"), int(g[-1].split("element=")[1].split()[0]))
            vieux[k] = o["id"]
    suivant = 1 + max([int(v.split("-")[1]) for v in vieux.values()] or [0])
    import entrees as ent
    E = ent.Entrees(atelier)
    stats = {"espece_de_l_element": 0, "objet_change": 0, "carte_absente": 0, "passage": 0, "nouveaux": 0, "de_loin": 0,
             "entree": 0, "sans_entree": 0}
    entrer = R("fabrique.recolte.entree", True)
    portee, marge = R("fabrique.recolte.portee", 1), R("fabrique.recolte.marge", 1)
    cas, i = [], 0
    for m in sorted(elements, key=int):
        for e in sorted(elements[m], key=lambda e: e["e"]):
            info = rec.get(str(e["g"]))
            if not info or not e["c"]:
                continue
            i += 1
            carte, el = int(m), e["e"]
            if (carte, el) in vieux:
                ident = vieux[(carte, el)]
            elif not vieux:
                ident = f"recolte-{i:05d}"
            else:
                ident = f"recolte-{suivant:05d}"; suivant += 1; stats["nouveaux"] += 1
            source = f"interactive_elements.json (carte {carte}, élément {el}, gfx {e['g']}) + recursos_3.6.10.10.json"
            etiquettes = []
            propre = propres.get((carte, el))
            if propre:
                stats["espece_de_l_element"] += 1
                if propre["objeto"] != info["objeto"]:
                    stats["objet_change"] += 1
                info = propre
                source += f" (« elementos » : compétence {propre['habilidad']})"
                etiquettes.append("espece-de-l-element")
            objet, metier = info["objeto"], info["oficio"]
            etiquettes.insert(0, f"metier-{metier}")
            retrait = None
            if (carte, el) in passages:
                retrait = R("fabrique.recolte.motif_passage", "passage entre cartes, pas une ressource (« no_recurso »)")
                stats["passage"] += 1
            elif carte not in chargees:
                retrait = R("fabrique.recolte.motif_carte_absente",
                            "carte que le serveur ne charge pas (pas de MapPositions) et qu'aucun bord, porte ni zaap "
                            "ne rejoint ; le client figé non plus ne la place pas dans le monde (aucune "
                            "MapInformationData : ni position, ni sous-zone, D1b-89) : la ressource ne peut pas être "
                            "récoltée en jeu")
                stats["carte_absente"] += 1
                etiquettes.append("carte-absente")
            geste = f"recolter element={el}"
            if retrait is None and E.sans_case_collee(carte, e["c"]):
                # D1b-52 : aucune case marchable autour (un quart des ressources) : récoltée au plus près, normal
                geste += " de_loin=ok"; etiquettes.append("de-loin"); stats["de_loin"] += 1
            # D1a-73 : ressource dans une autre partie de la carte que celle où pose .teleport (refus de distance du
            # serveur, D1a-71) : le cas part d'une voisine et entre comme un joueur (gestes bord / porte, entrees.py)
            depart, avant = carte, []
            if retrait is None and entrer:
                trouve = E.entree(carte, e["c"], E.parties_a_portee_de_recolte(carte, e["c"], portee, marge))
                if trouve and trouve[1]:
                    depart, avant = trouve; etiquettes.append("entree"); stats["entree"] += 1
                elif trouve is None:
                    etiquettes.append("sans-entree"); stats["sans_entree"] += 1
                # la partie atteinte ne touche pas la ressource (une case collée existe, mais ailleurs) : récoltée de
                # loin, comme le jeu, et le serveur l'accepte (case marchable la plus proche + marge)
                if trouve is not None and "de_loin=ok" not in geste and E.partie_atteinte not in E.autour(carte, e["c"]):
                    geste += " de_loin=ok"; etiquettes += ["de-loin", "de-loin-partie"]; stats["de_loin_partie"] = stats.get("de_loin_partie", 0) + 1
            titre = f"La ressource {el} de la carte {carte} (case {e['c']}) donne l'objet {objet} (métier {metier}, niveau {info['nivel']})"
            if avant:
                titre += " (en y entrant " + " puis ".join(avant) + ")"
            cas.append({
                "id": ident,
                "titre": titre,
                "etant_donne": {"personnage": "admin", "carte": depart, "metiers": 200, "monstres": [], "objets": [], "quete": None},
                "quand": avant + [geste],
                "alors": [
                    {"type": "objet", "objet": objet, "min": 1},
                    {"type": "base", "requete": f"SELECT COALESCE(SUM(Quantity), 0) FROM CharacterItems WHERE CharacterId = :perso AND Gid = {objet}",
                     "hausse": True},
                    # D1a-77 : l'ancien texte espagnol ou le texte français du serveur (D1a-48), comme la fiche figée.
                    {"type": "journal", "motif": f"(?:\\[Oficios\\] Oficio {metier}: \\d+ de {objet}, \\+\\d+ exp.*mapa {carte}\\.)|"
                                                 f"(?:\\[Métiers\\] Métier {metier} : \\d+ de {objet}, \\+\\d+ XP.*carte {carte}\\.)",
                     "si_echec": "a-voir", "_d1a48": "motif d'avant la console en français, ou le nouveau"},
                ],
                "mode": "avec-jeu",
                "preuve_serveur": "CharacterItems (objet ajouté) + journal [Oficios] (objet, expérience du métier, carte)",
                "source": source,
                "graine": None,
                "zone": zones.get(carte),
                "etiquettes": etiquettes,
                "ressource": {"carte": carte, "element": el},
            })
            if retrait:
                cas[-1]["actif"] = False
                cas[-1]["retire"] = retrait
    cas.sort(key=lambda o: int(o["id"].split("-")[1]))
    print("recolte :", stats)
    return {"section": "metiers.recolte", "titre": "Récolte des ressources",
            "source": "interactive_elements.json + recursos_3.6.10.10.json (recursos, habilidades, elementos, no_recurso)",
            "cas": cas,
            "note": "Les ressources repoussent en 5 min : rejouer une carte tout de suite donne « déjà épuisée » (👀). "
                    "Métiers mis au niveau 200 (.oficios, copie) : leur expérience est alors au plafond, d'où le contrôle "
                    "de l'expérience par le journal et non en base. D1b-87 : l'objet attendu est celui que le serveur "
                    "donne (« elementos » gagne sur le dessin : le poisson de chaque élément de pêche) ; « actif: false » "
                    "= ressource impossible en jeu (carte non chargée par le serveur, ou passage « no_recurso »)."}


FABRIQUES = {"portes": portes, "recolte": recolte}


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("categorie", choices=sorted(FABRIQUES))
    ap.add_argument("--atelier", required=True)
    ap.add_argument("--sortie")
    ap.add_argument("--forcer", action="store_true")
    ap.add_argument("--figer", action="store_true", help="marquer la fiche figée")
    a = ap.parse_args()
    sortie = Path(a.sortie) if a.sortie else ICI / f"{a.categorie}.json"
    ancienne = None
    if sortie.exists():
        ancienne = json.loads(sortie.read_text("utf-8"))
        if ancienne.get("fabrique", {}).get("fige") and not a.forcer:
            raise SystemExit(f"{sortie.name} est figée : --forcer pour la refaire (l'ancienne sera gardée).")
        sortie.rename(sortie.with_suffix(f".avant-{dt.datetime.now():%Y%m%d-%H%M%S}.json"))
    f = FABRIQUES[a.categorie](a.atelier, ancienne)
    fiche = {"schema": 1, "categorie": a.categorie, "section": f["section"], "titre": f["titre"],
             "fabrique": {"par": f"cas/fabriquer.py {a.categorie}", "le": dt.date.today().isoformat(),
                          "source": f["source"], "atelier": Path(a.atelier).parent.name, "fige": a.figer}}
    if f.get("note"):
        fiche["note"] = f["note"]
    fiche["cas"] = f["cas"]
    # un cas par ligne : la fiche reste lisible et se compare ligne à ligne
    corps = ",\n".join("  " + json.dumps(c, ensure_ascii=False) for c in fiche["cas"])
    tete = json.dumps({k: v for k, v in fiche.items() if k != "cas"}, ensure_ascii=False, indent=1)[:-2]
    sortie.write_text(tete + ',\n "cas": [\n' + corps + "\n ]\n}\n", "utf-8")
    print(f"{sortie} : {len(fiche['cas'])} cas.")


if __name__ == "__main__":
    main()
