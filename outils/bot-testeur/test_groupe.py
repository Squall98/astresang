"""Tests du bot en groupe (1/12 après-midi) : rôles, allonge, rapprocher (tactique.py), tours_stricts (combat.py, défaut
de Kelba), gestes du groupe de 3-4 bots (gestes_groupe.py). Sans bot, sans serveur, sans base.

Lancer : python -m unittest test_groupe   (depuis outils\\bot-testeur)
"""
import asyncio
import os
import sys
import types
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import tactique as T  # noqa: E402
import combat as CB  # noqa: E402
import gestes_plus as GP  # noqa: E402
import gestes_groupe as GG  # noqa: E402
from test_gestes_mecanique import joueur, MOI  # noqa: E402

AMI, AMI2 = 8, 9


def groupe(options=None):
    j = joueur(options)
    cb = j.cb
    cb.combattants[AMI] = {"case": 120, "vivant": True, "vie_max": 1000, "perdu": 500}
    cb.combattants[AMI2] = {"case": 140, "vivant": True, "vie_max": 1000, "perdu": 100}
    cb.ma_case = lambda: 100
    cb.soins = 0
    cb.pisables = lambda: list(range(0, 560))
    cb.cases_dangereuses = lambda: set()
    cb.interdites = set()
    cb.chemin_vers = lambda vus, but: [cb.ma_case(), but]
    j.amis = {MOI, AMI, AMI2}
    j.tous_ennemis = [-1, -2, -3]
    j.vivants = [(i, f["case"]) for i, f in cb.combattants.items()]
    j.monstre = lambda qui: {"menace": 900.0 if qui == -1 else 100.0, "pm": 3, "tue": -1}
    j.vie = lambda qui: 1000
    j.disponible = lambda s, lances, pa: not lances.get(s["sort"])
    j.vise_ok = lambda s, depuis, vers, cible=None: True
    j.faits = []

    async def lancer(s, cible, case, lances, quoi="", attendu=None):
        lances[s["sort"]] = 1
        j.faits.append((s["sort"], cible, case, quoi))
        return True
    j.lancer = lancer
    return j


def sort(n, **v):
    s = {"sort": n, "lignes": [], "soin": 0, "renfort": 0, "bouclier": 0, "allonge": 0, "case_libre": False,
         "pa": 2, "par_tour": 1}
    s.update(v)
    return s


def jouer(coro):
    return asyncio.run(coro)


class Eteint(unittest.TestCase):
    def test_rien_sans_option(self):
        j = groupe()
        for nom in ("tank", "soin_allies", "proteger_allies", "proteger_toujours", "allonge", "rapprocher"):
            self.assertEqual(j.opt(nom), "", nom)
        self.assertEqual(j.fin_penalite(next(iter(T.voisins4(300))) + 40), 0)
        j.sorts = [sort(1, soin=50), sort(2, allonge=6, case_libre=False), sort(3, bond=True, case_libre=True)]
        self.assertFalse(jouer(j.soigner_allies(6, {}, {100: None, 101: 100})))
        self.assertFalse(jouer(j.proteger_tank(6, {})))
        self.assertFalse(jouer(j.s_allonger(6, {})))
        self.assertFalse(jouer(j.se_rapprocher(6, {})))
        self.assertEqual(j.faits, [])

    def test_combat_sans_tours_stricts(self):
        c = combat_faux({})
        c.tour_commence, c.tour_de, c.tours = 3, -2, 4
        self.assertTrue(c.toujours_mon_tour())
        self.assertFalse(c.hors_de_mon_tour())


class Roles(unittest.TestCase):
    def test_role_allume_ses_options(self):
        self.assertEqual(groupe({"role": "tank"}).opt("tank"), "1")
        self.assertEqual(groupe({"role": "soin"}).opt("soin_allies"), "1")
        self.assertEqual(groupe({"role": "degats"}).opt("hors_portee_tueur"), "1")
        self.assertEqual(groupe({"role": "degats", "hors_portee_tueur": "0"}).opt("hors_portee_tueur"), "0")

    def test_tank_finit_colle_au_plus_menacant(self):
        j = groupe({"role": "tank"})
        self.assertEqual(j.le_plus_menacant(), -1)
        self.assertEqual(j.fin_penalite(next(iter(T.voisins4(300)))), 0)
        self.assertEqual(j.fin_penalite(100), 1)

    def test_tank_bouclier_au_contact(self):
        j = groupe({"role": "tank"})
        j.sorts = [sort(5, bouclier=300)]
        self.assertFalse(jouer(j.proteger_tank(6, {})))          # personne au contact
        j.cb.combattants[-1]["case"] = next(iter(T.voisins4(100)))
        self.assertTrue(jouer(j.proteger_tank(6, {})))
        self.assertEqual(j.faits[0][:2], (5, MOI))

    def test_soin_le_plus_touche_d_abord(self):
        j = groupe({"role": "soin"})
        self.assertEqual([q for q, _ in j.blesses(0.7)], [AMI])          # AMI2 n'a perdu que 10 %
        self.assertEqual([q for q, _ in j.blesses(0.95)], [AMI, AMI2])
        j.sorts = [sort(1, soin=80), sort(2, lignes=[{"element": 1}])]
        self.assertTrue(jouer(j.soigner_allies(6, {}, {100: None})))
        self.assertEqual(j.faits[0][:2], (1, AMI))
        self.assertEqual(j.cb.soins, 1)

    def test_soin_marche_s_il_le_faut(self):
        j = groupe({"role": "soin"})
        j.sorts = [sort(1, soin=80)]
        j.vise_ok = lambda s, depuis, vers, cible=None: depuis == 101
        marches = []

        async def marcher(ch):
            marches.append(ch[-1])
            j.cb.ma_case = lambda: ch[-1]
            return True
        j.cb.marcher = marcher
        self.assertTrue(jouer(j.soigner_allies(6, {}, {100: None, 101: 100})))
        self.assertEqual(marches, [101])


class Allonge(unittest.TestCase):
    def test_allonge(self):
        j = groupe({"allonge": "1"})
        j.sorts = [sort(2, allonge=1.0), sort(4, allonge=9.0), sort(6, lignes=[{"element": 1}], allonge=5)]
        self.assertTrue(jouer(j.s_allonger(6, {})))
        self.assertEqual(j.faits[0][0], 4)                     # le plus d'allonge d'abord, jamais un sort qui frappe

    def test_rapprocher(self):
        j = groupe({"rapprocher": "4264"})                     # -1 (case 300)
        j.sorts = [sort(3, bond=True, case_libre=True)]
        self.assertTrue(jouer(j.se_rapprocher(6, {})))
        self.assertEqual(T.dist(j.faits[0][2], 300), 1)
        j2 = groupe({"rapprocher": "1"})
        self.assertEqual(j2.cibles_a_rapprocher(), [-1])

    def test_gestes_groupe_lit_le_champ_groupe(self):
        j = groupe({"gestes_mecanique": "1"})
        j.cb.combattants[-1]["modele"] = 5781
        self.assertEqual(j.opt("rapprocher"), "")
        j = groupe({"gestes_groupe": "1"})
        j.cb.combattants[-1]["modele"] = 5781
        self.assertEqual(j.opt("rapprocher"), "5781")
        self.assertEqual(j.opt("allonge"), "1")


class FauxBot:
    def __init__(self, options):
        self.perso = MOI
        self.options_combat = dict(options)
        self.evenements = types.SimpleNamespace(put_nowait=lambda ev: None)
        self.lignes = []

    def log(self, t):
        self.lignes.append(t)


def combat_faux(options):
    c = CB.Combat.__new__(CB.Combat)
    c.bot = FauxBot(options)
    c.remettre()
    c.actif = True
    c.note = lambda t: c.journal.append(t)
    return c


class ToursStricts(unittest.TestCase):
    def setUp(self):
        self.R = CB.R
        CB.R = lambda cle, repli=None: 0.05 if cle in ("combat.tours_stricts_attente_s", "pauses.combat.jouer_3") \
            else self.R(cle, repli)

    def tearDown(self):
        CB.R = self.R

    def test_a_toi_de_ce_tour_une_seule_fois(self):
        c = combat_faux({"tours_stricts": "1"})
        c.tour_de, c.tours = MOI, 3
        c.recevoir("jyj", b"")
        self.assertEqual(c.jyj_tour, 3)
        self.assertTrue(jouer(c.a_toi_de_ce_tour()))
        self.assertFalse(jouer(c.a_toi_de_ce_tour()))           # « à toi » resté du même tour : déjà joué

    def test_a_toi_d_un_autre_tour_ignore(self):
        c = combat_faux({"tours_stricts": "1"})
        c.tour_de, c.tours = MOI, 3
        c.recevoir("jyj", b"")
        c.tours = 4                                             # jzc du tour 4, son « à toi » pas encore là
        self.assertFalse(jouer(c.a_toi_de_ce_tour()))

    def test_a_toi_du_compagnon_ne_compte_pas(self):
        c = combat_faux({"tours_stricts": "1"})
        c.tours, c.tour_de = 2, -2                              # Kelba : « à toi » pendant le tour du compagnon -2
        c.est_mon_compagnon = lambda q: False
        c.mes_invocations = lambda: []
        c.combattants[-2] = {"case": 10, "vivant": True}
        c.recevoir("jyj", b"")
        self.assertIsNone(c.jyj_tour)

    def test_pas_de_geste_ni_de_fin_de_tour_hors_de_son_tour(self):
        c = combat_faux({"tours_stricts": "1"})
        c.tour_de, c.tours, c.tour_commence = MOI, 4, 4
        self.assertTrue(c.toujours_mon_tour())
        self.assertFalse(c.hors_de_mon_tour())
        c.tour_de = -2
        self.assertTrue(c.hors_de_mon_tour())
        self.assertFalse(jouer(c.marcher([1, 2])))
        c.tour_de, c.tours = MOI, 5                             # le VRAI tour suivant : pas la fin du tour 4
        self.assertFalse(c.toujours_mon_tour())


class Groupe(unittest.TestCase):
    def setUp(self):
        self.ordres = []
        ordres = self.ordres

        async def ordre_au_second(bot, ligne, delai=None, qui=None):
            ordres.append((qui, ligne))
            return {"verdict": "ok", "arrive": True, "nom": "Essai" + str(qui), "perso": 50,
                    "accepte": {"groupe": 77}, "combat": "commencé"}
        self.C = types.SimpleNamespace(ordre_au_second=ordre_au_second, OK="ok", BOT="bot", KO="ko",
                                       GRAVITE={"ok": 0, "bot": 2, "ko": 3}, EchecGeste=Exception)
        GG.gestes(self.C)
        GP.C = self.C

    def test_branchement(self):
        g = GG.gestes(self.C)
        self.assertEqual(set(g), {"personnage", "allie", "groupe-allies", "allie-combat"})
        self.assertIn("allie", GP.AVEC_GUILLEMETS)
        self.assertEqual(GG.qui_de({"qui": "c, d"}), ["c", "d"])
        with self.assertRaises(Exception):
            GG.qui_de({"qui": "a"})

    def test_allie_et_combat(self):
        ctx = {}
        jouer(GG.g_allie(None, {"qui": "c,d", "geste": "chat texte=.soigner"}, ctx))
        self.assertEqual(self.ordres, [("c", "geste chat texte=.soigner"), ("d", "geste chat texte=.soigner")])
        self.assertEqual(GG.options_combat({"role": "soin", "joueur": "tactique", "qui": "c", "tours_stricts": "1"}),
                         "role=soin joueur=tactique tours_stricts=1")

        async def combat_et_fin():
            await GG.g_allie_combat(None, {"qui": "c", "role": "soin", "auto": "0"}, ctx)
            ctx["allies"]["c"]["groupe"] = 77
            await GG.resultats_des_allies(None, ctx)
            await GG.allies_quittent(None, ctx)
        avant = GG.G
        GG.G = lambda cle, repli: 0 if cle.endswith("_s") and cle != "combat_attente_s" else repli
        try:
            jouer(combat_et_fin())
        finally:
            GG.G = avant
        self.assertIn(("c", "jouer-combat 40 role=soin"), self.ordres)
        self.assertEqual(ctx["allies_resultats"]["c"]["combat"]["combat"], "commencé")
        self.assertTrue(ctx["allies"]["c"]["quitte"])
        self.assertEqual(self.ordres[-1], ("c", "geste envoyer op=inh f2=77"))


if __name__ == "__main__":
    unittest.main()


class TestNomDuPersonnageRepris(unittest.TestCase):
    """1/12 : un personnage repris sans jeu prend son vrai nom (l'invitation de groupe part par le nom)."""

    def test_nom_relu_dans_la_copie(self):
        import pathlib
        import sqlite3
        import tempfile
        import personae
        with tempfile.TemporaryDirectory() as d:
            (pathlib.Path(d) / "bases").mkdir()
            c = sqlite3.connect(os.path.join(d, "bases", "world.db"))
            c.execute("create table Characters (Id integer, Name text)")
            c.execute("insert into Characters values (13825576, 'Testeurc-eniripsa')")
            c.commit(); c.close()
            bot = types.SimpleNamespace(atelier=pathlib.Path(d), perso=13825576, perso_choisi=13825576, perso_nom="Essaiun")
            personae.nommer_le_personnage(bot)
            self.assertEqual(bot.perso_nom, "Testeurc-eniripsa")
            bot2 = types.SimpleNamespace(atelier=pathlib.Path(d), perso=1, perso_choisi=1, perso_nom="Essaiun")
            personae.nommer_le_personnage(bot2)
            self.assertEqual(bot2.perso_nom, "Essaiun")
