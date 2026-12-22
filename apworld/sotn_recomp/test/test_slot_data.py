import json

from ..Options import SLOT_DATA_OPTIONS, SOTNOptions
from .bases import SotnTestBase

TRACKER_KEYS = {"item_pool", "open_no4", "open_are", "boss_locations", "enemy_scroll"}


class TestSlotData(SotnTestBase):
    run_default_tests = False

    def test_only_what_the_mod_and_tracker_read(self) -> None:
        self.assertLessEqual(set(SLOT_DATA_OPTIONS), set(SOTNOptions.type_hints))
        self.world.pre_output()
        slot_data = self.world.fill_slot_data()
        self.assertEqual(set(slot_data), {*SLOT_DATA_OPTIONS, *TRACKER_KEYS, "recomp"})
        self.assertLess(len(json.dumps(slot_data)), 1024)


class TestSlotDataWithRolls(SotnTestBase):
    run_default_tests = False
    options = {"random_enemy_stats": True, "enemy_drops": "any_item", "candle_drops": "any_item",
               "shop_stock": "random_items", "random_shop_prices": True, "random_music": True, "random_colors": True}

    def test_rolls_are_sent(self) -> None:
        self.world.pre_output()
        slot_data = self.world.fill_slot_data()
        self.assertIn("rolls", slot_data["recomp"])
        self.assertLess(len(json.dumps(slot_data)), 16 * 1024)
