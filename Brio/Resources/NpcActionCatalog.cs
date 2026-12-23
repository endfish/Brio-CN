using DataPathResolver = Brio.Core.DataPathResolver;
using Brio.Game.Actor;
using Brio.Game.Actor.Appearance;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Brio.Resources;

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<NpcUse>))]
public enum NpcUse
{
    All = 0,
    Stand = 1 << 0,
    Rest = 1 << 1,
    Social = 1 << 2,
    Dining = 1 << 3,
    Life = 1 << 4,
    Work = 1 << 5,
    Expression = 1 << 6,
    Perform = 1 << 7,
    Pair = 1 << 8,
    Motion = 1 << 9,
    Training = 1 << 10,
    Injury = 1 << 11,
    Story = 1 << 12,
    Unknown = 1 << 13,
}

public sealed class NpcActionInfo
{
    internal static readonly NpcUse[] Filters = Enum.GetValues<NpcUse>();

    public NpcUse Uses { get; init; } = NpcUse.Unknown;
    public string? Prop { get; init; }
    internal ActionProps[] HandProps { get; set; } = [];
    public uint[] Scenes { get; init; } = [];
    public string[] Quests { get; private set; } = [];

    // Prefer the activity over its posture, e.g. drinking tea while seated.
    public NpcUse PrimaryUse
    {
        get
        {
            const NpcUse posture = NpcUse.Stand | NpcUse.Rest;
            var activity = Uses & ~posture;
            var choices = (int)(activity == 0 ? Uses : activity);
            return (NpcUse)(choices & -choices);
        }
    }

    internal void LinkQuests(ILookup<uint, string> names)
        => Quests = Scenes.SelectMany(id => names[id]).Distinct().ToArray();

    public string? PropLabel => Prop is null ? null : Localize.Get($"npcProps.{Prop}", Prop);

    public static string Label(NpcUse use) => use switch
    {
        NpcUse.All => Localize.Text("All purposes"),
        NpcUse.Stand => Localize.Text("Standing & idle"),
        NpcUse.Rest => Localize.Text("Sitting & resting"),
        NpcUse.Social => Localize.Text("Conversation & gestures"),
        NpcUse.Dining => Localize.Text("Food & drink"),
        NpcUse.Life => Localize.Text("Daily activities"),
        NpcUse.Work => Localize.Text("Jobs & crafts"),
        NpcUse.Expression => Localize.Text("Emotional reactions"),
        NpcUse.Perform => Localize.Text("Dance & recreation"),
        NpcUse.Pair => Localize.Text("Group interactions"),
        NpcUse.Motion => Localize.Text("Moving & transitions"),
        NpcUse.Training => Localize.Text("Combat & training"),
        NpcUse.Injury => Localize.Text("Injury & danger"),
        NpcUse.Story => Localize.Text("Story sequences"),
        _ => Localize.Text("Other"),
    };

    public IEnumerable<string> Labels()
    {
        foreach(var use in Filters)
            if(use != NpcUse.All && (Uses & use) != 0)
                yield return Label(use);
    }

    public string Name(ActionTimelineMetadata metadata)
    {
        var name = Localize.GetNullable($"npcActions.{metadata.Key}");
        if(name != null)
            return name;

        if(Uses == NpcUse.Unknown)
            return metadata.Key;

        var leaf = metadata.Key[(metadata.Key.LastIndexOf('/') + 1)..];
        return leaf.Replace("event_base_", "").Replace("event_", "").Replace('_', ' ');
    }

    public bool Matches(ActionTimelineMetadata metadata, string search)
    {
        if(Name(metadata).Contains(search, StringComparison.OrdinalIgnoreCase)
            || PropLabel?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)
            return true;

        foreach(var quest in Quests)
            if(quest.Contains(search, StringComparison.OrdinalIgnoreCase))
                return true;

        return Labels().Any(label => label.Contains(search, StringComparison.OrdinalIgnoreCase));
    }
}

// Entries point to appearances that use the same animation data. A shared model
// can represent multiple characters, so keep the NPC names and IDs together.
internal sealed record NpcActionModel(uint ModelId, ActionTimelineContext Context,
    (string Name, uint[] Ids)[] Events, uint[] Battles)
{
    internal static ILookup<ActionTimelineContext, NpcActionModel> Index(GameDataProvider game,
        IEnumerable<ActionTimelineMetadata> actions)
    {
        var contexts = actions.Where(action => action.RequiresNpcModel)
            .SelectMany(action => action.Contexts).ToHashSet();
        var models = new HashSet<(uint Id, ActionTimelineContext Context)>();
        var fixedModels = new Dictionary<uint, ActionTimelineContext>();
        var sharedVariants = new Dictionary<uint, ushort>();
        foreach(var model in game.GetExcelSheet<ModelChara>())
        {
            if(model.Model == 0 && model.Type == 1)
                sharedVariants.Add(model.RowId, model.AnimationVariant);
            if(model.Model == 0 || model.Type is < 1 or > 3)
                continue;
            var kind = model.Type switch
            {
                1 => ActionTimelineModelKind.Human,
                2 => ActionTimelineModelKind.Demihuman,
                _ => ActionTimelineModelKind.Monster,
            };
            var context = new ActionTimelineContext(kind, model.Model, model.AnimationVariant);
            if(contexts.Contains(context))
            {
                fixedModels.Add(model.RowId, context);
                models.Add((model.RowId, context));
            }
        }

        // ModelChara.Model == 0 uses the NPC's customization. A single row can
        // cover multiple races, so matching only its variant gives false positives.
        ActionTimelineContext? Resolve(uint id, uint tribe, byte gender, byte body)
        {
            if(fixedModels.TryGetValue(id, out var fixedContext))
                return fixedContext;
            if(!sharedVariants.TryGetValue(id, out var variant) || gender > 1
                || (BodyTypes)body is not (BodyTypes.Normal or BodyTypes.Young)
                || DataPathResolver.ToDataPath((Tribes)tribe, (Genders)gender, body == (byte)BodyTypes.Young) is not short path)
                return null;

            var context = new ActionTimelineContext(ActionTimelineModelKind.Human, (ushort)path, variant);
            if(!contexts.Contains(context))
                return null;
            models.Add((id, context));
            return context;
        }

        var residents = game.GetExcelSheet<ENpcResident>();
        var events = new List<(uint Model, ActionTimelineContext Context, string Name, uint Id)>();
        foreach(var npc in game.GetExcelSheet<ENpcBase>())
        {
            var id = npc.ModelChara.RowId;
            if(Resolve(id, npc.Tribe.RowId, npc.Gender, npc.BodyType) is not { } context)
                continue;
            var name = residents.TryGetRow(npc.RowId, out var row) ? row.Singular.ToString().Trim() : string.Empty;
            events.Add((id, context, name, npc.RowId));
        }

        var battles = new List<(uint Model, ActionTimelineContext Context, uint Id)>();
        foreach(var npc in game.GetExcelSheet<BNpcBase>())
        {
            var id = npc.ModelChara.RowId;
            if(id == 0)
                continue; // Excluded by the battle NPC selector.
            if(fixedModels.TryGetValue(id, out var fixedContext))
                battles.Add((id, fixedContext, npc.RowId));
            else if(sharedVariants.ContainsKey(id) && npc.BNpcCustomize.ValueNullable is { } c
                && Resolve(id, c.Tribe.RowId, c.Gender, c.BodyType) is { } context)
                battles.Add((id, context, npc.RowId));
        }

        var byEvent = events.ToLookup(n => (n.Model, n.Context));
        var byBattle = battles.ToLookup(n => (n.Model, n.Context), n => n.Id);
        return models.OrderBy(m => m.Id).Select(model => new NpcActionModel(model.Id, model.Context,
            byEvent[model].GroupBy(n => n.Name)
                .OrderBy(g => g.Key.Length == 0).ThenByDescending(g => g.Count())
                .Take(3).Select(g => (g.Key, g.Take(3).Select(n => n.Id).ToArray())).ToArray(),
            byBattle[model].Take(3).ToArray()))
            .ToLookup(model => model.Context);
    }
}

// Curated purposes describe resource keys. Neither these nor scene references override user notes.
// Scenes contains Cutscene row IDs where both a human PAP path and its clip name occur in the CUTB.
// Keep the expensive SqPack scan out of the plugin; resolve only localized journal titles at load.
internal sealed class NpcActionCatalog
{
    private const ActionTimelineCategory Skills = ActionTimelineCategory.PlayerAction | ActionTimelineCategory.NonPlayerAction;
    private const ActionTimelineCategory Sources = ActionTimelineCategory.AmbientNpc | ActionTimelineCategory.Cutscene | ActionTimelineCategory.HumanSpecial;
    private readonly Dictionary<string, NpcActionInfo> _entries;
    private static readonly NpcActionInfo Unknown = new();

    public NpcActionCatalog(GameDataProvider game, ResourceProvider resources)
    {
        using var stream = resources.GetRawResourceStream("Data.NpcActionCatalog.json");
        _entries = JsonSerializer.Deserialize<Dictionary<string, NpcActionInfo>>(stream)!;
        var hands = resources.GetResourceDocument<Dictionary<string, string[]>>("Data.NpcActionProps.json");
        foreach(var (key, pairs) in hands)
            if(_entries.TryGetValue(key, out var action))
                action.HandProps = Array.ConvertAll(pairs, ActionProps.Parse);

        var titles = new List<(uint Id, string Title)>();
        foreach(var journal in game.GetExcelSheet<CompleteJournal>())
        {
            var title = journal.Name.ToString();
            if(string.IsNullOrWhiteSpace(title))
                continue;

            foreach(var cut in journal.Cutscene)
                if(cut.RowId != 0)
                    titles.Add((cut.RowId, title));
        }

        var byScene = titles.ToLookup(pair => pair.Id, pair => pair.Title);
        foreach(var entry in _entries.Values)
            if(entry.Scenes.Length > 0)
                entry.LinkQuests(byScene);
    }

    public NpcActionInfo? Find(string key, ActionTimelineCategory categories)
    {
        if((categories & Skills) != 0)
            return null;

        if(_entries.TryGetValue(key, out var result))
            return result;

        return (categories & Sources) != 0 ? Unknown : null;
    }
}
