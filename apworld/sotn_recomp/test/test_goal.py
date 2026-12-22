from ..Locations import DEFEAT_RICHTER, INVERTED_LOCATIONS, INVERTED_RELICS, KILL_DRACULA
from ..Rules import BOSSES
from .bases import SotnTestBase

VLAD = ("Heart of vlad", "Tooth of vlad", "Rib of vlad", "Ring of vlad", "Eye of vlad")


class TestDefeatDracula(SotnTestBase):
    options = {"goal": "defeat_dracula"}

    def test_needs_vlads_relics(self) -> None:
        self.assertTrue(self.reachable(KILL_DRACULA, "Soul of bat", "Holy glasses", "Jewel of open", *VLAD))
        for relic in VLAD:
            others = [other for other in VLAD if other != relic]
            self.assertFalse(self.reachable(KILL_DRACULA, "Soul of bat", "Holy glasses", "Jewel of open", *others))


class TestDefeatRichter(SotnTestBase):
    options = {"goal": "defeat_richter", "enemysanity": True}

    def test_no_inverted_castle(self) -> None:
        names = {location.name for location in self.multiworld.get_locations(self.player)}
        self.assertIn(DEFEAT_RICHTER, names)
        self.assertFalse(names & INVERTED_LOCATIONS)
        self.assertFalse({item.name for item in self.multiworld.itempool} & set(INVERTED_RELICS))


class TestAllBosses(SotnTestBase):
    options = {"all_bosses": True}

    def test_goal_takes_every_boss(self) -> None:
        goal = self.world.get_location(KILL_DRACULA)
        state = self.multiworld.state.copy()
        for item in self.multiworld.itempool:
            state.collect(item, prevent_sweep=True)
        self.assertEqual(len(BOSSES), 20)
        for boss in BOSSES:
            self.assertFalse(goal.can_reach(state), f"in reach without {boss.name}")
            state.collect(self.world.create_event(boss.defeated), prevent_sweep=True)
        self.assertTrue(goal.can_reach(state))
