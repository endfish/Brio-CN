using Brio.Game.Actor;
using Brio.Resources;
using Brio.Services;
using Brio.UI.Controls.Stateless;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using System;
using System.Collections.Generic;
using System.Linq;
using static Brio.Game.Actor.ActionTimelineService;

namespace Brio.UI.Controls.Selectors;

public partial class ActionTimelineSelector
{
    private NpcUse _npcUse;
    private ushort _npcRace;
    private bool _npcWithProps;
    private bool _npcInScenes;

    private bool IsNpcRow(ActionTimelineSelectorEntry item)
        => _libraryCategory == ActionLibraryCategory.NpcActions
            && item.TimelineType == ActionTimelineSelectorEntry.OriginalType.Raw
            && item.Metadata.Npc != null;

    // The generic selector keeps its last selection visible even when it fails the new filter.
    protected override bool IsItemSelected(ActionTimelineSelectorEntry item)
        => _libraryCategory is not (ActionLibraryCategory.NpcActions or ActionLibraryCategory.Skills
            or ActionLibraryCategory.NonPlayerSkills or ActionLibraryCategory.PlayerSkills)
            && base.IsItemSelected(item);

    // Keep the base idle when choosing a non-base timeline from the unified NPC list.
    public bool NeedsBlendSlot(ActionTimelineSelectorEntry item)
        => IsNpcRow(item) && item.Slot != ActionTimelineSlots.Base;

    private void DrawNpcFilters(float width)
    {
        var changed = false;
        var stack = width < 258 * ImGuiHelpers.GlobalScale;
        var comboWidth = stack ? width : MathF.Floor((width - ImGui.GetStyle().ItemSpacing.X) / 2);
        ImGui.SetNextItemWidth(comboWidth);
        if(ImGui.BeginCombo("###npc_use", NpcActionInfo.Label(_npcUse)))
        {
            foreach(var use in NpcActionInfo.Filters)
            {
                var selected = _npcUse == use;
                if(ImGui.Selectable(NpcActionInfo.Label(use), selected))
                {
                    _npcUse = use;
                    changed = true;
                }
                if(selected)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        if(ImGui.IsItemHovered())
            ImGui.SetTooltip(Localize.Text("Names and props are inferred from resource names. Search by action, prop, quest or note."));

        if(!stack)
            ImGui.SameLine();
        changed |= DrawRaceFilter(comboWidth, ref _npcRace);
        if(changed)
            UpdateList();
    }

    private static bool DrawRaceFilter(float width, ref ushort race)
    {
        var changed = false;
        ImGui.SetNextItemWidth(width);
        if(ImGui.BeginCombo("###human_race_filter", GetHumanRaceFilterLabel(race)))
        {
            foreach(var modelId in HumanRaceFilterModelIds)
            {
                var selected = modelId == race;
                if(ImGui.Selectable(GetHumanRaceFilterLabel(modelId), selected))
                {
                    race = modelId;
                    changed = true;
                }
                if(selected)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        return changed;
    }

    private static int CompareNpcRows(ActionTimelineSelectorEntry a, ActionTimelineSelectorEntry b)
    {
        var left = a.Metadata.Npc?.PrimaryUse ?? NpcUse.Unknown;
        var right = b.Metadata.Npc?.PrimaryUse ?? NpcUse.Unknown;
        var order = ((int)left).CompareTo((int)right);
        return order != 0 ? order : a.TimelineId.CompareTo(b.TimelineId);
    }

    private void DrawNpcRow(ActionTimelineSelectorEntry item, ActionTimelineAnnotation annotation)
    {
        var npc = item.Metadata.Npc!;
        var preference = Preference(item.Metadata);
        var hands = ActionPropPreference.Resolve(item.Metadata, preference);
        var iconStart = ImGui.GetCursorScreenPos();
        ImBrio.BorderedGameIcon("icon", item.Icon, "Images.ActionTimeline.png", flags: ImGuiButtonFlags.None, size: IconSize * 0.92f);
        if(hands != null)
        {
            var color = preference is { Custom: not null, Selected: null } ? ImGuiCol.PlotHistogram : ImGuiCol.CheckMark;
            var center = iconStart + IconSize * 0.75f;
            ImGui.GetWindowDrawList().AddCircleFilled(center, ImGui.GetTextLineHeight() * 0.22f, ImGui.GetColorU32(color));
        }
        ImGui.SameLine();
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X - 1);
        var title = npc.Uses == NpcUse.Unknown && !string.IsNullOrWhiteSpace(annotation.PrimaryNote)
            ? Localize.Format("Note: {0}", annotation.PrimaryNote)
            : npc.Name(item.Metadata);
        var use = NpcActionInfo.Label(_npcUse == NpcUse.All ? npc.PrimaryUse : _npcUse);
        var slot = NeedsBlendSlot(item) || _showBlendable ? Localize.Text("Blend slot") : Localize.Text("Base Animation");
        var details = $"{use} · {slot}";
        if(hands is { } pair)
            details = $"{PropDescription(pair)} · {details}";
        else if(npc.PropLabel is { } prop)
            details += $" · {prop}";
        if(npc.Scenes.Length > 0)
            details += $" · {Localize.Text("Cutscene link")}";
        var description = $"{FitNpcLine($"{item.TimelineId}  {title}", width)}\n" +
            $"{FitNpcLine(details, width)}\n{FitNpcLine(NpcContextLabel(item.Metadata), width)}";
        ImGui.TextUnformatted(description);
    }

    private string NpcContextLabel(ActionTimelineMetadata metadata)
    {
        if(!metadata.HasExactContexts)
            return string.Empty;

        string context;
        if(_npcRace != 0)
            context = GetHumanRaceFilterLabel(_npcRace);
        else if(metadata.HasHumanContexts)
        {
            var bodies = metadata.Contexts.Where(c => c.ModelKind == ActionTimelineModelKind.Human)
                .Select(c => NormalizeHumanModelId(c.ModelId)).Distinct().ToArray();
            context = bodies.Length switch
            {
                1 => GetHumanRaceSexLabel(bodies[0]),
                <= 4 => string.Join(" / ", bodies.Select(GetHumanRaceSexShortLabel)),
                _ when !metadata.IsHumanRaceRestricted => Localize.Text("All playable races"),
                _ => Localize.Format("{0} body types", bodies.Length),
            };
        }
        else
        {
            context = metadata.HasDemihumanContexts
                ? metadata.HasMonsterContexts ? Localize.Text("Monster & Demihuman") : Localize.Text("Demihuman")
                : Localize.Text("Monster");
        }

        return metadata.RequiresNpcModel ? $"{Localize.Text("Dedicated model")} · {context}" : context;
    }

    private static string FitNpcLine(string value, float width)
    {
        value = value.ReplaceLineEndings(" ");
        if(ImGui.CalcTextSize(value).X <= width)
            return value;

        var low = 0;
        var high = value.Length;
        var max = width - ImGui.CalcTextSize("…").X;
        while(low < high)
        {
            var mid = (low + high + 1) / 2;
            if(ImGui.CalcTextSize(value[..mid]).X <= max)
                low = mid;
            else
                high = mid - 1;
        }
        if(low > 0 && char.IsHighSurrogate(value[low - 1]))
            low--;
        return value[..low] + "…";
    }

    private static void AddNpcModels(ActionTimelineMetadata metadata, List<string> lines)
    {
        lines.Add(Localize.Text("Dedicated model"));
        foreach(var model in GameDataProvider.Instance.ActionTimelineMetadata.GetNpcModels(metadata).Take(3))
        {
            lines.Add($"  {Localize.Text("Model")} {model.ModelId} · {model.Context}");
            foreach(var (name, ids) in model.Events)
            {
                if(name.Length == 0 && model.Events.Length > 1)
                    continue;
                lines.Add($"    {Localize.Text("Event NPC")} {name}  {string.Join(" / ", ids)}");
            }
            if(model.Battles.Length > 0)
                lines.Add($"    {Localize.Text("Battle NPC")}  {string.Join(" / ", model.Battles)}");
        }
    }

    private void AddNpcDetails(ActionTimelineSelectorEntry item, List<string> lines)
    {
        var npc = item.Metadata.Npc!;
        lines[0] = Localize.Format("Resource hint: {0}", npc.Name(item.Metadata));
        lines.Add(Localize.Format("Purposes: {0}", string.Join(" / ", npc.Labels())));
        if(item.Metadata.RequiresNpcModel)
            AddNpcModels(item.Metadata, lines);
        var preference = Preference(item.Metadata);
        if(ActionPropPreference.Resolve(item.Metadata, preference) is { } pair)
        {
            var label = preference is { Custom: not null, Selected: null } ? Localize.Text("Saved pair") : Localize.Text("Hand props");
            lines.Add($"{label} · {PropDescription(pair, true)}");
        }
        else if(npc.PropLabel is { } prop)
            lines.Add(Localize.Format("Possible prop or setting: {0} (not added automatically)", prop));
        if(NeedsBlendSlot(item) && !_showBlendable)
            lines.Add(Localize.Text("This action uses the blend slot and keeps the current base animation."));
        if(npc.Scenes.Length == 0)
            return;

        lines.Add(Localize.Format("Cutscene references: {0}", npc.Scenes.Length));
        if(npc.Quests.Length > 0)
        {
            lines.AddRange(npc.Quests.Take(3).Select(title => $"  {title}"));
            if(npc.Quests.Length > 3)
                lines.Add(Localize.Format("  ... and {0} more", npc.Quests.Length - 3));
        }
        else
            lines.Add($"  {string.Join(", ", npc.Scenes.Take(5))}");
    }
}
