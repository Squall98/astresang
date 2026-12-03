"""Tests du geste reglage-base (1/12/2026) : base de réglages d'une fausse copie, sans serveur ni jeu.

Lancer : python -m unittest test_reglages_base   (depuis outils\bot-testeur)
"""
import asyncio
from contextlib import closing
import os
import sqlite3
import sys
import tempfile
import types
import unittest
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import gestes_reglages as GR  # noqa: E402


class FausseCampagne:
    OK, KO, BOT = "ok", "ko", "bot"
    AVANT_CAS = {}

    class EchecGeste(Exception):
        def __init__(self, verdict, detail):
            super().__init__(detail)
            self.verdict = verdict


class FauxBot:
    def __init__(self, atelier):
        self.atelier = Path(atelier)
        self.moteur = "avec-jeu"
        self.lignes = []

    def log(self, t):
        self.lignes.append(t)


class TestReglagesBase(unittest.TestCase):
    def setUp(self):
        GR.relire()
        self.tmp = tempfile.TemporaryDirectory()
        self.atelier = Path(self.tmp.name) / "ateliers" / "essai" / "Astresang"
        (self.atelier / "bases").mkdir(parents=True)
        self.f = GR.base_de(self.atelier)
        GR.C = FausseCampagne
        sys.modules["gestes_plus"] = types.SimpleNamespace(AVEC_GUILLEMETS=set())

    def tearDown(self):
        sys.modules.pop("gestes_plus", None)
        self.tmp.cleanup()

    def test_normaliser(self):
        self.assertEqual(GR.normaliser("essai.ouvert", "oui"), "true")
        self.assertEqual(GR.normaliser("tenues.tete_sur_carte", "NON"), "false")
        self.assertEqual(GR.normaliser("tenues.maximum", " 1 000 "), "1000")
        # D1b-312 : 1 et 0 restent des nombres (réglages Entier : banque.prix_par_objet, tenues.maximum…)
        self.assertEqual(GR.normaliser("banque.prix_par_objet", "1"), "1")
        self.assertEqual(GR.normaliser("ouverture.plafond", "0"), "0")
        self.assertEqual(GR.normaliser("essai.ouvert", "true"), "true")
        self.assertEqual(GR.normaliser("taux.butin", "1.5"), "1.5")
        self.assertEqual(GR.normaliser("coffre_guilde.niveaux_onglets", "1,1,1,1"), "1,1,1,1")
        self.assertIsNone(GR.normaliser("guilde_xp.paliers", "defaut"))
        self.assertEqual(GR.normaliser("accueil.message", "non"), "non")

    def test_refuse_les_vraies_bases(self):
        self.assertFalse(GR.est_une_copie(GR.ICI.parents[1] / "bases" / "reglages.db"))
        self.assertFalse(GR.est_une_copie(Path(self.tmp.name) / "ailleurs" / "reglages.db"))
        self.assertTrue(GR.est_une_copie(self.f))
        with self.assertRaises(GR.Refus):
            GR.ecrire(GR.ICI.parents[1] / "bases" / "reglages.db", "essai.ouvert", "true")

    def test_ecrire_puis_meme_valeur_puis_defaut(self):
        self.assertEqual(GR.ecrire(self.f, "essai.ouvert", "true"), (None, "true", True))
        self.assertEqual(GR.ecrire(self.f, "essai.ouvert", "oui"), ("true", "true", False))
        self.assertEqual(GR.lister(self.f), {"essai.ouvert": "true"})
        self.assertEqual(GR.ecrire(self.f, "essai.ouvert", "defaut"), ("true", None, True))
        self.assertEqual(GR.lister(self.f), {})
        with closing(sqlite3.connect(self.f)) as c:
            h = c.execute("SELECT Cle, Avant, Apres, Qui FROM Historique ORDER BY Id").fetchall()
        self.assertEqual(h, [("essai.ouvert", None, "true", "bot-testeur"), ("essai.ouvert", "true", None, "bot-testeur")])

    def test_ignorees(self):
        j = ("[Réglages] 300 réglages, 2 changés (reglages.db).\n"
             "[Réglages] Valeur ignorée (réglage inconnu ou valeur qui ne va plus) : taux.butin = abc.\n")
        self.assertEqual(len(GR.ignorees(j, {"taux.butin"})), 1)
        self.assertEqual(GR.ignorees(j, {"essai.ouvert"}), [])

    def test_geste_avec_jeu(self):
        bot = FauxBot(self.atelier)
        run = asyncio.run
        with self.assertRaises(FausseCampagne.EchecGeste) as e:      # valeur changée : pas de redémarrage possible
            run(GR.g_reglage_base(bot, {"cle": "montures.xp_combat", "valeur": "true"}, {}))
        self.assertEqual(e.exception.verdict, "bot")
        self.assertEqual(GR.lister(self.f)["montures.xp_combat"], "true")
        bot._reglages_en_attente.clear()                            # copie redémarrée à la main, on rejoue
        ctx = {}
        run(GR.g_reglage_base(bot, {"cle": "montures.xp_combat", "valeur": "oui"}, ctx))
        self.assertFalse(ctx["reglages_base"][0]["change"])

    def test_redemarrer_non_attend_le_cas_suivant(self):
        bot = FauxBot(self.atelier)
        asyncio.run(GR.g_reglage_base(bot, {"cle": "tenues.maximum", "valeur": "50", "redemarrer": "non"}, {}))
        self.assertEqual(bot._reglages_en_attente, {"tenues.maximum"})
        asyncio.run(GR.avant_cas(bot))          # avec le jeu : raté, noté, ne juge pas le cas
        self.assertTrue(any("raté" in ligne for ligne in bot.lignes))

    def test_branchement(self):
        g = GR.gestes(FausseCampagne)
        self.assertIn("reglage-base", g)
        self.assertIn("reglage-base", FausseCampagne.AVANT_CAS)
        self.assertIn("reglage-base", sys.modules["gestes_plus"].AVEC_GUILLEMETS)

    def test_ligne_de_commande(self):
        self.assertEqual(GR.main([str(self.atelier), "essai.degats_pourcent=100", "essai.ouvert=oui"]), 0)
        self.assertEqual(GR.lister(self.f), {"essai.degats_pourcent": "100", "essai.ouvert": "true"})


if __name__ == "__main__":
    unittest.main()
