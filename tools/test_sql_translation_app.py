"""Unit tests for the application that proves the SQL translation."""

import unittest

from sql_translation_app import next_second


class NextSecondTests(unittest.TestCase):
    def test_the_next_timestamp_exists_after_the_last_second_of_a_minute_or_year(self):
        self.assertEqual("20261225173059", next_second("20261225173058"))
        self.assertEqual("20261225173100", next_second("20261225173059"))
        self.assertEqual("20270101000000", next_second("20261231235959"))


if __name__ == "__main__":
    unittest.main()
