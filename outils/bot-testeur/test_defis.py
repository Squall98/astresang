"""Tests des défis tenus par le joueur tactique (nuit du 1/12, D1b-275) : conditions du client -> options, puis
chaque option (pas_tour, fin_tour, versatile, blitzkrieg, mains_propres, barbare, un_element_tous,
pas_les_invocations). Sans bot, sans serveur, sans base.

Lancer : python -m unittest test_defis   (depuis outils\\bot-testeur)
"""
import asyncio
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import tactique as T  # noqa: E402
import gestes_plus as GP  # noqa: E402
from test_gestes_mecanique import joueur, MOI, BOSS  # noqa: E402

# Quelques fiches du catalogue du client (datos/retos_3.6.10.10.json), recopiées telles quelles
RETOS = {
    285: {"nombre": "Zombi", "cumplimiento": "TM=1,0", "descripcion": "Utiliza solo un punto de movimiento en cada turno."},
    281: {"nombre": "Nómada", "cumplimiento": "TM=m,0&TT=0,0", "descripcion": "…"},
    273: {"nombre": "Estatua", "cumplimiento": "Tm<1,0", "descripcion": "…"},
    274: {"nombre": "Manos limpias", "cumplimiento": "Sd!0", "descripcion": "…"},
    286: {"nombre": "Audaz", "cumplimiento": "TD<2,hc0,e1", "descripcion": "…"},
    773: {"nombre": "Prudente", "cumplimiento": "TD>1,hc0,e1", "descripcion": "…"},
    278: {"nombre": "Pegajoso", "cumplimiento": "TD<2,hc0,hc0", "descripcion": "…"},
    776: {"nombre": "Anacoreta", "cumplimiento": "TD>1,hc0,hc0", "descripcion": "…"},
    282: {"nombre": "Blitzkrieg", "cumplimiento": "SW<1,1", "descripcion": "…"},
    758: {"nombre": "Versátil", "cumplimiento": "SAt0", "descripcion": "…"},
    763: {"nombre": "Elemental", "cumplimiento": "SC=hc0,e,t", "descripcion": "…"},
    752: {"nombre": "Primero", "cumplimiento": "CK#5684,1", "descripcion": "{0} debe ser eliminado el primero."},
    767: {"nombre": "Último", "cumplimiento": "Ck#5683,1", "descripcion": "{0} debe ser eliminado el último."},
    775: {"nombre": "Bárbaro", "cumplimiento": "Ma=1",
          "descripcion": "Los personajes aliados deben acabar con los enemigos usando un arma."},
    1102: {"nombre": "Protección", "cumplimiento": "Ma=1",
           "descripcion": "Ninguna invocación enemiga debe ser eliminada por un luchador aliado."},
    272: {"nombre": "Crono", "cumplimiento": "ST<9", "descripcion": "…"},
    753: {"nombre": "Superviviente", "cumplimiento": "Sa=0,hc0", "descripcion": "…"},
}


def jo(options=None, tours=1):
    j = joueur(options, tours=tours)
    j.table_retos = RETOS
    cb = j.cb
    cb.ma_case = lambda: 100
    cb.pisables = lambda: list(range(0, 560))
    cb.cases_dangereuses = lambda: set()
    cb.interdites = set()
    cb.chemin_vers = lambda vus, but: [cb.ma_case(), but]
    j.amis = {MOI}
    j.tous_ennemis = [-1, -2, -3]
    return j


def sort(n, pa=3, par_tour=2, par_cible=2, lignes=None, **v):
    s = {"sort": n, "pa": pa, "par_tour": par_tour, "par_cible": par_cible, "intervalle": 0, "attente": 0,
         "lignes": lignes if lignes is not None else [{"element": 1, "direct": True}]}
    s.update(v)
    return s


class Conditions(unittest.TestCase):
    def test_chaque_condition(self):
        attendu = {285: {"pas_tour": "1"}, 281: {"pas_tour": "tout"}, 273: {"pas_tour": "0"},
                   274: {"mains_propres": "1"}, 286: {"fin_tour": "contact_ennemi"}, 773: {"fin_tour": "loin_ennemi"},
                   278: {"fin_tour": "contact_allie"}, 776: {"fin_tour": "loin_joueur"}, 282: {"blitzkrieg": "1"},
                   758: {"versatile": "1"}, 763: {"un_element_tous": "1"}, 752: {"cible_d_abord": "5684"},
                   767: {"en_dernier": "5683"}, 775: {"barbare": "1"}, 1102: {"pas_les_invocations": "1"},
                   272: {}, 753: {}}
        for i, o in attendu.items():
            self.assertEqual(T.options_de_defi(RETOS[i]), o, RETOS[i]["nombre"])

    def test_plusieurs_defis_reunis(self):
        o = T.options_des_defis([285, 286, 773, 752], RETOS)
        self.assertEqual(o["pas_tour"], "1")
        self.assertEqual(o["fin_tour"], "contact_ennemi,loin_ennemi")
        self.assertEqual(o["cible_d_abord"], "5684")

    def test_defis_sur_l_ordre(self):
        j = jo({"tenir": "285,286"})
        self.assertEqual(j.opt("pas_tour"), "1")
        self.assertEqual(j.fins_de_tour(), ["contact_ennemi"])
        # une option écrite sur l'ordre passe avant
        j = jo({"tenir": "285", "pas_tour": "tout"})
        self.assertEqual(j.opt("pas_tour"), "tout")

    def test_catalogue_du_client(self):
        atelier = r"<atelier>"
        if not os.path.isdir(atelier):
            self.skipTest("atelier absent")
        table = T.retos(atelier)
        self.assertEqual(T.options_de_defi(table.get(285)), {"pas_tour": "1"})
        self.assertEqual(T.options_de_defi(table.get(775)), {"barbare": "1"})


class Eteint(unittest.TestCase):
    def test_rien_sans_option(self):
        j = jo()
        for nom in ("pas_tour", "mains_propres", "fin_tour", "blitzkrieg", "versatile", "un_element_tous", "barbare",
                    "pas_les_invocations"):
            self.assertEqual(j.opt(nom), "", nom)
        self.assertEqual(j.fin_defi(101), 0)
        self.assertEqual(j.pm_permis(3), 3)
        self.assertFalse(j.immobile())
        s = sort(1)
        self.assertTrue(j.sort_permis_par_defi(s))
        opts = [(10.0, 50.0, s, -1, 300)]
        self.assertEqual(j.blitz(opts, {}, 6), opts)
        self.assertFalse(j.coup_barbare_refuse(100, 300, -1, 99999))

    def test_options_passees_au_second(self):
        for nom in ("tenir", "pas_tour", "mains_propres", "fin_tour", "blitzkrieg", "versatile", "barbare"):
            self.assertIn(nom, GP.GESTES_PLACEMENT)


class Pas(unittest.TestCase):
    def test_zombi_un_pas_par_tour(self):
        j = jo({"pas_tour": "1"}, tours=4)
        self.assertEqual(j.pm_permis(3), 1)
        j._pas = {4: 1}
        self.assertEqual(j.pm_permis(3), 0)

    def test_zombi_marche_coupee_a_un_pas(self):
        j = jo({"pas_tour": "1"}, tours=2)
        vus = []

        async def marcher(chemin):
            vus.append(list(chemin))
            j.cb.ma_case = lambda: chemin[-1]
            return True
        j.cb.marcher = marcher
        self.assertTrue(asyncio.run(j.marcher([100, 101, 102, 103])))
        self.assertEqual(vus, [[100, 101]])
        self.assertEqual(j.pas_faits(), 1)
        self.assertFalse(asyncio.run(j.marcher([101, 102])))     # plus rien ce tour

    def test_statue_immobile(self):
        j = jo({"tenir": "273"})
        self.assertTrue(j.immobile())
        self.assertEqual(j.pm_permis(3), 0)

    def test_abri_force_hors_de_la_case(self):
        j = jo({"pas_tour": "1"})
        j.cb.combattants[-1]["case"] = 300
        j.monstre = lambda qui: {"pm": 3, "portee": 1, "menace": 100.0}
        j.a_distance, j.portee_max, j.ennemis = True, 6, [-1, -2, -3]
        j.cb.bonnes_cases = lambda: set()
        j.cases_glyphe_voulues = lambda: set()
        j.expo_tueurs = lambda c: 0
        vus = {100: None, 101: 100, 99: 100}
        self.assertIn(j.abri(vus, 3, forcer=True), (101, 99))
        self.assertEqual(j.abri(vus, 3, forcer=True, parmi=[99]), 99)


class FinDeTour(unittest.TestCase):
    def test_audaz_et_prudente(self):
        j = jo({"fin_tour": "contact_ennemi"})
        j.cb.combattants[-1]["case"] = 300
        self.assertEqual(j.fin_defi(315), 0)
        self.assertEqual(j.fin_defi(310), 1)
        self.assertEqual(j.fin_penalite(310), 1)
        self.assertTrue(j.contact_voulu())
        j = jo({"fin_tour": "loin_ennemi"})
        self.assertEqual(j.fin_defi(315), 1)
        self.assertEqual(j.fin_defi(315, loin_seul=True), 1)
        self.assertEqual(j.fin_defi(310), 0)

    def test_pegajoso_compte_l_invocation_anacoreta_non(self):
        j = jo({"fin_tour": "contact_allie"})
        j.cb.combattants[8] = {"case": 201, "vivant": True, "invocation": True}
        j.amis = {MOI, 8}
        self.assertEqual(j.fin_defi(215), 0)
        self.assertEqual(j.fin_defi(400), 1)
        j = jo({"fin_tour": "loin_joueur"})
        j.cb.combattants[8] = {"case": 201, "vivant": True, "invocation": True}
        j.cb.combattants[9] = {"case": 251, "vivant": True}
        j.amis = {MOI, 8, 9}
        self.assertEqual(j.fin_defi(215), 0)
        self.assertEqual(j.fin_defi(237), 1)


class Sorts(unittest.TestCase):
    def test_versatile_une_fois_par_tour(self):
        j = jo({"tenir": "758"})
        j.cb.modeles = lambda nom: set()
        j.recharges, j.refus_du_tour = {}, T.defaultdict(int)
        s = sort(1)
        self.assertTrue(j.disponible(s, {}, 6))
        self.assertFalse(j.disponible(s, {1: 1}, 6))
        j.vie = lambda e: 10000
        total, premier = j.plan([(10.0, 100.0, s, -1, 300)], {}, 12)
        self.assertEqual(total, 10.0)            # une seule fois sur les deux permises

    def test_blitzkrieg_n_entame_que_ce_qui_tombe(self):
        j = jo({"blitzkrieg": "1"}, tours=3)
        j.vie = lambda e: {-1: 1000, -2: 150}[e]
        s = sort(1)
        opts = [(9.0, 100.0, s, -1, 300), (5.0, 100.0, s, -2, 400)]
        garde = j.blitz(opts, {}, 6)
        self.assertEqual([o[3] for o in garde], [-2])
        j.entames = {-1: 3}                       # déjà frappé ce tour : on l'achève quand même
        self.assertEqual(sorted(o[3] for o in j.blitz(opts, {}, 6)), [-2, -1])

    def test_mains_propres_poison_seulement(self):
        j = jo({"tenir": "274"})
        direct = sort(1)
        poison = sort(2, lignes=[{"element": 4, "direct": False}])
        self.assertFalse(j.sort_permis_par_defi(direct))
        self.assertTrue(j.sort_permis_par_defi(poison))
        self.assertTrue(j.sort_permis_par_defi(sort(3, lignes=[])))     # sans dommage

    def test_barbare_acheve_au_contact(self):
        j = jo({"tenir": "775"})
        j.vie = lambda e: 500
        self.assertTrue(j.coup_barbare_refuse(100, 300, -1, 400))    # peut achever, de loin
        self.assertFalse(j.coup_barbare_refuse(315, 300, -1, 400))   # au contact
        self.assertFalse(j.coup_barbare_refuse(100, 300, -1, 100))   # ne peut pas achever
        self.assertFalse(j.sort_permis_par_defi(sort(2, lignes=[{"element": 4, "direct": False}])))

    def test_un_element_pour_tout_le_combat(self):
        j = jo({"tenir": "763"})
        terre, feu, deux = sort(1), sort(2, lignes=[{"element": 2}]), sort(3, lignes=[{"element": 1}, {"element": 2}])
        self.assertTrue(j.element_ok(terre, -1))
        self.assertFalse(j.element_ok(deux, -1))
        j.retenir_coup(feu, -2, 3)
        self.assertFalse(j.element_ok(terre, -1))
        self.assertTrue(j.element_ok(feu, -3))

    def test_protection_laisse_les_invocations(self):
        j = jo({"tenir": "1102"})
        j.cb.combattants[-2]["invocation"] = True
        self.assertFalse(j.cible_permise(-2))
        self.assertTrue(j.cible_permise(-1))

    def test_frapper_des_retient_les_premieres_rondes(self):
        self.assertFalse(jo({}, tours=1).retenir())
        self.assertTrue(jo({"frapper_des": "3"}, tours=2).retenir())
        self.assertFalse(jo({"frapper_des": "3"}, tours=3).retenir())

    def test_audaz_ne_sort_pas_du_contact_par_un_bond(self):
        j = jo({"tenir": "286"})
        j.a_distance = True
        j.immobile = lambda: False
        j.tacle = lambda *a: (0, 0)
        self.assertFalse(asyncio.run(j.bondir(7, {})))

    def test_pas_jusqu_au_contact(self):
        boss = 300
        libres = set(range(0, 560)) - {boss}       # comme se_rapprocher : les cases des vivants ne sont pas libres
        pas = T.pas_jusqu_au_contact(libres, [boss])
        colle = next(T.voisins4(boss))
        self.assertEqual(pas[colle], 0)
        loin = next(v for v in T.voisins4(colle) if T.dist(v, boss) == 2)
        self.assertEqual(pas[loin], 1)
        self.assertNotIn(boss, pas)
        self.assertEqual(T.pas_jusqu_au_contact(libres - {boss} - set(T.voisins4(boss)), [boss]), {})

    def test_approche_contact_va_au_plus_pres(self):
        j = jo({"tenir": "286"})
        j.vivants = [(-1, 300)]
        j.tous_ennemis = [-1]
        j.cb.combattants[-1]["case"] = 300
        loin = [c for c in range(560) if T.dist(c, 300) == 6][:3]
        pres = next(c for c in range(560) if T.dist(c, 300) == 2)
        self.assertEqual(j.approche_contact({c: None for c in loin + [pres]}), pres)

    def test_marcher_puis_bondir_vers_l_autre_ile(self):
        j = jo({"tenir": "769"})
        j.cb.combattants.setdefault(j.cb.moi(), {})["pm"] = 6
        j.cb.ma_case = lambda: 141
        j.pm_permis = lambda pm: pm
        j.pas_possibles = lambda pa, pm: ({141: None, 155: 141, 199: 155}, pa)
        j.cb.chemin_vers = lambda vus, c: [141, 155, 199][:[141, 155, 199].index(c) + 1]
        j.vise_ok = lambda s, depuis, vers, cible=None: depuis == 199 and vers == 286
        fait = []

        async def marcher(chemin):
            fait.append(("marche", chemin[-1]))
            return True

        async def lancer(s, cible, case, lances, quoi=None, attendu=None):
            fait.append(("bond", case))
            return True
        j.marcher, j.lancer = marcher, lancer
        self.assertTrue(asyncio.run(j.marcher_puis_bondir({"sort": 1}, 7, {}, {286: 0, 287: 0, 315: 1})))
        self.assertEqual(fait, [("marche", 199), ("bond", 286)])

    def test_audaz_sans_repousser(self):
        self.assertFalse(jo({"tenir": "286"}).sort_permis_par_defi(sort(4, repousse=2)))
        self.assertTrue(jo({"tenir": "286"}).sort_permis_par_defi(sort(4)))
        self.assertTrue(jo({}).sort_permis_par_defi(sort(4, repousse=2)))

    def test_primero_et_ultimo(self):
        j = jo({"tenir": "752,767"})
        self.assertEqual(j.opt("cible_d_abord"), "5684")
        self.assertEqual(j.opt("en_dernier"), "5683")


if __name__ == "__main__":
    unittest.main()


class Gardiens(unittest.TestCase):
    """Nuit du 1/12 : frapper_invulnerables=<m> (Chronomorphes) et approche_apres_preparation=1, éteints par défaut."""

    def test_eteints(self):
        j = jo()
        self.assertEqual(j.opt("frapper_invulnerables"), "")
        self.assertEqual(j.opt("approche_apres_preparation"), "")

    def test_frapper_un_invulnerable(self):
        j = jo({"frapper_invulnerables": str(BOSS)}, tours=2)
        j.intouchable = lambda e, distance=None: e == -1
        j.valeur = lambda s, depuis, e, case: (0.0, 0.0)
        j.cibles, j.attaques, j.memo = [-1], [sort(1, selon_depart=False, pousse=0)], {}
        j.disponible = lambda s, lances, pa: True
        j.vise_ok = lambda s, depuis, vers, cible=None: True
        j.cible_permise = lambda e: True
        j.sans_pousser = lambda s, e: False
        out = j.options(100, {}, 6)
        self.assertEqual(len(out), 1)
        self.assertEqual(out[0][0], 2 * T.P("valeur_invulnerable"))     # élément pas encore donné : double
        j.retenir_coup(sort(1), -1, 3)
        j.memo = {}
        self.assertEqual(j.options(100, {}, 6)[0][0], T.P("valeur_invulnerable"))
        j = jo(tours=2)
        j.intouchable = lambda e, distance=None: e == -1
        j.valeur = lambda s, depuis, e, case: (0.0, 0.0)
        j.cibles, j.attaques, j.memo = [-1], [sort(1, selon_depart=False, pousse=0)], {}
        j.disponible = lambda s, lances, pa: True
        j.vise_ok = lambda s, depuis, vers, cible=None: True
        j.cible_permise = lambda e: True
        j.sans_pousser = lambda s, e: False
        self.assertEqual(j.options(100, {}, 6), [])


class BarbareAuContact(unittest.TestCase):
    def test_reste_au_contact_quand_il_faiblit(self):
        j = jo({"barbare": "1"})
        j.monstre = lambda e: {"vie": 1000}
        j.vie = lambda e: 900
        self.assertEqual(j.fins_de_tour(), [])
        j.vie = lambda e: 200
        self.assertEqual(j.fins_de_tour(), ["contact_ennemi"])
        self.assertEqual(jo().fins_de_tour(), [])
