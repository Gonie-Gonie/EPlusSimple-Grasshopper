from pathlib import Path
import runpy
import unittest


ROOT = Path(__file__).resolve().parents[2]
normalize = runpy.run_path(str(ROOT / "tools/python-reference/generate_reference.py"))["canonicalize_runtime_addresses"]


class ReferenceIdfAddressTests(unittest.TestCase):
    def test_reused_pointer_in_different_schedule_names_yields_the_same_fixture(self):
        def idf(occupied_pointer):
            hvac = "Profile-HVACOperating:AND:0xabc1234:INVERTED"
            occupied = "Profile-Occupied:AND:" + occupied_pointer + ":INVERTED"
            return f'Schedule:Compact,"{hvac}";\nSchedule:Compact,{occupied};\nUse,{occupied},{hvac};'

        actual, count = normalize(idf("0xabc1234"))
        self.assertEqual((actual, count), normalize(idf("0xdef5678")))
        self.assertEqual(2, count)
        self.assertEqual(2, actual.count("0xAUTO0000"))
        self.assertEqual(2, actual.count("0xAUTO0001"))

    def test_distinct_names_within_one_template_keep_their_references(self):
        a, b = "Route,with!punctuation:0xabc1234", "Route,with!punctuation:0xdef5678"
        definitions = f'Schedule:Compact,"{a}";\nSchedule:Compact,"{b}";'
        correct = f'{definitions}\nUse,"{b}","{a}"; ! unrelated 0xabc1234'
        output, count = normalize(correct)
        self.assertEqual(2, count)
        self.assertIn('Use,"Route,with!punctuation:0xAUTO0001","Route,with!punctuation:0xAUTO0000";', output)
        self.assertTrue(output.endswith("! unrelated 0xabc1234"))
        self.assertNotEqual(output, normalize(correct.replace(f'Use,"{b}"', f'Use,"{a}"'))[0])
        self.assertNotEqual(output, normalize(correct.replace(b, a))[0])
