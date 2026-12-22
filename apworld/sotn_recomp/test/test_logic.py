from .bases import SotnTestBase

FLYING_SPOT = "Castle Keep - Open Area Top Left Alcove"
ENEMY_JUMP = "Enemysanity - Corpseweed"


class TestNoTricks(SotnTestBase):
    options = {"enemysanity": True}

    def test_flying(self) -> None:
        self.assertTrue(self.reachable(FLYING_SPOT, "Jewel of open", "Soul of bat"))
        self.assertTrue(self.reachable(FLYING_SPOT, "Jewel of open", "Form of mist", "Power of mist"))
        self.assertFalse(self.reachable(FLYING_SPOT, "Jewel of open", "Gravity boots", "Leap stone"))

    def test_enemy_above_the_floor(self) -> None:
        self.assertFalse(self.reachable(ENEMY_JUMP))
        self.assertTrue(self.reachable(ENEMY_JUMP, "Leap stone"))
        self.assertTrue(self.reachable(ENEMY_JUMP, "Gravity boots"))


class TestTricks(SotnTestBase):
    options = {"tricks_in_logic": True}

    def test_mid_air_jumps_fly(self) -> None:
        self.assertTrue(self.reachable(FLYING_SPOT, "Jewel of open", "Gravity boots", "Leap stone"))


class TestFaerieScroll(SotnTestBase):
    options = {"enemysanity": True, "enemysanity_needs_faerie_scroll": True}

    def test_enemies_need_the_scroll(self) -> None:
        self.assertFalse(self.reachable("Enemysanity - Zombie"))
        self.assertTrue(self.reachable("Enemysanity - Zombie", "Faerie scroll"))


class TestNoLogic(SotnTestBase):
    options = {"no_logic": True}

    def test_everything_in_reach(self) -> None:
        self.assertTrue(self.reachable(FLYING_SPOT))
