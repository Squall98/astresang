import unittest

from faire_teleports_client import distance, landing_cell


class LandingCellTests(unittest.TestCase):
    def test_keeps_an_explicit_walkable_cell(self):
        self.assertEqual((382, "client-explicit"), landing_cell({382, 400}, {382}, {400}, True, 382))

    def test_rejects_an_explicit_unwalkable_cell(self):
        self.assertIsNone(landing_cell({400}, set(), {382}, True, 382))

    def test_uses_isometric_distance_and_avoids_exit_cells(self):
        self.assertEqual(1, distance(414, 400))
        self.assertEqual(2, distance(414, 413))
        self.assertEqual((400, "reverse-passage-approx"),
                         landing_cell({400, 413, 414}, {414}, {414}, True))

    def test_prefers_the_centre_then_the_lowest_id_for_equal_distances(self):
        self.assertEqual((272, "reverse-passage-approx"),
                         landing_cell({272, 273, 300}, set(), {286}, True))

    def test_marks_several_distinct_return_anchors(self):
        self.assertEqual((400, "multiple-reverse-passages-approx"),
                         landing_cell({100, 400}, set(), {20, 414}, False))

    def test_uses_the_centre_only_when_the_destination_has_one_zone(self):
        self.assertEqual((272, "destination-centre-approx"), landing_cell({272, 400}, set(), [], True))
        self.assertIsNone(landing_cell({272, 400}, set(), [], False))

    def test_rejects_a_destination_without_safe_cells(self):
        self.assertIsNone(landing_cell({400}, {400}, {400}, True))


if __name__ == "__main__":
    unittest.main()
