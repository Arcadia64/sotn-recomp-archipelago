#nullable enable
using System;
using System.Collections.Generic;

namespace SotnArchipelago;

// The seed's option tweaks (skip the prologue, map colour, fast warp, open back doors...): bytes that are the
// same in every seed with that option value, so the AP world doesn't send them. OptionPatches.g.cs holds them,
// generated from the world's own patch code (tools/gen_option_patches.py).
static partial class OptionPatches
{
    public sealed record Patch(string Name, (string Option, int Value)[][] When, (string File, int Offset, string Hex)[] Writes);

    // The tweaks a seed with these option values gets.
    public static IEnumerable<Patch> For(Func<string, int> option)
    {
        foreach (var patch in All)
            foreach (var set in patch.When)
                if (Array.TrueForAll(set, c => option(c.Option) == c.Value))
                {
                    yield return patch;
                    break;
                }
    }
}
