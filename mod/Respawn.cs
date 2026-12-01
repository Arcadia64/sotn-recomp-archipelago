#nullable enable
using System;
using RecompOne.Runtime.Context;
using RecompOne.Runtime.Memory;
using RecompOne.Runtime.Modding;
using Sotn;

namespace SotnArchipelago;

// After a death, back at the last save without the Game Over screen, the title or the file select (the
// player's choice in the Archipelago window: never, after a DeathLink death, or after every death).
// Game Over is a game state of its own (g_GameState 3, HandleGameOver), entered once the death animation is
// over. On that state's first frame, before anything of the screen is set up, the file in play is read from
// the memory card and loaded the way the file select loads it: ApplySaveData, entry mode 1 (Alucard wakes at
// the save point), then the game's own Now Loading. So what comes back is exactly what loading the file by
// hand gives. With no save to go back to (a new game not saved yet, another seed's file), the game's own Game
// Over runs.
static class Respawn
{
    public enum After { GameOver, LinkDeath, EveryDeath }
    public static readonly string[] Choices = ["Game Over", "Reload save (DeathLink only)", "Reload save (always)"];
    const string Key = "Archipelago.AfterDeath";
    static int? _mode;

    public static After Mode
    {
        get => (After)(_mode ??= Math.Clamp(ModSettings.View.GetInt(Key, (int)After.LinkDeath), 0, Choices.Length - 1));
        set
        {
            _mode = (int)value;
            ModSettings.View.SetInt(Key, (int)value);
            ModSettings.Save();
        }
    }

    const uint GameStepAddr = 0x80073060;       // g_GameStep: 0 on the first frame of a state (SetGameState)
    const uint EntryModeAddr = 0x8003C730;      // D_8003C730: how the next stage is entered
    const uint EntryAtSavePoint = 1;            //   1: at the save point of the saved room (a loaded save)
    const uint CardPortAddr = 0x80097924;       // D_80097924: memory card port of the file in play (-1: none)
    const uint CardSlotAddr = 0x8006C378;       // D_8006C378: the number in the file's name (-1: not saved yet)
    const uint CharacterAddr = 0x8003C9A0;      // g_PlayableCharacter: 0 = Alucard
    const uint DemoModeAddr = 0x80097914;       // g_DemoMode: not 0 in the title screen's demos
    const uint FileNameAddr = 0x800DC194;       // "BASLUS-00067DRAX00": what MakeMemcardPath puts the number in
    const uint SaveBufferAddr = 0x8007EFE4;     // g_Pix: where the file select and the save room hold a save block
    const uint ApplySaveDataAddr = 0x800EA2B0;  // s32 ApplySaveData(SaveData*): -1 if it isn't a save
    const uint StartLoadingAddr = 0x800E4970;   // func_800E4970: Game_NowLoading from step 2, as after the file select

    const int BlockSize = 0x2000, FilesPerCard = 15, FileNameLength = 16;
    const int CharacterOffset = 0x230, SizeOffset = 0x234, SaveDataSize = 0x11CC;
    const int CastleFlagsOffset = 0x6C8, PastIntroFlag = 0x34, SeedFlag = 0xF6;
    const int PrologueStage = 0x1F;

    [PreHook("dra", "HandleGameOver")]
    static bool BeforeGameOver(CpuContext c, IMemory m)
    {
        if (m.ReadU32(GameStepAddr) != 0) return true;          // the Game Over screen is already running
        if (!Applies(m)) return true;
        if (ReadSave(m, out string why) is not { } save)
        {
            Log.Info($"not going back to the last save ({why}): Game Over");
            return true;
        }

        for (int i = 0; i < BlockSize; i++) m.WriteU8(SaveBufferAddr + (uint)i, save[i]);
        if ((int)GameApi.Call(c, m, ApplySaveDataAddr, SaveBufferAddr) < 0)
        {
            Log.Error("the game didn't take the save: Game Over");
            return true;
        }
        m.WriteU32(EntryModeAddr, EntryAtSavePoint);
        GameApi.Call(c, m, StartLoadingAddr);
        GameRules.OnRespawn();
        Log.Info("back at the last save, without the Game Over screen");
        return false;                                           // the Game Over handler doesn't run
    }

    static bool Applies(IMemory m)
    {
        var mode = Mode;
        if (mode == After.GameOver || mode == After.LinkDeath && !GameRules.DiedByLink) return false;
        return m.ReadU8(Game.StageIdAddr) != PrologueStage      // the prologue ends through the Game Over state
            && m.ReadU32(DemoModeAddr) == 0
            && m.ReadU32(CharacterAddr) == 0
            && m.ReadU8(Progress.CastleFlagsAddr + PastIntroFlag) == 1
            && ApClient.HasSeed && SaveLink.Check(m) == SaveLink.Status.ThisSeed;
    }

    // The file in play as it is on the memory card (what the file select would load), or null and why not.
    static byte[]? ReadSave(IMemory m, out string why)
    {
        int port = (int)m.ReadU32(CardPortAddr), slot = (int)m.ReadU32(CardSlotAddr);
        if (port is not (0 or 1) || slot < 0 || slot >= FilesPerCard) { why = "this game hasn't been saved yet"; return null; }

        var card = port == 0 ? RecompOne.Runtime.Runtime.CardA : RecompOne.Runtime.Runtime.CardB;
        if (card == null || !card.Enabled) { why = "the memory card is off"; return null; }
        var name = new char[FileNameLength];
        for (uint i = 0; i < FileNameLength; i++) name[i] = (char)m.ReadU8(FileNameAddr + i);
        int first = card.Find($"{new string(name)}{slot:00}");
        if (first == 0) { why = "its file isn't on the memory card"; return null; }

        int[] blocks = card.Chain(first);
        var save = new byte[BlockSize];
        for (int i = 0; i < BlockSize; i++) save[i] = card.ReadByte(blocks, i);

        if (BitConverter.ToInt32(save, SizeOffset) != SaveDataSize) { why = "the file isn't a save"; return null; }
        if (BitConverter.ToInt32(save, CharacterOffset) != 0 || save[CastleFlagsOffset + PastIntroFlag] != 1) { why = "the file isn't Alucard's game"; return null; }
        // Not linked yet (saved before this seed was connected) is this game too: it is linked again once loaded.
        uint seed = BitConverter.ToUInt32(save, CastleFlagsOffset + SeedFlag);
        if (seed != 0 && seed != SaveLink.StoredHash(m)) { why = "the file is from another seed"; return null; }
        why = "";
        return save;
    }
}
