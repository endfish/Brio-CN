using Brio.Game.Actor.Appearance;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;
using System;
using System.Runtime.InteropServices;

namespace Brio.IPC;

// A temporary design for ApplyState. Never round-trip a saved design, links, parameters,
// materials, weapons, or visibility flags when editing a single slot.
internal static class GlamourerAppearance
{
    // Index into the game's 26-byte customization array, plus the bit mask used by Glamourer.
    private static readonly (string Name, int Index, byte Mask)[] Fields =
    [
        ("Race", 0, 255), ("Gender", 1, 255), ("BodyType", 2, 255), ("Height", 3, 255),
        ("Clan", 4, 255), ("Face", 5, 255), ("Hairstyle", 6, 255), ("Highlights", 7, 128),
        ("SkinColor", 8, 255), ("EyeColorRight", 9, 255), ("HairColor", 10, 255), ("HighlightsColor", 11, 255),
        ("FacialFeature1", 12, 1), ("FacialFeature2", 12, 2), ("FacialFeature3", 12, 4),
        ("FacialFeature4", 12, 8), ("FacialFeature5", 12, 16), ("FacialFeature6", 12, 32),
        ("FacialFeature7", 12, 64), ("LegacyTattoo", 12, 128), ("TattooColor", 13, 255),
        ("Eyebrows", 14, 255), ("EyeColorLeft", 15, 255), ("EyeShape", 16, 127), ("SmallIris", 16, 128),
        ("Nose", 17, 255), ("Jaw", 18, 255), ("Mouth", 19, 127), ("Lipstick", 19, 128),
        ("LipColor", 20, 255), ("MuscleMass", 21, 255), ("TailShape", 22, 255), ("BustSize", 23, 255),
        ("FacePaint", 24, 127), ("FacePaintReversed", 24, 128), ("FacePaintColor", 25, 255),
    ];

    private static readonly string[] Slots =
        ["Head", "Body", "Hands", "Legs", "Feet", "Ears", "Neck", "Wrists", "RFinger", "LFinger"];

    internal static bool Supported(ActorAppearance appearance)
        => appearance.ModelCharaId == 0 && (byte)appearance.Customize.BodyType == 1
            && (byte)appearance.Customize.Race is >= 1 and <= 8 && (byte)appearance.Customize.Gender <= 1;

    internal static JObject Build(ActorAppearance before, ActorAppearance after, AppearanceImportOptions options,
        bool replace, out ApplyFlag flags)
    {
        flags = ApplyFlag.Once;
        var customize = new JObject();
        var equipment = new JObject();
        var source = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref before.Customize, 1));
        var target = options.HasFlag(AppearanceImportOptions.Customize)
            ? MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref after.Customize, 1)) : source;

        // A clan/sex change can reset otherwise unchanged values when Glamourer switches customization sets.
        var changeSet = source[4] != target[4] || source[1] != target[1] || source[0] != target[0];
        foreach(var (name, index, mask) in Fields)
        {
            var value = target[index] & mask;
            bool apply = options.HasFlag(AppearanceImportOptions.Customize)
                && (replace || changeSet || (source[index] & mask) != value);
            customize[name] = new JObject { ["Value"] = value, ["Apply"] = apply };
            if(apply)
                flags |= ApplyFlag.Customization;
        }

        if(options.HasFlag(AppearanceImportOptions.Equipment))
        {
            var old = MemoryMarshal.Cast<ActorEquipment, EquipmentModelId>(MemoryMarshal.CreateReadOnlySpan(ref before.Equipment, 1));
            var next = MemoryMarshal.Cast<ActorEquipment, EquipmentModelId>(MemoryMarshal.CreateReadOnlySpan(ref after.Equipment, 1));
            for(int i = 0; i < Slots.Length; ++i)
            {
                var item = next[i];
                bool model = replace || item.Id != old[i].Id || item.Variant != old[i].Variant;
                bool dye = model || item.Stain0 != old[i].Stain0 || item.Stain1 != old[i].Stain1;
                if(!dye)
                    continue;

                // Both rings use the same armor type, but distinct application slots.
                ulong type = (ulong)Math.Min(i + 1, 9);
                ulong id = item.Id | ((ulong)item.Variant << 32) | (type << 40) | (1UL << 48);
                equipment[Slots[i]] = new JObject
                {
                    ["ItemId"] = id, ["Apply"] = model, ["ApplyStain"] = true,
                    ["Stain"] = item.Stain0, ["Stain2"] = item.Stain1,
                };
                flags |= ApplyFlag.Equipment;
            }
        }

        return new JObject { ["FileVersion"] = 1, ["Customize"] = customize, ["Equipment"] = equipment };
    }
}
