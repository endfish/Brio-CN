using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Lumina;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using static Lumina.Data.Parsing.Layer.LayerCommon;

namespace Brio.Resources;

internal sealed partial record MapNpcIndex(uint Id, string Name, bool City, uint[] Residents)
{
    private static readonly uint[] Cities =
        [1186, 1185, 963, 962, 820, 819, 628, 635, 759, 418, 419, 478, 128, 129, 130, 131, 132, 133, 156];

    private readonly record struct Role(string Name, uint Race, byte Gender);

    internal static MapNpcIndex[] Build(GameData game)
    {
        var names = game.GetExcelSheet<ENpcResident>()!;
        var bases = game.GetExcelSheet<ENpcBase>()!;
        var continuing = ContinuingRoles(game);
        var scripted = new Dictionary<Role, HashSet<uint>>();
        var results = new List<MapNpcIndex>();
        var layouts = game.GetExcelSheet<TerritoryType>()!
            .Where(z => z.RowId != 0 && z.PlaceName.ValueNullable?.Name.ByteLength > 0)
            .GroupBy(z => Layout(z.Bg.ToString().Trim('/')));

        Role Identity(ENpcBase npc)
            => new(names.GetRowOrDefault(npc.RowId)?.Singular.ToString().Trim() ?? "", npc.Race.RowId, npc.Gender);

        foreach(var layout in layouts)
        {
            if(layout.Key.Length == 0)
                continue;

            // Only a placement can establish residency. Level also includes quest coordinates
            // from other phases and instances sharing this background.
            var area = layout.OrderBy(z => z.TerritoryIntendedUse.RowId).ThenBy(z => z.RowId).First();
            var residents = new HashSet<uint>();
            foreach(var file in new[] { "planmap", "planevent", "planlive", "planstate", "planner" })
            {
                var path = $"bg/{layout.Key}/{file}.lgb";
                ReadLayout(game, path, file == "planner", (id, ordinary) =>
                {
                    if(id == 0 || !bases.TryGetRow(id, out var npc))
                        return;

                    var role = Identity(npc);
                    if(!role.Name.Any(char.IsLetter))
                        return;

                    if(!ordinary)
                    {
                        // A single quest interaction does not disqualify a local shopkeeper.
                        if(!scripted.TryGetValue(role, out var areas))
                            scripted[role] = areas = [];
                        areas.Add(area.RowId);
                        return;
                    }

                    if(continuing.TryGetValue(id, out var stays) ? !stays : npc.Invisibility != 0)
                        return;

                    // Story interiors like the Waking Sands reuse numbered ENPC layers
                    // for each phase of the cast. Only retain actual service counters there.
                    if(area.TerritoryIntendedUse.RowId == 15 && !IsService(npc))
                        return;
                    if(npc.ENpcData.Any(x => x.RowId != 0)
                        && npc.ENpcData.All(x => x.RowId == 0 || Handler(x.RowId) == EventHandlerContent.Quest))
                        return;
                    residents.Add(id);
                });
            }
            if(residents.Count > 0)
                results.Add(new(area.RowId, area.PlaceName.Value.Name.ToString(), Cities.Contains(area.RowId), [.. residents.Order()]));
        }

        bool Keep(uint id)
        {
            var npc = bases.GetRow(id);
            // Look for recurring cast across distinct scripted areas, not repeated
            // coordinates, common merchant titles, or a single side quest.
            return !scripted.TryGetValue(Identity(npc), out var areas) || areas.Count < 2 || IsService(npc);
        }

        return results.Select(m => m with { Residents = m.Residents.Where(Keep).ToArray() })
            .Where(m => m.Residents.Length != 0)
            .OrderBy(m => m.City ? Array.IndexOf(Cities, m.Id) : int.MaxValue)
            .ThenBy(m => m.Name).ThenBy(m => m.Id).ToArray();
    }

    private static Dictionary<uint, bool> ContinuingRoles(GameData game)
    {
        var roles = new Dictionary<uint, bool>();
        foreach(var story in game.GetExcelSheet<Story>()!)
        {
            foreach(var listener in story.StoryListener)
            {
                var id = listener.Listener.RowId;
                if(id == 0)
                    continue;
                // A vendor can disappear during a quest and come back permanently.
                roles[id] = listener.SequenceEnd == ushort.MaxValue || roles.GetValueOrDefault(id);
            }
        }
        return roles;
    }

    private static EventHandlerContent Handler(uint id) => (EventHandlerContent)(id >> 16);

    // Delivery moogles use a shared CustomTalk service instead of a shop handler.
    private const uint DeliveryMoogleTalk = 0xB0002;

    private static bool IsService(ENpcBase npc) => npc.ENpcData.Any(x => x.RowId == DeliveryMoogleTalk || Handler(x.RowId) is
        EventHandlerContent.Shop or EventHandlerContent.SpecialShop or EventHandlerContent.GrandCompanyShop
        or EventHandlerContent.FreeCompanyCreditShop or EventHandlerContent.LotteryExchangeShop
        or EventHandlerContent.DisposalShop or EventHandlerContent.InclusionShop or EventHandlerContent.CollectablesShop
        or EventHandlerContent.ChocoboTaxiStand or EventHandlerContent.Warp or EventHandlerContent.GuildLeveAssignment);

    private static string Layout(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash > 0 ? path[..slash] : string.Empty;
    }

    // Older zones use QST_ENPC for ordinary residents. Match whole layer names to
    // exclude quest-specific suffixes, tests, opening scenes and seasonal variations.
    [GeneratedRegex(
        @"^(?:(?:PUB|QST|DKB)_ENPC(?:_?\d+)?(?:_[AB])?(?:_HANDLER(?:_\d+)?)?" +
        @"|QST_ENP_\d+|QST_PUB_ONLY_ENPC|QST_OP_AND_PUB_ENPC_\d+|QST_PUB_ENPC" +
        @"|PUB_ENPC_(?:LIVE_SHOP|TAXI|MOBHUNT_HINT|XBM|\d+_(?:CENTRAL|GENERAL)_\d+)" +
        @"|ENPC_\d+_HANDLER|VER(?:MJI|\d+)_SYS_ENPC|LIVE_ENPC\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResidentLayer();

    private static void ReadLayout(GameData game, string path, bool planner, Action<uint, bool> visit)
    {
        try
        {
            if(!game.FileExists(path))
                return;

            // Several ARR zones include a legacy placeholder named planner.lgb. Check
            // the layer group chunk before asking Lumina to interpret its lengths.
            if(planner && (game.GetFile(path)?.Data is not { Length: >= 16 } data
                || !data.AsSpan(12, 4).SequenceEqual("LGP1"u8)))
                return;

            if(game.GetFile<LgbFile>(path) is not { } file)
                return;
            foreach(var layer in file.Layers)
            {
                if(layer.FestivalID != 0 || layer.FestivalPhaseID != 0 || layer.IsTemporary != 0)
                    continue;

                var name = layer.Name.ToString();
                if(name.Contains("TEST", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("DEBUG", StringComparison.OrdinalIgnoreCase))
                    continue;
                var ordinary = ResidentLayer().IsMatch(name);
                if(!ordinary && !name.StartsWith("QST_", StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith("QB_", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach(var instance in layer.InstanceObjects)
                    if(instance.Object is ENPCInstanceObject npc)
                        visit(npc.ParentData.ParentData.BaseId, ordinary);
            }
        }
        catch(Exception ex)
        {
            Brio.Log.Debug(ex, $"Could not read event NPCs from {path}");
        }
    }
}
