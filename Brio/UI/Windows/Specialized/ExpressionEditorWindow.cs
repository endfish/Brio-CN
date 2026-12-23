using Brio.Capabilities.Posing;
using Brio.Entities;
using Brio.Game.Posing;
using Brio.Resources;
using Brio.Services.Poses;
using Brio.UI.Controls.Stateless;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Brio.UI.Windows.Specialized;

public sealed class ExpressionEditorWindow(FaceEditingService editor, EntityManager entities, PoseManagerWindow poses)
    : Window(Localize.Text("Expression Editor###brio_expression_editor"))
{
    private bool _linked = true;
    private int _referenceRevision;
    private int _sliderScope;
    private FaceEditingService.Target? _target;
    private IReadOnlySet<FaceControl> _available = new HashSet<FaceControl>();
    private readonly PosePreviewView _view = new();
    private static readonly (string Label, (FaceControl Control, string Label)[] Sliders)[] Groups =
    [
        ("Lips", [
            (FaceControl.JawOpening, "Mouth opening"),
            (FaceControl.MouthCorners, "Mouth corners"),
            (FaceControl.LipCurve, "Double lip curve"),
            (FaceControl.Pucker, "Pucker or spread lips"),
            (FaceControl.UpperLip, "Upper lip height"),
            (FaceControl.LowerLip, "Lower lip height"),
            (FaceControl.UpperLipRoll, "Upper lip roll"),
            (FaceControl.LowerLipRoll, "Lower lip roll"),
            (FaceControl.LipBite, "Lower lip bite"),
        ]),
        ("Jaw and tongue", [
            (FaceControl.JawForward, "Jaw forward"),
            (FaceControl.JawSide, "Jaw sideways"),
            (FaceControl.TongueExtension, "Tongue extension or retraction"),
            (FaceControl.TongueBend, "Tongue tip height"),
            (FaceControl.TongueSide, "Tongue tip sideways"),
        ]),
        ("Eyes", [
            (FaceControl.Eyelids, "Eye opening"),
            (FaceControl.GazeHeight, "Gaze height"),
            (FaceControl.GazeSide, "Gaze sideways"),
            (FaceControl.Convergence, "Eye convergence"),
            (FaceControl.LowerEyelid, "Lower eyelids"),
            (FaceControl.InnerEyeCorner, "Inner eye corners"),
            (FaceControl.OuterEyeCorner, "Outer eye corners"),
            (FaceControl.Squint, "Squint or relax"),
        ]),
        ("Eyebrows", [
            (FaceControl.BrowHeight, "Brow height"),
            (FaceControl.InnerBrow, "Inner brow"),
            (FaceControl.BrowArch, "Brow arch"),
            (FaceControl.BrowTail, "Brow tail"),
        ]),
        ("Cheeks and nose", [
            (FaceControl.CheekLift, "Cheek lift"),
            (FaceControl.CheekVolume, "Cheek volume"),
            (FaceControl.NoseFlare, "Nostril flare"),
            (FaceControl.NoseTip, "Nose tip"),
        ]),
    ];
    public override void PreDraw()
    {
        WindowName = Localize.Text("Expression Editor###brio_expression_editor");
        ImGui.SetNextWindowSize(new(460, 700), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new(390, 400), new(900, 1400));
        base.PreDraw();
    }

    public override void Draw()
    {
        var target = editor.GetTarget();
        editor.RefreshReference(target);
        if(_target != target)
        {
            _target = target;
            _sliderScope++;
            _view.Reset();
            if(target is { } next) _available = FaceEditingService.DetectControls(next.Skeleton);
        }
        if(_referenceRevision != editor.ReferenceRevision)
        {
            _referenceRevision = editor.ReferenceRevision;
            _sliderScope++;
            _view.Reset();
        }
        ImGui.TextUnformatted(entities.SelectedEntity?.FriendlyName ?? Localize.Text("No actor selected"));
        if(target is not { } selected || _available.Count == 0)
        {
            ImGui.TextWrapped(Localize.Text("Select a ready GPose humanoid with Dawntrail facial bones."));
            if(ImGui.Button(Localize.Text("Open advanced bone editor###face_advanced_empty"))) UIManager.Instance.ToggleGraphicalPosingWindow();
            return;
        }

        editor.PrepareReference(selected);
        ImGui.TextWrapped(Localize.Text("Drag from the current expression. Mouth and eye sliders show how far they are open."));
        if(ImGui.Button(Localize.Text("Freeze current frame###face_freeze"))) editor.FreezeCurrentFrame();
        ImGui.SameLine();
        using(ImRaii.Disabled(editor.HasPendingEdit))
            if(ImGui.Button(Localize.Text("Use current expression as reference###face_capture")))
                editor.Capture();

        var values = editor.Values.Copy();
        var changed = false;
        var commit = false;
        var openings = editor.ReadOpenings();
        ImGui.Checkbox(Localize.Text("Link left and right###face_link"), ref _linked);
        var controls = editor.Rig?.Available ?? _available;
        foreach(var (group, sliders) in Groups)
        {
            if(!Array.Exists(sliders, slider => controls.Contains(slider.Control))) continue;
            var flags = group == "Lips" ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
            if(!ImGui.CollapsingHeader($"{Localize.Text(group)}###face_group_{group}", flags)) continue;
            // Keep the collapsing headers stable while invalidating a drag that
            // started on a different actor or under an obsolete reference.
            using var scope = ImRaii.PushId(_sliderScope);
            using var waiting = ImRaii.Disabled(editor.Rig is null);
            foreach(var (control, label) in sliders)
                if(controls.Contains(control))
                    changed |= DrawControl(control, label, values, openings, ref commit);
        }
        if(changed) editor.Apply(values);
        if(commit) editor.Commit();
        if(editor.HasPendingEdit)
            ImGui.TextDisabled(Localize.Text("Waiting for the current facial frame."));
        else if(editor.CaptureFailed)
            ImGui.TextWrapped(Localize.Text("The current facial frame is not ready. Try again once the actor is visible and posed."));

        using(ImRaii.Disabled(editor.Rig is null))
            if(ImGui.Button(Localize.Text("Reset slider adjustments###face_restore"))) { editor.Apply(new()); editor.Commit(); }
        ImGui.SameLine();
        using(ImRaii.Disabled(editor.HasPendingEdit))
            if(ImGui.Button(Localize.Text("Save expression###face_save"))) { editor.Commit(); poses.RequestSave(PoseAssetKind.Expression); }
        if(entities.TryGetCapabilityFromSelectedEntity<PosingCapability>(out var cap, considerParents: false))
        {
            using(ImRaii.Disabled(!cap.CanUndo))
                if(ImGui.Button(Localize.Text("Undo###face_undo"))) { editor.End(); cap.Undo(); }
            ImGui.SameLine();
        }
        if(ImGui.Button(Localize.Text("Open advanced bone editor###face_advanced")))
        {
            editor.End(); UIManager.Instance.ToggleGraphicalPosingWindow();
        }
        if(editor.Rig is not { } rig) return;
        var preview = new LibraryPoseDocument();
        foreach(var (id, transform) in editor.ReadPreview()) preview.Bones[id.BoneName] = transform;
        var metadata = new PoseAssetMetadata { Kind = PoseAssetKind.Expression };
        foreach(var bone in rig.Bones)
            if(bone.Parent is { } parent) metadata.Parents[bone.Id.BoneName] = parent.BoneName;
        PoseMannequin.Draw("###face_wireframe", preview, metadata, new(ImGui.GetContentRegionAvail().X, 150), _view);
        ImGui.TextDisabled(Localize.Text("Wireframe preview only. Check the actual expression on the scene actor."));
    }

    private bool DrawControl(FaceControl control, string label, FaceControlValues values, FacePoseSolver.Openings openings, ref bool commit)
    {
        var i = (int)control;
        using var controlId = ImRaii.PushId(i);
        ImGui.TextUnformatted(Localize.Text(label));
        var left = values.Left[i];
        var right = values.Right[i];
        if(FaceControlValues.IsAperture(control))
        {
            // Use the measured opening even if the face changes while the
            // window is open. Pending input remains visible until it is applied.
            var pending = editor.HasPendingEdit;
            if(!pending || !float.IsFinite(left)) left = control == FaceControl.JawOpening ? openings.Mouth : openings.LeftEye;
            if(!pending || !float.IsFinite(right)) right = control == FaceControl.JawOpening ? openings.Mouth : openings.RightEye;
        }
        if(_linked || FaceControlValues.IsShared(control))
        {
            var start = (left + right) / 2;
            var value = start;
            ImGui.SetNextItemWidth(-1);
            var changed = DrawSlider("###both", control, ref value);
            commit |= ImGui.IsItemDeactivatedAfterEdit();
            if(changed)
            {
                var delta = value - start;
                if(FaceControlValues.IsShared(control) || FaceControlValues.IsAperture(control) && (value == 0 || value == 1))
                    values.Left[i] = values.Right[i] = value;
                else
                {
                    values.Left[i] = FaceControlValues.Clamp(control, left + delta);
                    values.Right[i] = FaceControlValues.Clamp(control, right + delta);
                }
            }
            if((control is FaceControl.LipBite or FaceControl.JawSide or FaceControl.TongueSide or FaceControl.GazeSide) && ImGui.IsItemHovered())
                ImGui.SetTooltip(Localize.Text("Negative moves left. Positive moves right."));
            else if(FaceControlValues.IsAperture(control) && ImGui.IsItemHovered())
                ImGui.SetTooltip(Localize.Text("Fully closed at the left end. Fully open at the right end."));
            return changed;
        }

        var width = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2;
        ImGui.BeginGroup();
        ImGui.TextUnformatted(Localize.Text("Left"));
        ImGui.SetNextItemWidth(width);
        var sideChanged = DrawSlider("###left", control, ref left);
        if(sideChanged) values.Left[i] = left;
        commit |= ImGui.IsItemDeactivatedAfterEdit();
        ImGui.EndGroup();
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted(Localize.Text("Right"));
        ImGui.SetNextItemWidth(width);
        var rightChanged = DrawSlider("###right", control, ref right);
        if(rightChanged) values.Right[i] = right;
        commit |= ImGui.IsItemDeactivatedAfterEdit();
        ImGui.EndGroup();
        return sideChanged || rightChanged;
    }

    private static bool DrawSlider(string id, FaceControl control, ref float value)
    {
        const ImGuiSliderFlags flags = ImGuiSliderFlags.AlwaysClamp | ImGuiSliderFlags.NoRoundToFormat;
        if(!FaceControlValues.IsAperture(control))
            return ImGui.SliderFloat(id, ref value, FaceControlValues.Minimum(control), FaceControlValues.Maximum(control), "%.2f", flags);
        var percent = value * 100f;
        if(!ImGui.SliderFloat(id, ref percent, 0, 100, "%.0f%%", flags)) return false;
        value = percent / 100f;
        return true;
    }

    public override void OnClose()
    {
        editor.End();
        _target = null;
        base.OnClose();
    }
}
