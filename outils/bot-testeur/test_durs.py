"""Tests des options « 12 donjons durs » du joueur tactique (1/12) : sans bot, sans serveur, sans base.

Lancer : python -m unittest test_durs   (depuis outils\\bot-testeur)
"""
import asyncio
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import tactique as T  # noqa: E402
from test_gestes_mecanique import joueur, MOI  # noqa: E402

FICHES = {1044: {"pm": 5, "tue": -1, "tue_pose": 6}, 7219: {"pm": 5, "tue": 1, "tue_pose": -1},
          999: {"pm": 3, "tue": -1, "tue_pose": -1}}


def dur(options=None, tours=1):
    j = joueur(options, tours=tours)
    j.cb.combattants[-1]["modele"] = 1044      # case 300
    j.cb.combattants[-2]["modele"] = 7219      # case 400
    j.cb.combattants[-3]["modele"] = 999       # case 500
    j.cb.degats_sur = {}
    j.monstre = lambda qui: dict(FICHES.get(j.cb.combattants.get(qui, {}).get("modele"), {"pm": 3}), menace=100.0)
    j.tous_ennemis = [-1, -2, -3]
    return j


class Eteint(unittest.TestCase):
    def test_rien_sans_option(self):
        j = dur(tours=5)
        self.assertEqual(j.expo_tueurs(400), 0)
        self.assertEqual(j.portee_tueur(-1), -1)      # la mort posée ne compte pas sans tueurs_indirects
        self.assertEqual(j.sans_progres_de(), set())
        self.assertFalse(j.bloque())
        self.assertFalse(j.ronde_dangereuse())
        j.suivre_progres()
        self.assertFalse(j.__dict__.get("_progres"))


class Tueurs(unittest.TestCase):
    def test_portee(self):
        j = dur({"tueurs_indirects": "1"})
        self.assertEqual(j.portee_tueur(-1), 5 + 6)
        self.assertEqual(j.portee_tueur(-2), 5 + 1)
        self.assertEqual(j.portee_tueur(-3), -1)

    def test_hors_portee(self):
        j = dur({"hors_portee_tueur": "1"})
        self.assertEqual(j.expo_tueurs(400), 1)       # sur 7219 (contact, 5 PM)
        self.assertEqual(j.expo_tueurs(300), 0)       # 1044 : seulement avec tueurs_indirects
        j.cb.bot.options_combat["tueurs_indirects"] = "1"
        self.assertEqual(j.expo_tueurs(300), 1)
        self.assertEqual(j.expo_tueurs(400), 2)


class Progres(unittest.TestCase):
    def test_sans_progres_et_bloque(self):
        j = dur({"sans_progres": "2"}, tours=1)
        vies = {-1: 1000, -2: 1000, -3: 1000}
        j.vie = lambda e: vies[e]
        for t in range(1, 6):
            j.cb.tours = t
            j.cb.degats_sur[-1] = j.cb.degats_sur.get(-1, 0) + 500     # frappé, mais il se relève
            j.suivre_progres()
        self.assertEqual(j.sans_progres_de(), {-1})
        self.assertTrue(j.bloque())
        vies[-3] = 400                                                    # un autre tombe : ça progresse
        j.suivre_progres()
        self.assertFalse(j.bloque())

    def test_frappe_qui_porte(self):
        j = dur({"sans_progres": "2"})
        vies = {-1: 1000, -2: 1000, -3: 1000}
        j.vie = lambda e: vies[e]
        for t in range(1, 4):
            j.cb.tours = t
            j.cb.degats_sur[-1] = j.cb.degats_sur.get(-1, 0) + 100
            vies[-1] -= 100
            j.suivre_progres()
        self.assertEqual(j.sans_progres_de(), set())


class Proteger(unittest.TestCase):
    def test_ronde(self):
        j = dur({"proteger_ronde": "4,10"}, tours=3)
        self.assertTrue(j.ronde_dangereuse())
        j.cb.tours = 4
        self.assertTrue(j.ronde_dangereuse())
        j.cb.tours = 6
        self.assertFalse(j.ronde_dangereuse())

    def test_bouclier_avant_la_ronde(self):
        j = dur({"proteger_ronde": "4"}, tours=3)
        lances = []
        bouclier = {"sort": 1, "bouclier": 500, "renfort": 0, "lignes": [], "case_libre": False, "soin": 0}
        coup = {"sort": 2, "bouclier": 0, "renfort": 0, "lignes": [{"element": 0}], "case_libre": False, "soin": 0}
        j.sorts = [coup, bouclier]
        j.cb.ma_case = lambda: 100
        j.disponible = lambda s, l, pa: True
        j.vise_ok = lambda s, a, b, c=None: True

        async def lancer(s, cible, case, l, quoi="", attendu=None):
            lances.append((s["sort"], cible, quoi))
            return True
        j.lancer = lancer
        self.assertTrue(asyncio.run(j.se_proteger(6, {})))
        self.assertEqual(lances, [(1, MOI, "protection")])
        j.cb.tours = 7
        self.assertFalse(asyncio.run(j.se_proteger(6, {})))


class Fiche(unittest.TestCase):
    def test_fiche_12_durs(self):
        p = os.path.join(os.path.dirname(os.path.abspath(__file__)), "cas", "vraie-victoire-12-durs", "donjons.json")
        if not os.path.exists(p):
            self.skipTest("fiche absente")
        with open(p, encoding="utf-8") as f:
            fiche = T.json.load(f)
        donjons = {int(c["cle"].split(":")[0]) for c in fiche["cas"]}
        self.assertEqual(donjons, {28, 31, 109, 139, 141, 147, 149, 151, 158, 159, 161, 162})
        connues = ("tueurs_indirects", "hors_portee_tueur", "tueur_d_abord", "invocations_d_abord", "proteger_ronde",
                   "sans_progres")
        for c in fiche["cas"]:
            for ligne in c["quand"]:
                if ligne.startswith(("salle ", "combat ")):
                    self.assertIn("joueur=tactique", ligne, c["id"])
                    self.assertTrue(any(o + "=" in ligne for o in connues), c["id"])


if __name__ == "__main__":
    unittest.main()
