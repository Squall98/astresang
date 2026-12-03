#!/usr/bin/env python3
"""Extrait les passages génériques de Dofus 3.6.10.11, hors ligne (UnityPy 1.25.4)."""

import argparse
from collections import Counter, defaultdict
from dataclasses import dataclass
import json
from pathlib import Path
import re
import warnings


VERSION = "3.6.10.11"
SOURCE = f"Dofus-{VERSION}"
ROOT = Path(__file__).resolve().parent.parent
GRAPH_ASSET = "Assets/Content/World/world-graph.asset"
INTERACTIVE = 32
CELL_TRIGGER = 8
MAP_BORDER = 2
USE_SKILL = 184
EXIT_SKILL = 339  # Repli protocolaire du serveur pour un déclencheur sans skill dans le graphe.
GENERIC_TYPE = -1  # Les types Unity des dessins ne sont pas les types interactifs du protocole.
CELL_COUNT = 560


@dataclass(frozen=True)
class Transition:
    source: int
    source_zone: int
    destination: int
    destination_zone: int
    cell: int
    element: int
    kind: int
    skill: int
    criterion: str


@dataclass(frozen=True)
class Map:
    elements: dict[int, tuple[int, int]]
    walkable: frozenset[int]


def point(cell):
    row, column = divmod(cell, 14)
    return column + (row + 1) // 2, column - row // 2


def distance(a, b):
    ax, ay = point(a)
    bx, by = point(b)
    return abs(ax - bx) + abs(ay - by)


def landing_cell(walkable, blocked, return_cells, single_zone, explicit=None):
    """Garde une arrivée explicite. Sinon, choisit une case non déclenchante sur la grille isométrique."""
    if explicit is not None:
        return (explicit, "client-explicit") if explicit in walkable else None
    candidates = walkable - blocked
    if not candidates:
        return None
    anchors = set(return_cells)
    if not anchors:
        if not single_zone:
            return None
        return min(candidates, key=lambda cell: (distance(cell, 286), cell)), "destination-centre-approx"

    def score(cell):
        return min(distance(cell, anchor) for anchor in anchors), distance(cell, 286), cell

    confidence = "reverse-passage-approx" if len(anchors) == 1 else "multiple-reverse-passages-approx"
    return min(candidates, key=score), confidence


def configure_unity(client):
    import UnityPy

    manager = (client / "Dofus_Data/globalgamemanagers").read_bytes()
    version = re.search(rb"(?:6000|20\d{2})\.\d+\.\d+[abfp]\d+\x00", manager[:256])
    if version is None:
        raise ValueError("Version Unity introuvable dans globalgamemanagers")
    UnityPy.config.FALLBACK_UNITY_VERSION = version[0][:-1].decode("ascii")
    warnings.filterwarnings("ignore", category=UnityPy.exceptions.UnityVersionFallbackWarning)
    return UnityPy


def read_graph(unity, streaming):
    bundle = unity.load(str(streaming / "aa/StandaloneWindows64/worldassets_assets_all.bundle"))
    graph = bundle.container[GRAPH_ASSET].deref().read_typetree()
    transitions = set()
    for edges in graph["m_edges"]["m_values"]:
        for edge in edges["m_values"]:
            source = edge["m_from"]
            destination = edge["m_to"]
            for row in edge["m_transitions"]:
                # Pour les bords, transitionMapId désigne parfois une carte intermédiaire.
                # Le sommet m_to désigne l'autre bout de l'arête dans ce graphe.
                transitions.add(Transition(source["m_mapId"], source["m_zoneId"],
                                           destination["m_mapId"], destination["m_zoneId"],
                                           row["m_cellId"], row["m_id"], row["m_type"],
                                           row["m_skillId"], row["m_criterion"]))
                if row["m_type"] in (INTERACTIVE, CELL_TRIGGER) and row["m_transitionMapId"] != destination["m_mapId"]:
                    raise ValueError("Destinations incompatibles dans le graphe des passages")
    zones = dict(zip(graph["m_vertices"]["m_keys"], graph["m_vertices"]["m_values"], strict=True))
    return transitions, {map_id: len(zone["m_keys"]) for map_id, zone in zones.items()}


def read_maps(unity, streaming, wanted):
    maps = {}
    for path in sorted((streaming / "Content/Map/Data").glob("mapdata_assets_world_*.bundle")):
        bundle = unity.load(str(path))
        for name, pointer in bundle.container.items():
            match = re.fullmatch(r"map_(\d+)\.asset", name)
            if match is None or (map_id := int(match[1])) not in wanted:
                continue
            tree = pointer.deref().read_typetree()
            data = tree["mapData"]
            references = {item["rid"]: item["data"] for item in tree["references"]["RefIds"] if "data" in item}
            elements = defaultdict(set)
            for item in data["interactiveElements"] + data["boundingBoxes"]:
                element = references.get(item.get("rid"), item)
                if element.get("m_interactionId", 0) > 0 and "gfxId" in element and "cellId" in element:
                    elements[element["m_interactionId"]].add((element["cellId"], element["gfxId"]))
            unique = {element: next(iter(variants)) for element, variants in elements.items() if len(variants) == 1}
            walkable = frozenset(cell["cellNumber"] for cell in data["cellsData"]
                                 if cell["mov"] and not cell["nonWalkableDuringRP"])
            if map_id in maps:
                raise ValueError(f"Carte répétée dans les bundles: {map_id}")
            maps[map_id] = Map(unique, walkable)
    return maps


def route_key(row):
    return row["sourceMapId"], row["elementId"], row["destinationMapId"]


def extract(client):
    streaming = client / "Dofus_Data/StreamingAssets"
    if f"Version={VERSION}" not in (streaming / "version").read_text(encoding="utf-8-sig").splitlines():
        raise ValueError(f"Le dossier doit contenir le client {VERSION}")
    unity = configure_unity(client)
    transitions, zone_counts = read_graph(unity, streaming)
    candidates = {t for t in transitions if t.kind == CELL_TRIGGER or (t.kind == INTERACTIVE and t.skill == USE_SKILL)}
    maps = read_maps(unity, streaming, {map_id for t in candidates for map_id in (t.source, t.destination)})
    exits = defaultdict(set)
    for t in transitions:
        if 0 <= t.cell < CELL_COUNT:
            exits[t.source].add(t.cell)

    statistics = Counter()
    by_element = defaultdict(set)
    reverse = defaultdict(set)
    for t in candidates:
        origin = maps.get(t.source)
        if origin is None:
            statistics["Carte de départ absente"] += 1
            continue
        element = t.element
        if t.kind == CELL_TRIGGER:
            matches = [eid for eid, (cell, _) in origin.elements.items() if cell == t.cell]
            if len(matches) != 1:
                statistics["Déclencheur au sol sans élément unique"] += 1
                continue
            element = matches[0]
        if element not in origin.elements:
            statistics["Élément du graphe absent ou ambigu dans la carte"] += 1
            continue
        cell, _ = origin.elements[element]
        if not 0 <= cell < CELL_COUNT:
            statistics["Case de départ hors carte"] += 1
            continue
        by_element[t.source, element].add(t)
        exits[t.source].add(cell)
        if not t.criterion:
            reverse[t.source, t.source_zone, t.destination, t.destination_zone].add(cell)

    borders = defaultdict(set)
    for t in transitions:
        if t.kind == MAP_BORDER and not t.criterion and 0 <= t.cell < CELL_COUNT:
            borders[t.source, t.source_zone, t.destination, t.destination_zone].add(t.cell)

    routes = []
    for (source, element), choices in sorted(by_element.items()):
        targets = {(t.destination, t.destination_zone) for t in choices}
        if len(targets) != 1:
            statistics["Élément à destinations ou zones multiples"] += 1
            continue
        unconditional = [t for t in choices if not t.criterion]
        if not unconditional:
            statistics["Élément avec condition d’accès"] += 1
            continue
        # Si le graphe décrit le même passage par clic et par déclencheur, garder son skill explicite.
        t = min(unconditional, key=lambda item: (item.kind != INTERACTIVE, item.source_zone, item.cell))
        if t.destination not in maps:
            statistics["Carte d’arrivée absente"] += 1
            continue
        cell, gfx = maps[source].elements[element]
        back = (t.destination, t.destination_zone, source, t.source_zone)
        anchors = reverse[back] or borders[back]
        if source == t.destination:
            anchors = anchors - {cell}
        landing = landing_cell(maps[t.destination].walkable, exits[t.destination], anchors,
                               zone_counts[t.destination] == 1)
        if landing is None:
            statistics["Arrivée sans case libre ou sans repère sur carte multizone"] += 1
            continue
        arrival, confidence = landing
        routes.append(dict(sourceMapId=source, elementId=element, sourceCellId=cell, gfxId=gfx,
                           interactiveType=GENERIC_TYPE, typeSource="generic-teleport-fallback",
                           graphTransitionType=t.kind, skillId=t.skill if t.kind == INTERACTIVE else EXIT_SKILL,
                           destinationMapId=t.destination, destinationCellId=arrival,
                           sourceVersion=SOURCE, confidence=confidence, enabled=True))

    # Le serveur ne peut indexer qu'un seul passage automatique par case. Sans priorité client,
    # deux éléments à la même case sont ambigus pour cet index.
    cells = Counter((r["sourceMapId"], r["sourceCellId"]) for r in routes)
    selected = [r for r in routes if cells[r["sourceMapId"], r["sourceCellId"]] == 1]
    statistics["Passages qui partageraient une case de départ"] = len(routes) - len(selected)
    statistics["Départs dont la case Unity diffère de celle du graphe"] = sum(
        all(t.cell != row["sourceCellId"] for t in by_element[row["sourceMapId"], row["elementId"]])
        for row in selected)
    return selected, statistics, len(transitions), len(candidates), len(maps)


def write_report(path, reference, routes, statistics, transition_count, candidate_count, map_count):
    historical = sorted((r for r in reference["routes"] if r["enabled"]), key=route_key)
    current = {route_key(row): row for row in routes}
    current_by_element = {(r["sourceMapId"], r["elementId"]): r for r in routes}
    gaps = Counter()
    missing = []
    for row in historical:
        key = route_key(row)
        if key not in current:
            alternative = current_by_element.get(key[:2])
            missing.append((row, alternative))
            continue
        delta = distance(row["destinationCellId"], current[key]["destinationCellId"])
        gaps[delta] += 1

    found = sum(gaps.values())
    changed = sum(alternative is not None for _, alternative in missing)
    confidence = Counter(row["confidence"] for row in routes)
    lines = [
        "# D1b-137 · Téléporteurs du client 3.6.10.11", "",
        "## Résultat", "",
        f"Le graphe contient **{transition_count} transitions distinctes**, dont **{candidate_count}**",
        f"candidates pour les passages génériques. **{map_count} cartes** utiles ont été lues.",
        f"Le catalogue contient **{len(routes)} passages**.", "",
        "| Confiance de la case d’arrivée | Passages |", "|---|---:|",
        f"| `client-explicit` | {confidence['client-explicit']} |",
        f"| `reverse-passage-approx` | {confidence['reverse-passage-approx']} |",
        f"| `multiple-reverse-passages-approx` | {confidence['multiple-reverse-passages-approx']} |",
        f"| `destination-centre-approx` | {confidence['destination-centre-approx']} |", "",
        "## Comparaison avec les routes Giny marquées actives", "",
        "L’équivalence exige la même carte et le même élément de départ, ainsi que la même carte d’arrivée.",
        "La distance est le nombre de pas orthogonaux sur la grille isométrique, sans obstacles.",
        "La tranche « moins de deux » exclut les cases identiques. La distance deux a sa propre ligne.",
        "Ce comptage porte sur les catalogues et précède la validation serveur et les ajouts manuels.", "",
        "| Mesure | Routes |", "|---|---:|",
        f"| Référence Giny | {len(historical)} |",
        f"| Équivalents dans le catalogue client | {found} |",
        f"| Sans équivalent | {len(missing)} |",
        f"| dont même départ, autre destination proposée par le client | {changed} |",
        f"| Case d’arrivée identique | {gaps[0]} |",
        f"| Écart de moins de deux cases (distance 1) | {gaps[1]} |",
        f"| Écart de deux cases | {gaps[2]} |",
        f"| Écart supérieur à deux cases | {sum(n for d, n in gaps.items() if d > 2)} |", "",
        "## Règle d’extraction", "",
        "Le graphe `world-graph.asset` se trouve dans `aa/StandaloneWindows64/worldassets_assets_all.bundle`.",
        "Les cartes de `Content/Map/Data` donnent la case et le gfx des interactifs et des zones cliquables.",
        "Les transitions 32 donnent l’identifiant et le skill 184. Une transition au sol (type 8) est jointe",
        "à l’unique élément de sa case et reçoit le skill de repli 339. Le type interactif de repli est −1.",
        "Le serveur peut appliquer les types réseau mesurés par gfx et corriger les éléments posés sur 559.",
        "Les transitions conditionnelles et celles dont un même élément mène à plusieurs destinations ou zones",
        "sont écartées. Les autres skills interactifs du graphe concernent des usages que cet import ne gère pas.",
        "Les compteurs ci-dessous portent sur les transitions ou les éléments selon le motif.", "",
        "Aucun champ du graphe 3.6.10.11 ne donne la case d’arrivée d’un passage. `m_cellId` est la case de départ.",
        "Une case explicite et marchable serait conservée si une source en fournissait une. Sinon, l’outil",
        "cherche les passages retour entre les deux mêmes zones, puis les bords retour si nécessaire. Il choisit",
        "la case marchable hors combat la plus proche de l’un de ces repères, hors déclencheurs connus.",
        "À égalité, il préfère la case la plus proche du centre, puis le plus petit identifiant. Sans retour,",
        "il choisit la case libre la plus centrale sur une carte à zone unique. Sur une carte multizone,",
        "sans repère, il écarte la route. La règle utilise la géométrie, sans simulation du déplacement.", "",
        "| Observation | Nombre |", "|---|---:|",
    ]
    lines.extend(f"| {label} | {count} |" for label, count in sorted(statistics.items()))
    lines.extend(["", "## Routes sans équivalent à contrôler en jeu", "",
                  "| Carte départ | Élément | Case départ Giny | Carte arrivée Giny | Carte arrivée client pour cet élément |",
                  "|---:|---:|---:|---:|---:|"])
    for row, alternative in missing:
        other = alternative["destinationMapId"] if alternative else "—"
        lines.append(f"| {row['sourceMapId']} | {row['elementId']} | {row['sourceCellId']} | "
                     f"{row['destinationMapId']} | {other} |")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--client", required=True, type=Path, help="Dossier contenant Dofus_Data")
    parser.add_argument("--output", type=Path, default=ROOT / "datos/interactive_teleports_client_3.6.json")
    parser.add_argument("--compare", type=Path, help="Catalogue Giny, lu uniquement après génération, pour le rapport")
    parser.add_argument("--report", type=Path, default=ROOT / "essais/rapport-teleports.md")
    args = parser.parse_args()
    if args.compare and args.compare.resolve() in (args.output.resolve(), args.report.resolve()):
        parser.error("Le catalogue de comparaison doit rester en lecture seule")
    if args.compare and args.output.resolve() == args.report.resolve():
        parser.error("Le catalogue et le rapport doivent avoir deux chemins distincts")
    routes, statistics, transition_count, candidate_count, map_count = extract(args.client)
    if not routes:
        raise ValueError("Extraction vide")
    catalogue = dict(schemaVersion=1, generatedFor=SOURCE, source="Client world-graph.asset + maps",
                     enabledRoutes=len(routes), routes=routes)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(catalogue, ensure_ascii=False, indent=2) + "\n",
                           encoding="utf-8", newline="\n")
    print(f"{len(routes)} passages générés")
    if args.compare:
        reference = json.loads(args.compare.read_text(encoding="utf-8-sig"))
        write_report(args.report, reference, routes, statistics, transition_count, candidate_count, map_count)


if __name__ == "__main__":
    main()
