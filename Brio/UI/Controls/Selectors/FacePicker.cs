using Brio.Capabilities.Actor;
using Brio.Config;
using Brio.Game.Posing;
using Brio.Resources;
using Brio.Services.Poses;
using Brio.UI.Controls.Stateless;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Numerics;
using static Brio.Services.Poses.FaceEditingService;

namespace Brio.UI.Controls.Selectors;

internal sealed class FacePicker
{
    private static readonly string[] Parts = ["Whole face", "Eyes and brows only", "Mouth only"];
    private static readonly string[] Categories = ["All", "Favorites", "Original expressions", "Extended expressions",
        "Action faces", "Speech", "Story faces", "Designed expressions"];
    private static readonly FaceGroup[] Groups = Enum.GetValues<FaceGroup>();
    private readonly List<FaceChoice> _visible = [];
    private WeakReference<FaceSession>? _previous;
    private FaceGroup _group;
    private int _part, _lastFrame = -2;
    private bool _mirror, _keepGaze, _scroll, _drag;
    private float _strength = 1;
    private FaceChoice? _focused;
    private string _filter = "";

    public bool IsAvailable(ActionTimelineCapability? actor) => Brio.TryGetService<FaceEditingService>(out var editor)
        && editor.CurrentFace() is { Available.Length: > 0 } face && ReferenceEquals(actor?.Actor, face.Target.Capability.Entity);

    public bool TryDraw(Vector2 size, string search, bool pinned, ActionTimelineCapability? actor)
    {
        if(!Brio.TryGetService<FaceEditingService>(out var editor) || editor.CurrentFace() is not { Available.Length: > 0 } session
            || !ReferenceEquals(actor?.Actor, session.Target.Capability.Entity)
            || !Brio.TryGetService<ConfigurationService>(out var config)) return false;

        Draw(size, search, pinned, editor, session, config);
        return true;
    }

    internal void Draw(Vector2 size, string search, bool pinned, FaceEditingService editor, FaceSession session, ConfigurationService config)
    {
        using var id = ImRaii.PushId("face_picker");
        int frame = ImGui.GetFrameCount();
        if(_previous is null || !_previous.TryGetTarget(out var previous) || previous != session || _lastFrame < frame - 1)
        {
            _previous = new(session);
            _part = 0;
            _mirror = _keepGaze = _drag = false;
            _focused = null;
            _strength = 1;
            _scroll = true;
        }
        _lastFrame = frame;
        var width = Math.Max(1, size.X);
        var step = ImGui.GetFrameHeightWithSpacing();
        var gap = ImGui.GetStyle().ItemSpacing.X;
        if(ImBrio.ButtonSelectorStrip("region", new(width, ImGui.GetFrameHeight()), ref _part, Parts))
        {
            _focused = null;
            _scroll = true;
        }
        var part = (FaceRegion)_part;
        var buttonWidth = MathF.Max(ImGui.GetFrameHeight() * 2f, width * .17f);
        ImGui.SetNextItemWidth(Math.Max(1, width - 3 * (buttonWidth + gap)));
        if(ImGui.BeginCombo("###group", Localize.Text(Categories[(int)_group])))
        {
            foreach(var group in Groups)
                if(ImGui.Selectable(Localize.Text(Categories[(int)group]), group == _group))
                {
                    _group = group;
                    _scroll = true;
                }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        using(ImRaii.Disabled(session.History.Count == 0))
        {
            if(ImGui.Button(Localize.Text("Undo"), new(buttonWidth, 0))) Undo(false);
            ImGui.SameLine();
            if(ImGui.Button(Localize.Text("Reset"), new(buttonWidth, 0))) Undo(true);
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(Localize.Text("Return to the face before the first expression was applied."));
        }
        ImGui.SameLine();
        if(ImGui.Button(Localize.Text("Revert"), new(buttonWidth, 0)))
        {
            editor.End();
            var posing = session.Target.Capability.SkeletonPosing;
            posing.PoseInfo.Clear(posing.FilterFaceBones);
            _focused = null;
            _drag = false;
        }
        if(ImGui.IsItemHovered())
            ImGui.SetTooltip(Localize.Text("Reset all facial adjustments and keep the body pose."));

        bool changed = ImGui.Checkbox(Localize.Text("Mirror"), ref _mirror);
        ImGui.SameLine();
        changed |= ImGui.Checkbox(Localize.Text("Keep gaze"), ref _keepGaze);
        var percent = _strength * 100;
        ImGui.SetNextItemWidth(width);
        var adjusted = ImGui.SliderFloat("###strength", ref percent, 0, 100, Localize.Text("Progress  %.0f%%"), ImGuiSliderFlags.AlwaysClamp);
        if(changed || adjusted)
        {
            _strength = percent / 100;
            if(_focused is { } chosen)
                Apply(chosen with { Mirror = _mirror, KeepGaze = _keepGaze, Strength = _strength }, adjusted);
        }
        if(ImGui.IsItemDeactivated()) _drag = false;

        var state = session.State;
        var selected = part switch
        {
            FaceRegion.Mouth => state.Mouth,
            FaceRegion.Eyes => state.Eyes,
            _ => state.Eyes == state.Mouth ? state.Eyes : null
        };
        var favorites = config.Configuration.ExpressionFavorites;
        var hasTongue = session.Target.Skeleton.Face!.HasTongue;
        if(_filter != search)
        {
            _scroll = true;
            _filter = search;
        }
        Filter(_filter.Trim(), part, hasTongue, favorites, session.Available);
        var detail = _focused is { Entry.Frames: > 1 };
        var height = pinned ? ImGui.GetContentRegionAvail().Y - step * (detail ? 3.5f : 1.5f)
            : size.Y - step * (detail ? 4 : 2);
        using(var list = ImRaii.ListBox("###expressions", new(width, Math.Max(step * 2, height))))
        {
            if(list.Success)
            {
                if(_scroll) { ImGui.SetScrollY(0); _scroll = false; }
                if(_visible.Count == 0)
                    ImGui.TextWrapped(Localize.Text(_group == FaceGroup.Favorites ? "No matching favorite expressions." : "No matching expressions."));
                for(int i = 0; i < _visible.Count; i++)
                {
                    var choice = _visible[i];
                    var entry = choice.Entry;
                    using var row = ImRaii.PushId(i);
                    var label = entry.Label;
                    var active = selected?.Entry == entry || _focused?.Entry == entry && choice.Part != part;
                    string hint;
                    if(_group == FaceGroup.Favorites)
                    {
                        active = choice == selected || choice == _focused;
                        label = choice.Display;
                        hint = Localize.Text(Parts[(int)choice.Part]);
                    }
                    else hint = Localize.Text(Categories[(int)entry.Group]);
                    var rowSize = ImGui.GetContentRegionAvail().X;
                    if(ImGui.Selectable(label + "###pick", active, ImGuiSelectableFlags.DontClosePopups, new(0, ImGui.GetTextLineHeight() * 1.22f)))
                    {
                        if(_group == FaceGroup.Favorites)
                        {
                            _part = (int)choice.Part;
                            _strength = choice.Strength;
                            _mirror = choice.Mirror;
                            _keepGaze = choice.KeepGaze;
                        }
                        Apply(choice);
                    }
                    if(ImGui.IsItemHovered())
                        ImGui.SetTooltip(label + (entry.Command.Length == 0 ? "" : "  " + entry.Command)
                            + (entry.Timeline > 0 ? $"  #{entry.Timeline}" : "") + (entry.Recipe is null ? "\n" + entry.Key : ""));
                    var hintWidth = ImGui.CalcTextSize(hint).X;
                    if(rowSize > ImGui.CalcTextSize(label).X + hintWidth + 3 * gap)
                    {
                        ImGui.SameLine(rowSize - hintWidth);
                        ImGui.TextDisabled(hint);
                    }
                }
            }
        }

        if(_focused is { Entry.Frames: > 1 } clip)
        {
            var number = clip.Frame;
            var caption = Localize.Get($"faceLibrary.{clip.Entry.Key}_{number}", "");
            var arrow = ImGui.GetFrameHeight();
            if(ImGui.Button("<###prev", new(arrow, 0))) number = Math.Max(1, number - 1);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Max(1, width - 2 * (arrow + gap)));
            var slide = ImGui.SliderInt("###frame", ref number, 1, clip.Entry.Frames, $"%d / {clip.Entry.Frames}  {caption}", ImGuiSliderFlags.AlwaysClamp);
            if(ImGui.IsItemDeactivated()) _drag = false;
            ImGui.SameLine();
            if(ImGui.Button(">###next", new(arrow, 0))) number = Math.Min(number + 1, clip.Entry.Frames);
            if(number != clip.Frame) Apply(clip with { Frame = number }, slide);
            var picks = clip.Entry.Picks!;
            var extra = picks.Length > 3;
            var count = Math.Min(3, picks.Length);
            var unit = (width - gap * (count - 1) - (extra ? arrow + gap : 0)) / count;
            for(int i = 0; i < count; i++)
            {
                int pick = picks[i];
                if(i > 0) ImGui.SameLine();
                var title = Localize.Get($"faceLibrary.{clip.Entry.Key}_{pick}", "");
                var shortName = Localize.Get($"faceLibrary.{clip.Entry.Key}_{pick}_short", title);
                var text = $"{pick} {shortName}";
                if(ImGui.CalcTextSize(text).X + ImGui.GetStyle().FramePadding.X * 2 > unit) text = pick.ToString();
                if(ImGui.Button($"{text}###frame_{pick}", new(unit, 0))) Apply(clip with { Frame = pick });
                if(title.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(title);
            }
            if(extra)
            {
                ImGui.SameLine();
                if(ImGui.Button("...###more_frames", new(arrow, 0))) ImGui.OpenPopup("keyframes");
                using var popup = ImRaii.Popup("keyframes");
                if(popup.Success)
                    foreach(int pick in picks)
                        if(ImGui.Selectable($"{pick}  " + Localize.Get($"faceLibrary.{clip.Entry.Key}_{pick}", "")))
                            Apply(clip with { Frame = pick });
            }
        }

        var current = _focused ?? selected;
        var bookmark = current is { } currentChoice ? Favorite(currentChoice) : null;
        bool saved = bookmark != null && favorites.Contains(bookmark);
        var favWidth = MathF.Max(buttonWidth, ImGui.CalcTextSize(Localize.Text("Unfavorite")).X + 2 * ImGui.GetStyle().FramePadding.X);
        using(ImRaii.Disabled(bookmark == null))
            if(ImGui.Button(Localize.Text(saved ? "Unfavorite" : "Favorite"), new(favWidth, 0)) && bookmark != null)
            {
                if(saved) favorites.Remove(bookmark);
                else favorites.Add(bookmark);
                config.Save();
            }
        ImGui.SameLine();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - favWidth - gap);
        if(session.Failed) ImGui.TextWrapped(Localize.Text("Cannot apply this expression to this actor."));
        else if(state.Eyes is null && state.Mouth is null) ImGui.TextUnformatted(Localize.Text("Current expression"));
        else if(state.Eyes == state.Mouth) ImGui.TextUnformatted(Localize.Format("Whole face  {0}", state.Eyes?.Display ?? ""));
        else ImGui.TextUnformatted(Localize.Format("Eyes  {0}  /  Mouth  {1}",
            state.Eyes?.Display ?? Localize.Text("Unchanged"), state.Mouth?.Display ?? Localize.Text("Unchanged")));
        ImGui.PopTextWrapPos();
        return;

        void Apply(FaceChoice chosen, bool dragging = false)
        {
            if(editor.Choose(session, chosen, dragging && _drag)) _focused = chosen;
            else session.Failed = true;
            _drag = dragging;
        }
        void Undo(bool reset)
        {
            editor.UndoExpression(session, reset);
            _focused = null;
            _drag = false;
        }
    }

    private void Filter(string query, FaceRegion region, bool hasTongue, List<ExpressionFavorite> favorites, FaceExpression[] available)
    {
        _visible.Clear();
        if(_group == FaceGroup.Favorites)
        {
            foreach(var item in favorites)
            {
                if(item?.Key == null || !FaceCatalog.ByKey.TryGetValue(item.Key, out var entry) || Array.IndexOf(available, entry) < 0 || !entry.Matches(query)
                    || item.Frame < 1 || item.Frame > entry.Frames || item.Region is < 0 or > 2
                    || !float.IsFinite(item.Strength) || item.Strength is < 0 or > 1)
                    continue;
                if(region != FaceRegion.Full && entry.Effective(region) != region) continue;
                var effective = region == FaceRegion.Full ? (FaceRegion)item.Region : region;
                if(entry.NeedsTongue && !hasTongue && effective != FaceRegion.Eyes) continue;
                _visible.Add(new(entry, item.Frame, effective, item.Mirror, item.KeepGaze, item.Strength));
            }
            return;
        }
        foreach(var entry in available)
        {
            if(_group != FaceGroup.All && entry.Group != _group || !entry.Matches(query)) continue;
            if(region != FaceRegion.Full && entry.Effective(region) != region) continue;
            if(!hasTongue && entry.NeedsTongue && region != FaceRegion.Eyes) continue;
            _visible.Add(new(entry, entry.DefaultFrame, entry.Effective(region), _mirror, _keepGaze, _strength));
        }
    }

    private static ExpressionFavorite Favorite(FaceChoice choice) =>
        new(choice.Entry.Key, choice.Frame, (int)choice.Part, choice.Mirror, choice.KeepGaze, choice.Strength);
}
