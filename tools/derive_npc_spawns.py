"""Complète datos/npc_spawns_derived.json avec les donneurs de quête que le client place et qu'aucune couche ne pose.

Étape D1b-156. Le fichier dérivé d'origine (1 744 lignes) a été fait par un outil qui n'est pas dans le dépôt ;
celui-ci ne le régénère pas : il **garde chaque ligne existante telle quelle** et n'ajoute que ce qui manque.

Ce qui est ajouté, et rien d'autre :
  - un donneur nommé par le catalogue des quêtes du client (``quests.givers`` = [pnj, carte]) avec une carte ;
  - que les couches dérivée, mesurée et écrite ne posent pas sur cette carte et qu'aucun retrait ne concerne ;
  - dont la première phrase est présente dans le modèle, ou dont un dialogue écrit donne la quête ;
  - sur une carte que le serveur sait charger (datos/map_walkable_cells.json) ;
  - qui n'est pas un vendeur absorbé (datos/vendedores_astresang.json, clé ``absorbe``) ;
  - qui n'est pas posé sur cette carte par le chargement des gardiens ou des PNJ de combats de quête.
Un PNJ que le client nomme donneur sur plusieurs cartes est posé sur chacune (le client le dit pour chaque quête).

La case n'est pas dans le client (elle n'existe que dans le paquet qui fait apparaître le PNJ) : comme pour les
lignes d'origine, c'est la case marchable la plus proche du centre des cases marchables de la carte, en sautant
celles déjà prises par un autre PNJ de la carte. Méthode vérifiée sur les lignes d'origine : 1 382 sur 1 744 retrouvées
à l'identique (les autres : cases posées à la main ou carte qui a changé).

Usage : python tools/derive_npc_spawns.py [--racine <dépôt>] [--essai]
  --essai : n'écrit rien, dit ce qui serait ajouté.
"""
import argparse, collections, json, os, sqlite3, sys
from contextlib import closing
from pathlib import Path

MARQUE = "D1b-156"


def lire(chemin):
    with open(chemin, encoding="utf-8") as f:
        return json.load(f)


def lire_si_present(racine, *morceaux):
    chemin = os.path.join(racine, *morceaux)
    return lire(chemin) if os.path.exists(chemin) else {}


def donneurs_dynamiques(racine, prises):
    poses = set()
    donjons = lire_si_present(racine, "datos", "dungeons.json")
    for identifiant, fiche in lire_si_present(racine, "datos", "entrees_donjons.json").get("donjons", {}).items():
        if not isinstance(fiche, dict):
            continue
        gardiens = [fiche.get("gardien_de_sortie") or {}]
        entree = donjons.get(identifiant, {}).get("entrance")
        if entree:
            gardiens.append({**(fiche.get("gardien") or {}), "carte": entree})
        for gardien in gardiens:
            carte, pnj = gardien.get("carte"), gardien.get("pnj")
            if carte and pnj:
                poses.add((carte, pnj))
                if "case" in gardien:
                    prises[carte].add(gardien["case"])

    quetes_vagues = Path(racine, "datos", "meca-donjon", "quetes")
    fichier_prise = lire_si_present(quetes_vagues, "prise.json")
    for fiche in (fichier_prise.get("quetes") or {}).values():
        for donneur in fiche.get("donneurs", []):
            poses.add((donneur.get("carte"), donneur.get("pnj")))
    for dossier in (quetes_vagues, Path(racine, "datos", "combats-quetes")):
        for chemin in dossier.glob("*.json"):
            fiche = lire(chemin)
            if fiche.get("format") != "meca-quete/0.1":
                continue
            for combat in fiche.get("combats", []):
                lancement = combat.get("lancement") or {}
                if lancement.get("type") == "pnj":
                    poses.add((lancement.get("carte"), lancement.get("pnj")))
    return poses


def verifier_en_base(racine, candidats):
    chemin = Path(racine, "bases", "world.db")
    if not chemin.exists():
        return {cle: [quete for quete, _, _ in offres] for cle, offres in candidats.items()}
    with closing(sqlite3.connect(chemin.resolve().as_uri() + "?mode=ro", uri=True)) as base:
        # Le chargement C# ignore les couches JSON sur les cartes que la table occupe déjà.
        cartes_de_base = {carte for (carte,) in base.execute("SELECT DISTINCT MapId FROM NpcSpawns")}
        valides = {}
        for (carte, pnj), offres in candidats.items():
            if carte in cartes_de_base:
                continue
            modele = base.execute("SELECT Data FROM NpcTemplates WHERE Id = ?", (pnj,)).fetchone()
            if modele is None:
                continue
            donnees = json.loads(modele[0] or "{}")
            lignes = donnees.get("dialogMessages", {}).get("Array", [])
            phrases = {ligne["values"]["Array"][0] for ligne in lignes if ligne.get("values", {}).get("Array")}
            ouverture = next((ligne["messageId"] for ligne in donnees.get("dialogData", {}).get("Array", [])
                              if isinstance(ligne.get("messageId"), int)), 0)
            phrases.add(ouverture)
            quetes = [quete for quete, phrase, ecrite in offres if ecrite or phrase in phrases]
            if quetes:
                valides[carte, pnj] = quetes
        return valides


def xy(case, largeur=14):
    rang, col = divmod(case, largeur)
    return col * 2 + (rang % 2), rang


def cases_par_preference(cases):
    pts = [xy(c) for c in cases]
    cx = sum(p[0] for p in pts) / len(pts)
    cy = sum(p[1] for p in pts) / len(pts)
    return sorted(cases, key=lambda c: ((xy(c)[0] - cx) ** 2 + (xy(c)[1] - cy) ** 2, c))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--racine", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    ap.add_argument("--essai", action="store_true")
    a = ap.parse_args()
    R = a.racine
    p_derive = os.path.join(R, "datos", "npc_spawns_derived.json")
    derive = lire(p_derive)
    catalogue = lire(os.path.join(R, "datos", "quests_3.6.10.10.json"))
    quetes = catalogue["quests"]
    etapes = catalogue.get("steps", {})
    marchables = lire(os.path.join(R, "datos", "map_walkable_cells.json"))
    mesure = lire(os.path.join(R, "datos", "npcs_reales.json")).get("npcs", [])
    ecrit = lire(os.path.join(R, "content", "npcs", "spawns.json")).get("spawns", [])
    absorbes = set()
    p_vend = os.path.join(R, "datos", "vendedores_astresang.json")
    if os.path.exists(p_vend):
        for v in (lire(p_vend).get("vendedores") or {}).values():
            absorbes.update(int(x) for x in v.get("absorbe", []) or [])

    placements = {(s["map"], s["npc"], s["cell"]) for s in derive["spawns"]}
    placements.update((s["mapa"], s["npc"], s["casilla"]) for s in mesure)
    retraits = set()
    staff = lire_si_present(R, "content", "npcs", "poses-mj.json").get("poses", [])
    corrections = [*ecrit, *({"map": p["carte"], "npc": p["pnj"], "cell": p["case"],
                              "remove": p.get("retire")} for p in staff)]
    for s in corrections:
        cle = (s["map"], s["npc"], s["cell"])
        if s.get("remove"):
            retraits.add(cle[:2])
            placements.discard(cle)
        else:
            placements.add(cle)
    prises = collections.defaultdict(set)
    poses = donneurs_dynamiques(R, prises) | retraits
    for carte, pnj, case in placements:
        if pnj not in absorbes:
            poses.add((carte, pnj))
            prises[carte].add(case)

    offres_ecrites = collections.defaultdict(set)
    for d in lire_si_present(R, "content", "npcs", "dialogues.json").get("dialogues", []):
        offres_ecrites[d.get("map", 0), d["npc"]].update(
            choix["startsQuest"] for ligne in d.get("lines", []) for choix in ligne.get("choices", [])
            if choix.get("startsQuest"))

    voulus = collections.OrderedDict()   # (carte, pnj) -> quêtes
    for qid in sorted(quetes, key=int):
        quete = quetes[qid]
        premieres = quete.get("steps") or []
        phrase = etapes.get(str(premieres[0]), {}).get("dialog", 0) if premieres else 0
        for npc, carte in quete.get("givers") or []:
            if not carte or (carte, npc) in poses or npc in absorbes: continue
            if str(carte) not in marchables: continue
            ecrite = int(qid) in offres_ecrites.get((carte, npc), offres_ecrites.get((0, npc), ()))
            if not phrase and not ecrite: continue
            voulus.setdefault((carte, npc), []).append((int(qid), phrase, ecrite))

    voulus = verifier_en_base(R, voulus)

    ajouts = []
    for (carte, npc), qs in voulus.items():
        libres = [c for c in cases_par_preference(marchables[str(carte)]) if c not in prises[carte]]
        if not libres: continue
        case = libres[0]
        prises[carte].add(case)
        pourquoi = "gives quest " + ", ".join(str(q) for q in qs[:5]) + (" …" if len(qs) > 5 else "")
        ajouts.append({"map": carte, "npc": npc, "cell": case, "orientation": 1,
                       "why": pourquoi + f" ({MARQUE}, giver the client names on this map)"})

    print(f"{len(ajouts)} placement(s) à ajouter, {len({x['npc'] for x in ajouts})} PNJ, "
          f"{len({x['map'] for x in ajouts})} carte(s).")
    if a.essai:
        for x in ajouts:
            print(f"{x['map']}/{x['npc']} à la case {x['cell']} : {x['why']}")
        return 0
    if not ajouts:
        return 0
    # Ajout au texte, à la fin de la liste, dans la mise en forme du fichier (CRLF, une clé par ligne) :
    # les lignes d'avant ne bougent pas d'un octet.
    with open(p_derive, encoding="utf-8", newline="") as f:
        texte = f.read()
    fin = texte.rstrip().rfind("]")
    nl = "\r\n" if "\r\n" in texte else "\n"
    blocs = []
    for x in ajouts:
        champs = [f'"{k}": {json.dumps(v, ensure_ascii=False)}' for k, v in x.items()]
        blocs.append("{" + nl + ("," + nl).join(champs) + nl + "}")
    avant = texte[:fin].rstrip()
    texte = avant + "," + nl + ("," + nl).join(blocs) + nl + texte[fin:]
    with open(p_derive, "w", encoding="utf-8", newline="") as f:
        f.write(texte)
    lire(p_derive)   # toujours du JSON valable
    return 0


if __name__ == "__main__":
    sys.exit(main())
