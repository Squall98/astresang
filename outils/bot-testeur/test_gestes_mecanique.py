"""Tests des gestes de mécanique du joueur tactique (30/11 nuit) : sans bot, sans serveur, sans base.

Lancer : python -m unittest test_gestes_mecanique   (depuis outils\\bot-testeur)
"""
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import tactique as T  # noqa: E402
from test_gestes_placement import case_a  # noqa: E402

BOSS, AIDE, AUTRE, MOI = 4264, 1088, 999, 7


class FauxCombat:
    def __init__(self, options=None, etats=None, tours=1):
        self.bot = type("B", (), {"options_combat": dict(options or {})})()
        self.combattants = {-1: {"modele": BOSS, "case": 300, "vivant": True},
                            -2: {"modele": AIDE, "case": 400, "vivant": True},
                            -3: {"modele": AUTRE, "case": 500, "vivant": True},
                            MOI: {"case": 100, "vivant": True}}
        self.glyphes = {}
        self._etats = etats or {}
        self.tours = tours

    def option(self, nom, defaut=""):
        return str(self.bot.options_combat.get(nom, defaut))

    def etats_actifs(self, qui):
        return self._etats.get(qui, set())

    def moi(self):
        return MOI


def joueur(options=None, etats=None, tours=1):
    j = T.Joueur.__new__(T.Joueur)
    j.cb = FauxCombat(options, etats, tours)
    j.options_boss, j.dernier_mode, j.element_tenu = None, {}, {}
    j.ennemis = [-1, -2, -3]
    j.vue = lambda a, b: True
    return j


def sort(*elements, **autres):
    s = {"lignes": [{"element": e} for e in elements], "repousse": 0, "pousse": 0, "attire": 0}
    s.update(autres)
    return s


TOUTES = ("cible_d_abord", "jamais", "en_dernier", "pas_si_etat", "attendre_etat", "sans_pousser",
          "element_selon_etat", "element_tour", "element_des_morts", "selon_mon_etat", "loin_de", "fin_contact",
          "fin_hors_vue", "distance")


class Eteint(unittest.TestCase):
    def test_rien_sans_option(self):
        j = joueur({"gestes_boss": "1"}, etats={-1: {29, 30, 5354}, MOI: {3542}}, tours=5)
        for e in (-1, -2, -3):
            self.assertTrue(j.cible_permise(e))
            self.assertTrue(j.element_ok(sort(0, 2), e))
            self.assertFalse(j.sans_pousser(sort(2, repousse=2, attire=1), e))
        self.assertEqual(j.fin_penalite(301), 0)
        self.assertTrue(j.placement_ok(case_a(300, 1, 0), 300, -1))
        self.assertTrue(j.placement_ok(case_a(300, 3, 1), 300, -1))
        self.assertFalse(j.meca())

    def test_gestes_boss_ne_lit_pas_la_mecanique(self):
        j = joueur({"gestes_boss": "1"})
        j.cb.combattants[-1]["modele"] = 1045
        for nom in TOUTES[:-1]:
            self.assertEqual(j.opt(nom), "", nom)

    def test_gestes_mecanique_lit_le_fichier(self):
        j = joueur({"gestes_mecanique": "1"})
        j.cb.combattants[-1]["modele"] = 1045
        self.assertEqual(j.opt("en_dernier"), "1045,1088")
        self.assertEqual(j.opt("loin_de"), "1088:2")
        j2 = joueur({"gestes_mecanique": "1", "gestes_boss": "1"})
        j2.cb.combattants[-1]["modele"] = 4264
        self.assertEqual(j2.opt("alterner"), "4264", "les gestes de placement restent")


class Cibles(unittest.TestCase):
    def test_en_dernier(self):
        j = joueur({"en_dernier": f"{BOSS},{AIDE}"})
        self.assertFalse(j.cible_permise(-1))
        self.assertFalse(j.cible_permise(-2))
        self.assertTrue(j.cible_permise(-3))
        j.ennemis = [-1, -2]
        self.assertTrue(j.cible_permise(-1), "plus personne d'autre : on le frappe")

    def test_pas_si_etat_et_attendre_etat(self):
        j = joueur({"pas_si_etat": f"{BOSS}:5354"}, etats={-1: {5354}})
        self.assertFalse(j.cible_permise(-1))
        self.assertTrue(j.cible_permise(-3))
        j = joueur({"pas_si_etat": "0:77"}, etats={-3: {77}})
        self.assertFalse(j.cible_permise(-3), "0 : tout monstre")
        j = joueur({"attendre_etat": f"{BOSS}:571"})
        self.assertFalse(j.cible_permise(-1))
        j.cb._etats = {-1: {571}}
        self.assertTrue(j.cible_permise(-1))

    def test_sans_pousser(self):
        j = joueur({"sans_pousser": str(BOSS)})
        self.assertTrue(j.sans_pousser(sort(2, repousse=2), -1))
        self.assertTrue(j.sans_pousser(sort(2, attire=1), -1))
        self.assertFalse(j.sans_pousser(sort(2), -1))
        self.assertFalse(j.sans_pousser(sort(2, repousse=2), -3))
        self.assertTrue(joueur({"sans_pousser": "0"}).sans_pousser(sort(2, pousse=1), -3))


class Elements(unittest.TestCase):
    def test_element_selon_etat(self):
        j = joueur({"element_selon_etat": f"{BOSS}:30:feu/air,{BOSS}:29:terre/eau"}, etats={-1: {30}})
        self.assertTrue(j.element_ok(sort(2), -1))
        self.assertTrue(j.element_ok(sort(4, 2), -1))
        self.assertFalse(j.element_ok(sort(1), -1))
        j.cb._etats = {-1: {29}}
        self.assertTrue(j.element_ok(sort(3), -1))
        self.assertFalse(j.element_ok(sort(2), -1))
        j.cb._etats = {}
        self.assertTrue(j.element_ok(sort(1), -1), "sans l'état : tout élément")

    def test_element_tour(self):
        attendu = {1: 3, 2: 2, 3: 1, 4: 4, 5: 3}
        for tour, el in attendu.items():
            j = joueur({"element_tour": f"{BOSS}:eau>feu>terre>air"}, tours=tour)
            self.assertTrue(j.element_ok(sort(el), -1), tour)
            self.assertFalse(j.element_ok(sort((el % 4) + 1), -1), tour)
            self.assertTrue(j.element_ok(sort((el % 4) + 1), -3), "autre monstre libre")

    def test_element_des_morts(self):
        j = joueur({"element_des_morts": f"{BOSS}:{AIDE}=air,{BOSS}:{AUTRE}=feu"})
        self.assertFalse(j.cible_permise(-1), "personne n'est mort : pas encore")
        j.cb.combattants[-2]["vivant"] = False
        j.ennemis = [-1, -3]
        self.assertTrue(j.cible_permise(-1))
        self.assertTrue(j.element_ok(sort(4), -1))
        self.assertFalse(j.element_ok(sort(2), -1))
        self.assertTrue(j.element_ok(sort(2), -3))


class Placement(unittest.TestCase):
    def test_selon_mon_etat(self):
        j = joueur({"selon_mon_etat": f"{BOSS}:3542:cac"}, etats={MOI: {3542}})
        self.assertTrue(j.placement_ok(case_a(300, 1, 0), 300, -1))
        self.assertFalse(j.placement_ok(case_a(300, 3, 0), 300, -1))
        j.cb._etats = {}
        self.assertTrue(j.placement_ok(case_a(300, 3, 0), 300, -1))

    def test_distance_seulement_avec_la_mecanique(self):
        loin = case_a(300, 3, 0)
        self.assertTrue(joueur({"gestes_boss": "1", "distance": f"{BOSS}:cac"}).placement_ok(loin, 300, -1))
        self.assertFalse(joueur({"gestes_mecanique": "1", "distance": f"{BOSS}:cac"}).placement_ok(loin, 300, -1))


class FinDeTour(unittest.TestCase):
    def test_loin_de(self):
        j = joueur({"loin_de": f"{AIDE}:2"})
        self.assertEqual(j.fin_penalite(case_a(400, 1, 0)), 1)
        self.assertEqual(j.fin_penalite(case_a(400, 2, 0)), 0)
        self.assertEqual(j.fin_penalite(case_a(400, 1, 0), loin_seul=True), 1)

    def test_loin_de_par_periode(self):
        pres = case_a(300, 2, 0)
        for tour, voulu in {1: 0, 3: 0, 4: 1, 5: 1, 6: 0, 8: 1, 9: 1, 10: 0}.items():
            j = joueur({"loin_de": f"{BOSS}:4:5:4"}, tours=tour)
            self.assertEqual(j.fin_penalite(pres), voulu, tour)

    def test_fin_contact_et_hors_vue(self):
        j = joueur({"fin_contact": str(AIDE)})
        self.assertEqual(j.fin_penalite(case_a(400, 1, 0)), 0)
        self.assertEqual(j.fin_penalite(case_a(400, 2, 0)), 1)
        j = joueur({"fin_hors_vue": str(AIDE)})
        self.assertEqual(j.fin_penalite(100), 1)
        j.vue = lambda a, b: False
        self.assertEqual(j.fin_penalite(100), 0)
        j.cb.combattants[-2]["vivant"] = False
        j.vue = lambda a, b: True
        self.assertEqual(j.fin_penalite(100), 0, "mort : plus rien à fuir")


class Poids(unittest.TestCase):
    def test_cible_d_abord(self):
        j = joueur({"cible_d_abord": str(AUTRE)})
        j.cb.allies_de_depart = []
        j.cb.modeles = lambda nom: set()
        j.vise = None
        j.monstre = lambda e: {"menace": 100.0, "pm": 3, "portee": 1}
        j.vie = lambda e: 1000
        j.insensible = lambda e: False
        w = j.poids_des_cibles()
        self.assertGreater(w[-3], 5 * w[-1])
        j2 = joueur()
        j2.cb.allies_de_depart, j2.cb.modeles, j2.vise = [], (lambda nom: set()), None
        j2.monstre, j2.vie, j2.insensible = j.monstre, j.vie, j.insensible
        w2 = j2.poids_des_cibles()
        self.assertAlmostEqual(w2[-3], w2[-1], msg="sans l'option : rien ne change")


class Fichier(unittest.TestCase):
    def test_fichier(self):
        table = {m: o for m, o in T.gestes_meca().items() if o}
        self.assertGreaterEqual(len(table), 20)
        brut = T.gestes_boss()
        for m, o in table.items():
            self.assertEqual(brut.get(m), {}, f"{m} : la mécanique ne va qu'aux boss sans geste de placement")
            for nom, v in o.items():
                self.assertIn(nom, TOUTES + ("selon_etat",), f"{m} : option {nom} inconnue")
                self.assertTrue(v)


if __name__ == "__main__":
    unittest.main()
