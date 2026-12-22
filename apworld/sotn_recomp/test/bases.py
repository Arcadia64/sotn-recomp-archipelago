from test.bases import WorldTestBase

from .. import SotnWorld


class SotnTestBase(WorldTestBase):
    game = SotnWorld.game
    world: SotnWorld

    def reachable(self, location: str, *items: str) -> bool:
        """Whether a location is in reach with exactly these items."""
        state = self.multiworld.state.copy()
        for item in items:
            state.collect(self.world.create_item(item), prevent_sweep=True)
        return self.world.get_location(location).can_reach(state)
