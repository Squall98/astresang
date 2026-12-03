"""Tests des gestes de placement du joueur tactique (30/11 nuit) : sans bot, sans serveur, sans base.

Lancer : python -m unittest test_gestes_placement   (depuis outils\\bot-testeur)
"""
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import tactique as T  # noqa: E402

BOSS, AUTRE = 4264, 999


class FauxCombat:
    """Le strict nécessaire de combat.Combat pour les méthodes des gestes."""

    def __init__(self, options=None, etats=None):
        self.bot = type("B", (), {"options_combat": dict(options or {})})()
        self.combattants = {-1: {"modele": BOSS, "case": 300}, -2: {"modele": AUTRE, "case": 400}, 7: {"case": 100}}
        self.glyphes = {}
        self._etats = etats or {}

    def option(self, nom, defaut=""):
        return str(self.bot.options_combat.get(nom, defaut))

    def etats_actifs(self, qui):
        return self._etats.get(qui, set())


def joueur(options=None, etats=None):
    j = T.Joueur.__new__(T.Joueur)      # sans __init__ : pas de base de sorts
    j.cb = FauxCombat(options, etats)
    j.options_boss, j.dernier_mode, j.element_tenu = None, {}, {}
    return j


def sort(*elements, **autres):
    s = {"lignes": [{"element": e} for e in elements], "repousse": 0, "pousse": 0, "attire": 0}
    s.update(autres)
    return s


def case_a(c, dx, dy):
    """La case à (dx, dy) de c, selon le repère de tactique.xy."""
    x, y = T.xy(c)
    for k in range(0, 1200):
        if T.xy(k) == (x + dx, y + dy):
            return k
    raise ValueError


class Desactive(unittest.TestCase):
    def test_rien_sans_option(self):
        j = joueur()
        c = 300
        for d in (case_a(c, 1, 0), case_a(c, 2, 3)):
            self.assertTrue(j.placement_ok(d, c, -1))
        self.assertTrue(j.element_ok(sort(0, 2), -1))
        self.assertEqual(j.bonus_deplacement(sort(2, repousse=2, attire=2), -1), 0.0)
        self.assertEqual(j.cases_glyphe_voulues(), set())


class Ligne(unittest.TestCase):
    def test_en_ligne(self):
        j = joueur({"en_ligne": str(BOSS)})
        c = 300
        self.assertTrue(j.placement_ok(case_a(c, 3, 0), c, -1))
        self.assertTrue(j.placement_ok(case_a(c, 0, -2), c, -1))
        self.assertFalse(j.placement_ok(case_a(c, 2, 1), c, -1))
        self.assertTrue(j.placement_ok(case_a(c, 2, 1), c, -2), "un autre monstre n'est pas touché par l'option")

    def test_hors_ligne(self):
        j = joueur({"hors_ligne": str(BOSS)})
        c = 300
        self.assertFalse(j.placement_ok(case_a(c, 3, 0), c, -1))
        self.assertTrue(j.placement_ok(case_a(c, 2, 1), c, -1))


class ContactDistance(unittest.TestCase):
    def test_selon_etat(self):
        j = joueur({"selon_etat": f"{BOSS}:11:cac,{BOSS}:12:loin"}, etats={-1: {11}})
        c = 300
        self.assertTrue(j.placement_ok(case_a(c, 1, 0), c, -1))
        self.assertFalse(j.placement_ok(case_a(c, 3, 0), c, -1))
        j.cb._etats[-1] = {12}
        self.assertFalse(j.placement_ok(case_a(c, 1, 0), c, -1))
        self.assertTrue(j.placement_ok(case_a(c, 3, 0), c, -1))
        j.cb._etats[-1] = set()
        self.assertTrue(j.placement_ok(case_a(c, 1, 0), c, -1), "sans état connu : libre")

    def test_alterner(self):
        j = joueur({"alterner": str(BOSS)})
        c = 300
        self.assertTrue(j.placement_ok(case_a(c, 1, 0), c, -1), "premier coup : libre")
        j.retenir_coup(sort(2), -1, 1)
        self.assertEqual(j.mode_voulu(-1), "loin")
        self.assertFalse(j.placement_ok(case_a(c, 1, 0), c, -1))
        j.retenir_coup(sort(2), -1, 4, porte=False)
        self.assertEqual(j.mode_voulu(-1), "loin", "un coup qui ne porte pas ne change rien")
        j.retenir_coup(sort(2), -1, 4)
        self.assertEqual(j.mode_voulu(-1), "cac")


class Elements(unittest.TestCase):
    def test_element(self):
        j = joueur({"element": f"{BOSS}:feu/air"})
        self.assertTrue(j.element_ok(sort(2), -1))
        self.assertTrue(j.element_ok(sort(2, 4), -1))
        self.assertFalse(j.element_ok(sort(0), -1))
        self.assertFalse(j.element_ok(sort(2, 1), -1))
        self.assertTrue(j.element_ok(sort(), -1), "un sort sans dommage passe")
        self.assertTrue(j.element_ok(sort(0), -2))

    def test_un_element(self):
        j = joueur({"un_element": str(BOSS)})
        self.assertFalse(j.element_ok(sort(2, 3), -1), "jamais multiélément")
        self.assertTrue(j.element_ok(sort(3), -1))
        j.retenir_coup(sort(3), -1, 2)
        self.assertTrue(j.element_ok(sort(3), -1))
        self.assertFalse(j.element_ok(sort(2), -1))


class Deplacement(unittest.TestCase):
    def test_pousser_attirer(self):
        j = joueur({"pousser": str(BOSS), "attirer": str(AUTRE)})
        self.assertEqual(j.bonus_deplacement(sort(1, repousse=2), -1), T.P("valeur_pousser"))
        self.assertEqual(j.bonus_deplacement(sort(1, attire=2), -1), 0.0)
        self.assertEqual(j.bonus_deplacement(sort(1, attire=2), -2), T.P("valeur_attirer"))
        self.assertEqual(j.bonus_deplacement(sort(1), -1), 0.0)


class Glyphe(unittest.TestCase):
    def test_finir_glyphe(self):
        j = joueur({"finir_glyphe": "1"})
        j.cb.glyphes = {1: {"sort": 50, "declenche": 51, "cases": {10, 11}}, 2: {"sort": 60, "declenche": 0, "cases": {20}}}
        self.assertEqual(j.cases_glyphe_voulues(), {10, 11, 20})
        j.cb.bot.options_combat["finir_glyphe"] = "60"
        self.assertEqual(j.cases_glyphe_voulues(), {20})


class FichierBoss(unittest.TestCase):
    def test_fichier(self):
        table = T.gestes_boss()
        # 44 pistes + 4 gardiens des anomalies (D1b-298c) : au moins les 44, autant que la fiche en déclare
        with open(os.path.join(os.path.dirname(os.path.abspath(T.__file__)), T.FICHIER_GESTES_BOSS), encoding="utf-8") as f:
            brut = T.json.load(f)
        self.assertGreaterEqual(len(table), 44)
        self.assertEqual(len(table), sum(1 for k in brut["boss"] if str(k).isdigit()))
        self.assertEqual(table[4264]["alterner"], "4264")
        for m, o in table.items():
            for nom in o:
                self.assertIn(nom, ("en_ligne", "hors_ligne", "alterner", "selon_etat", "finir_glyphe", "pousser",
                                    "attirer", "element", "un_element", "distance"), f"{m} : option {nom} inconnue")

    def test_gestes_boss_et_priorite_de_l_ordre(self):
        j = joueur({"gestes_boss": "1"})
        self.assertEqual(j.opt("alterner"), "4264")
        j2 = joueur({"gestes_boss": "1", "alterner": "0"})
        self.assertEqual(j2.opt("alterner"), "0", "l'option de l'ordre passe avant")
        self.assertEqual(joueur().opt("alterner"), "", "sans gestes_boss=1 : rien")

    def test_fusion(self):
        o = T.options_des_boss([1, 2], {1: {"pousser": "1", "finir_glyphe": "1"}, 2: {"pousser": "2", "finir_glyphe": "9"}})
        self.assertEqual(o, {"pousser": "1,2", "finir_glyphe": "1"})


class Branchement(unittest.TestCase):
    def test_vise_ok_respecte_en_ligne(self):
        j = joueur({"en_ligne": str(BOSS)})
        j.cb.tours, j.cb.moi = 1, (lambda: 7)
        j.cb.distance_voulue = lambda e: ""
        j.refus_places = set()
        s = {"pmin": 1, "pmax": 8, "modifiable": False, "ligne": False, "vue": False, "sort": 1}
        c = 300
        self.assertTrue(j.vise_ok(s, case_a(c, 3, 0), c, -1))
        self.assertFalse(j.vise_ok(s, case_a(c, 2, 1), c, -1))
        self.assertTrue(j.vise_ok(s, case_a(c, 2, 1), c), "sans cible (approche) : pas de contrainte")


class Outils(unittest.TestCase):
    def test_paires_elements(self):
        self.assertEqual(T.paires("4264:12:cac, 7790:feu ,x:1"), {4264: ["12:cac"], 7790: ["feu"]})
        self.assertEqual(T.elements_de("feu/air"), {2, 4})
        self.assertEqual(T.elements_de("3"), {3})


if __name__ == "__main__":
    unittest.main()
