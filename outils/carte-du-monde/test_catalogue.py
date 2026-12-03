"""Tests de catalogue.py (étape DP-25), sans UnityPy : python -m unittest test_catalogue (depuis ce dossier)."""
import struct
import unittest

import catalogue


def _catalogue_fabrique():
    """Un morceau de catalogue écrit comme celui du client : « 1/12.jpg », « worldmaps/28 », deux maillons, le GUID."""
    b = bytearray(b"\x00" * 16)
    def chaine(s):
        b.extend(struct.pack("<I", len(s))); a = len(b); b.extend(s.encode()); return a
    a1 = chaine("1/12.jpg")
    a2 = chaine("worldmaps/28")
    m2 = len(b); b.extend(struct.pack("<II", a2, 0xFFFFFFFF))
    b.extend(struct.pack("<II", a1, m2))
    chaine("000d1f541973cd848a8a7222af368f04")
    return bytes(b)


class Tests(unittest.TestCase):
    def test_la_cle_d_une_tuile_se_lit_a_l_envers_par_ses_maillons(self):
        tuiles, rates = catalogue.cles_du_catalogue(_catalogue_fabrique())
        self.assertEqual({"000d1f541973cd848a8a7222af368f04": (28, "1", 12)}, tuiles)
        self.assertEqual([], rates)

    def test_disposition_du_monde_des_douze(self):
        self.assertEqual((10, 8, 10000, 8000), catalogue.disposition(10000, 8000, "1"))
        self.assertEqual((4, 4, 4000, 3200), catalogue.disposition(10000, 8000, "0.4"))

    def test_la_derniere_colonne_et_la_derniere_ligne_sont_rognees(self):
        self.assertEqual((784, 1024), catalogue.taille_attendue(10, 10, 8, 10000, 8000))
        self.assertEqual((1024, 832), catalogue.taille_attendue(71, 10, 8, 10000, 8000))
        self.assertIsNone(catalogue.taille_attendue(81, 10, 8, 10000, 8000))

    def test_arrondi_au_multiple_de_4_accepte_mais_pas_une_autre_numerotation(self):
        self.assertTrue(catalogue.taille_conforme((415, 1024), (416, 1024)))
        self.assertTrue(catalogue.taille_conforme((452, 1024), (448, 1024)))
        self.assertFalse(catalogue.taille_conforme((784, 1024), (1024, 1024)))

    def test_texte_client(self):
        corps = "Monde des Douze".encode()
        b = bytes([2]) + b"fr" + struct.pack("<i", 2) + struct.pack("<ii", 5, 0) + struct.pack("<ii", 868482, 24)
        b = b + bytes([0]) + bytes([len(corps)]) + corps
        self.assertEqual("Monde des Douze", catalogue.texte_client(b, 868482))
        self.assertEqual("", catalogue.texte_client(b, 4))


if __name__ == "__main__":
    unittest.main()

