using Brio.Capabilities.Actor;
using Brio.Config;
using Brio.Game.Actor;
using Brio.Game.Actor.Appearance;
using Brio.Resources;
using Brio.Resources.Extra;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using System;
using System.Collections.Generic;

namespace Brio.UI.Controls.Selectors;

public partial class ActionTimelineSelector
{
    private bool _npcWithHandProps;

    private static ActionPropPreference? Preference(ActionTimelineMetadata action)
        => ConfigurationService.Instance?.Configuration.Timeline.NpcProps.GetValueOrDefault(action.PropKey);

    private static bool HasHandProps(ActionTimelineMetadata action)
        => action.Npc?.HandProps.Length > 0 || Preference(action)?.Custom != null;

    private static ModelDatabase.ModelInfo? PropModel(WeaponModelId model)
        => GameDataProvider.Instance.ModelDatabase?.GetModelById(model, ActorEquipSlot.Prop)
            ?? GameDataProvider.Instance.ModelDatabase?.GetModelById(model, ActorEquipSlot.Weapons);

    private static string PropNumber(WeaponModelId model) => $"{model.Id}/{model.Type}/{model.Variant}";

    private static bool MatchesHandProps(ActionTimelineMetadata action, string search)
    {
        bool Matches(ulong value)
        {
            if(value == 0)
                return false;
            var id = new WeaponModelId { Value = value };
            var model = PropModel(id);
            return model?.Prop?.Matches(search) ?? (PropNumber(id).Contains(search)
                || model?.Name.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
        }

        if(Preference(action)?.Custom is { } custom && (Matches(custom.MainHand) || Matches(custom.OffHand)))
            return true;
        foreach(var pair in action.Npc!.HandProps)
            if(Matches(pair.MainHand) || Matches(pair.OffHand))
                return true;
        return false;
    }

    private static string PropDescription(ActionProps props, bool detailed = false)
    {
        string Hand(ulong value, bool hidden, string slot)
        {
            var id = new WeaponModelId { Value = value };
            var model = PropModel(id);
            var name = model?.Prop?.LocalName ?? model?.Name ?? PropNumber(id);
            if(detailed && model != null)
                name = $"{model.Name}  {PropNumber(id)}";
            if(hidden)
                name += $" ({Localize.Text("Hidden prop")})";
            return detailed || props.MainHand == 0 || props.OffHand == 0 ? $"{slot} {name}" : name;
        }

        if(props.MainHand == 0 && props.OffHand == 0)
            return Localize.Text("Empty hands");
        if(props.MainHand == 0)
            return Hand(props.OffHand, props.OffHidden, Localize.Text("Off Hand"));
        if(props.OffHand == 0)
            return Hand(props.MainHand, props.MainHidden, Localize.Text("Main Hand"));
        return Hand(props.MainHand, props.MainHidden, Localize.Text("Main Hand")) + (detailed ? "\n" : " + ")
            + Hand(props.OffHand, props.OffHidden, Localize.Text("Off Hand"));
    }

    internal static bool DrawRememberProps(ActionTimelineCapability? actor, bool inGear = false, float width = 0)
    {
        var action = actor?.PropSession?.Action;
        var current = actor?.CurrentProps;
        var saved = action != null && current != null && Preference(action) is { Selected: null } pref && pref.Custom == current;
        var label = inGear && action != null
            ? saved ? Localize.Format("Saved pair for {0}", action.TimelineId) : Localize.Format("Remember pair for {0}", action.TimelineId)
            : saved ? Localize.Text("Pair saved") : Localize.Text("Remember pair");
        using var disabled = ImRaii.Disabled(current == null || saved);
        var clicked = ImGui.Button($"{label}###remember_props", new(width, 0));
        if(clicked)
            actor!.RememberProps();
        if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(action != null && current.HasValue
                ? Localize.Format("Remember both hands for action {0}, including dyes and visibility.", action.TimelineId)
                    + "\n" + PropDescription(current.Value, true)
                : Localize.Text("Play an NPC action, then equip props in Gear and remember the pair here."));
        return clicked;
    }

    private void DrawNpcPropControls(float width)
    {
        var config = ConfigurationService.Instance;
        var actor = _playbackCapability;
        var enabled = config.Configuration.Timeline.AutoEquipNpcProps;
        var style = ImGui.GetStyle();
        var auto = Localize.Text("Auto props");
        var restore = Localize.Text("Restore props");
        var remember = Localize.Text("Remember pair");
        var buttonWidth = ImGui.CalcTextSize(remember).X + ImGui.CalcTextSize(restore).X
            + 4 * style.FramePadding.X + style.ItemSpacing.X;
        var checkWidth = ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + ImGui.CalcTextSize(auto).X;

        if(ImGui.Checkbox($"{auto}###auto_props", ref enabled))
        {
            config.Configuration.Timeline.AutoEquipNpcProps = enabled;
            config.Save();
            actor?.SetAutoProps(enabled);
        }
        if(ImGui.IsItemHovered())
            ImGui.SetTooltip(Localize.Text("Equip the preferred pair during NPC playback. Restore untouched hands on stop or action change."));
        var inline = checkWidth + style.ItemSpacing.X + buttonWidth <= width;
        var extra = MathF.Floor((width - buttonWidth - (inline ? checkWidth + style.ItemSpacing.X : 0)) / 2);
        var pad = 2 * style.FramePadding.X + Math.Max(0, extra);
        if(inline)
            ImGui.SameLine();
        if(DrawRememberProps(actor, width: ImGui.CalcTextSize(remember).X + pad))
            UpdateList();
        if(buttonWidth <= width)
            ImGui.SameLine();
        using(ImRaii.Disabled(actor?.PropSession?.Applied == null))
        {
            if(ImGui.Button($"{restore}###restore_props", new(ImGui.CalcTextSize(restore).X + pad, 0)))
                actor!.RestoreProps();
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(Localize.Text("Restore the hands used before playback without deleting the saved pair."));
        }

        if(actor?.PropSession is { } session && actor.CurrentProps is { } current)
            DrawPropChoices(actor, session.Action, current, width);
    }

    private void DrawPropChoices(ActionTimelineCapability actor, ActionTimelineMetadata action, ActionProps current, float width)
    {
        var preference = Preference(action);
        var choices = action.Npc!.HandProps;
        var preferred = ActionPropPreference.Resolve(action, preference);
        var useCustom = preference is { Selected: null, Custom: not null };
        var available = width - ImGui.GetFrameHeight() - 2 * ImGui.GetStyle().FramePadding.X;
        var preview = FitNpcLine($"{action.TimelineId}   {PropDescription(current)}", available);
        ImGui.SetNextItemWidth(width);
        var open = ImGui.BeginCombo("###npc_prop_choice", preview);
        if(ImGui.IsItemHovered())
            ImGui.SetTooltip($"{Localize.Text("Equipped")} · {PropDescription(current, true)}");
        if(!open)
            return;

        void Option(int index, ActionProps pair, string description)
        {
            var custom = index == 0;
            var label = custom ? Localize.Text("Saved pair") : $"{index}.";
            var text = FitNpcLine($"{label}  {description}", available);
            if(ImGui.Selectable($"{text}###pair_{index}", preferred == pair && custom == useCustom))
            {
                actor.ChooseProps(pair, custom);
                UpdateList();
            }
            if(ImGui.IsItemHovered())
                ImGui.SetTooltip(PropDescription(pair, true));
        }

        if(preference?.Custom is { } saved)
            Option(0, saved, PropDescription(saved));
        var names = Array.ConvertAll(choices, pair => PropDescription(pair));
        for(int i = 0; i < choices.Length; i++)
        {
            var name = names[i];
            if(Array.IndexOf(names, name) != Array.LastIndexOf(names, name))
            {
                var value = choices[i].MainHand != 0 ? choices[i].MainHand : choices[i].OffHand;
                name += $" · {PropNumber(new WeaponModelId { Value = value })}";
            }
            Option(i + 1, choices[i], name);
        }
        if(choices.Length != 0 || preference != null)
            ImGui.Separator();
        if(current != current.Swap() && ImGui.Selectable(Localize.Text("Swap hands and remember###swap_props")))
        {
            actor.ChooseProps(current.Swap(), true);
            UpdateList();
        }
        if(preference != null && ImGui.Selectable(Localize.Text("Forget pair###forget_props")))
        {
            actor.ForgetProps();
            UpdateList();
        }
        if(current == current.Swap() && choices.Length == 0 && preference == null)
            ImGui.TextWrapped(Localize.Text("Play an NPC action, then equip props in Gear and remember the pair here."));
        ImGui.EndCombo();
    }
}
