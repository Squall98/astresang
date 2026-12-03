"""30/11 nuit : sans jeu, l'attendu « objet » lit la hausse en base (CharacterItems) quand le bot n'a rien vu."""
import asyncio
import gc
import pathlib
import sqlite3
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).parent))
import campagne  # noqa: E402


class FauxBot:
    def __init__(self, atelier):
        self.atelier = atelier
        self.moteur = "sans-jeu"


class TestObjetEnBase(unittest.TestCase):
    def setUp(self):
        self.dossier = tempfile.TemporaryDirectory()
        at = pathlib.Path(self.dossier.name)
        (at / "bases").mkdir()
        self.db = at / "bases" / "world.db"
        self.ecrire("CREATE TABLE CharacterItems (CharacterId INTEGER, Gid INTEGER, Quantity INTEGER)",
                    "INSERT INTO CharacterItems VALUES (7, 996, 2)")
        self.bot = FauxBot(at)
        self.valeurs = {"perso": 7}
        self.a = {"type": "objet", "objet": 996, "min": 1}
        self.avant = {id(self.a): campagne.lire_base(self.bot, campagne.requete_objet(996), "world", self.valeurs)}
        self.ctx = {"objets": [], "messages": []}
        self._R = campagne.R
        campagne.R = lambda cle, defaut=None: 0.2 if cle == "campagne.base_attente_s" else (0.05 if cle == "campagne.base_pas_s" else defaut)

    def ecrire(self, *requetes):
        c = sqlite3.connect(self.db)
        try:
            for r in requetes:
                c.execute(r)
            c.commit()
        finally:
            c.close()

    def tearDown(self):
        campagne.R = self._R
        gc.collect()        # lire_base ne ferme pas sa connexion (with = transaction) : Windows garde le fichier sinon
        self.dossier.cleanup()

    def juger(self):
        return asyncio.run(campagne.verifier(self.bot, self.a, self.ctx, self.valeurs, self.avant))

    def test_hausse_en_base_compte(self):
        self.ecrire("INSERT INTO CharacterItems VALUES (7, 996, 1)")
        bon, detail = self.juger()
        self.assertTrue(bon, detail)

    def test_rien_en_base_reste_ko(self):
        bon, _ = self.juger()
        self.assertFalse(bon)

    def test_objet_vu_par_le_bot_suffit(self):
        self.ctx["objets"] = [(996, 1)]
        bon, _ = self.juger()
        self.assertTrue(bon)


if __name__ == "__main__":
    unittest.main()
