import contextlib
import io
import os
import unittest
from unittest.mock import patch

import derive_npc_spawns as derive


class PlacementsDeDonneurs(unittest.TestCase):
    def test_donneur_present_ailleurs_et_retrait_ecrit(self):
        donnees = {
            "npc_spawns_derived.json": {"spawns": [{"map": 10, "npc": 7, "cell": 100}]},
            "quests_3.6.10.10.json": {
                "quests": {"1": {"givers": [[7, 10], [7, 20], [7, 30], [7, 40], [7, 50]], "steps": [2]}},
                "steps": {"2": {"dialog": 300}},
            },
            "map_walkable_cells.json": {str(carte): [100, 101] for carte in (10, 20, 30, 40, 50)},
            "npcs_reales.json": {"npcs": [{"mapa": 20, "npc": 8, "casilla": 100}]},
            "spawns.json": {"spawns": [{"map": 30, "npc": 7, "cell": 100, "remove": True}]},
            "dungeons.json": {"1": {"entrance": 40}},
            "entrees_donjons.json": {"donjons": {"1": {"gardien": {"pnj": 7, "case": 100}}}},
            "poses-mj.json": {"poses": [{"carte": 50, "pnj": 7, "case": 100, "retire": True}]},
        }
        sortie = io.StringIO()
        with patch.object(derive, "lire", side_effect=lambda chemin: donnees[os.path.basename(chemin)]), \
             patch.object(derive.os.path, "exists", side_effect=lambda chemin: os.path.basename(chemin) in donnees), \
             patch.object(derive.sys, "argv", ["derive", "--racine", "racine-fictive", "--essai"]), \
             contextlib.redirect_stdout(sortie):
            self.assertEqual(0, derive.main())
        self.assertIn("1 placement(s) à ajouter, 1 PNJ, 1 carte(s).", sortie.getvalue())
        self.assertIn("20/7 à la case 101", sortie.getvalue())


if __name__ == "__main__":
    unittest.main()
