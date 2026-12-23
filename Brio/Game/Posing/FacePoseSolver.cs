using Brio.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Brio.Game.Posing;

public enum FaceControl
{
    JawOpening, MouthCorners, Pucker, UpperLip, Eyelids, Squint, BrowHeight, InnerBrow, TongueExtension,
    LowerLip, UpperLipRoll, LowerLipRoll, LipBite, LowerEyelid, InnerEyeCorner, OuterEyeCorner, BrowArch, BrowTail,
    CheekLift, CheekVolume, NoseFlare, NoseTip, JawForward, JawSide,
    LipCurve, TongueBend, TongueSide, GazeHeight, GazeSide, Convergence,
}

public sealed class FaceControlValues
{
    private const int ControlCount = (int)FaceControl.Convergence + 1;
    public float[] Left { get; set; } = CreateSide();
    public float[] Right { get; set; } = CreateSide();
    private static float[] CreateSide()
    {
        var values = new float[ControlCount];
        // Unset apertures follow the actor. An explicit zero closes the mouth or eyelid.
        values[(int)FaceControl.JawOpening] = values[(int)FaceControl.Eyelids] = float.NaN;
        return values;
    }

    public FaceControlValues Copy() => new() { Left = (float[])Left.Clone(), Right = (float[])Right.Clone() };
    internal FaceControlValues Difference(FaceControlValues previous)
    {
        var result = new FaceControlValues();
        for(var i = 0; i < ControlCount; i++)
        {
            var control = (FaceControl)i;
            if(IsAperture(control))
            {
                if(!Left[i].Equals(previous.Left[i])) result.Left[i] = Left[i];
                if(!Right[i].Equals(previous.Right[i])) result.Right[i] = Right[i];
            }
            else
            {
                result.Left[i] = Clamp(control, Left[i] - previous.Left[i]);
                result.Right[i] = Clamp(control, Right[i] - previous.Right[i]);
            }
        }
        return result;
    }

    public static bool IsShared(FaceControl control) => control is FaceControl.JawOpening or FaceControl.JawForward
        or FaceControl.JawSide or FaceControl.TongueExtension or FaceControl.LipBite or FaceControl.NoseTip
        or FaceControl.TongueBend or FaceControl.TongueSide or FaceControl.Convergence;
    internal static bool IsAperture(FaceControl control) => control is FaceControl.JawOpening or FaceControl.Eyelids;
    public static float Maximum(FaceControl control) => control switch
    {
        FaceControl.JawOpening or FaceControl.Eyelids => 1f,
        FaceControl.TongueExtension => 1.4f,
        FaceControl.TongueBend or FaceControl.TongueSide or FaceControl.LipCurve
            or FaceControl.GazeHeight or FaceControl.GazeSide or FaceControl.Convergence => 1.3f,
        FaceControl.LipBite or FaceControl.JawForward or FaceControl.JawSide => 1f,
        FaceControl.UpperLip or FaceControl.LowerLip or FaceControl.MouthCorners or FaceControl.Pucker => 3f,
        FaceControl.LowerEyelid or FaceControl.Squint
            or FaceControl.InnerEyeCorner or FaceControl.OuterEyeCorner => 2f,
        _ => 2.5f,
    };
    public static float Minimum(FaceControl control) => IsAperture(control) ? 0 : -Maximum(control);
    public static float Clamp(FaceControl control, float value)
        => float.IsFinite(value) ? Math.Clamp(value, Minimum(control), Maximum(control)) : 0;

    public float Get(FaceControl control, string name)
    {
        var i = (int)control;
        var value = name.EndsWith("_l", StringComparison.Ordinal) ? Left[i]
            : name.EndsWith("_r", StringComparison.Ordinal) ? Right[i] : (Left[i] + Right[i]) / 2;
        return Clamp(control, value);
    }
    public bool IsZero
    {
        get
        {
            for(var i = 0; i < ControlCount; i++)
            {
                if(IsAperture((FaceControl)i) ? !float.IsNaN(Left[i]) || !float.IsNaN(Right[i]) : Left[i] != 0 || Right[i] != 0)
                    return false;
            }
            return true;
        }
    }
}

// Neutral is the model's bind transform in head space, when available.
public sealed record FaceRigBone(BonePoseInfoId Id, BonePoseInfoId? Parent, Transform Transform, Transform? Neutral = null);

// Small, deterministic geometric controls. This is not an IK solver, animation
// loader or a universal sculpt profile: all distances come from this face.
public sealed class FacePoseSolver
{
    public FaceRigBone[] Bones { get; }
    public Transform Head { get; }
    public IReadOnlySet<FaceControl> Available { get; }
    private readonly Dictionary<BonePoseInfoId, Transform> _local;
    private readonly Dictionary<BonePoseInfoId, Transform> _geometry;
    private readonly HashSet<BonePoseInfoId> _jawChildren = [];
    private readonly Vector3 _left, _up, _forward, _eyeMid;
    private readonly float _width;
    private readonly BonePoseInfoId? _jaw;
    private readonly Vector3 _jawAxis;
    private readonly Vector3 _mouth;
    private readonly int _tongueSegments;
    private readonly float _tongueTravel;
    private readonly Aperture? _mouthAperture, _leftEyeAperture, _rightEyeAperture;

    private sealed record Aperture(BonePoseInfoId[] Upper, BonePoseInfoId[] Lower, float Closed, float Open);
    internal readonly record struct Openings(float Mouth, float LeftEye, float RightEye);

    public FacePoseSolver(Transform head, FaceRigBone[] bones)
    {
        Head = head;
        Bones = bones;
        static bool Valid(Transform t) => float.IsFinite(t.Position.X) && float.IsFinite(t.Position.Y) && float.IsFinite(t.Position.Z)
            && float.IsFinite(t.Scale.X) && float.IsFinite(t.Scale.Y) && float.IsFinite(t.Scale.Z)
            && float.IsFinite(t.Rotation.X) && float.IsFinite(t.Rotation.Y) && float.IsFinite(t.Rotation.Z) && float.IsFinite(t.Rotation.W)
            && float.IsFinite(t.Rotation.LengthSquared()) && t.Rotation.LengthSquared() > .000001f
            && Math.Max(Math.Max(Math.Abs(t.Position.X), Math.Abs(t.Position.Y)), Math.Abs(t.Position.Z)) <= 100000;
        if(!Valid(head) || bones.Length > 2048 || bones.Any(b => !Valid(b.Transform))) throw new ArgumentException("Invalid facial reference.");
        var inverse = Matrix4x4.Transpose(HeadRotation(head));
        _local = bones.ToDictionary(x => x.Id, x => RelativeToHead(x.Transform, head.Position, inverse));
        _geometry = bones.ToDictionary(b => b.Id, b => b.Neutral is { } neutral && Valid(neutral) ? neutral : _local[b.Id]);
        Vector3 Find(string name) => _geometry.FirstOrDefault(x => x.Key.BoneName == name).Value.Position;
        if(!bones.Any(x => x.Id.BoneName == "j_f_eye_l") || !bones.Any(x => x.Id.BoneName == "j_f_eye_r"))
            throw new ArgumentException("A Dawntrail facial skeleton with two eye bones is required.");
        var leftEye = Find("j_f_eye_l"); var rightEye = Find("j_f_eye_r");
        _width = Vector3.Distance(leftEye, rightEye);
        if(!float.IsFinite(_width) || _width < 0.00001f) throw new ArgumentException("Invalid facial proportions.");
        _left = Vector3.Normalize(leftEye - rightEye);
        _eyeMid = (leftEye + rightEye) / 2;
        var lips = _geometry.Where(x => IsLip(x.Key.BoneName)).Select(x => x.Value.Position).ToArray();
        _mouth = lips.Length > 0 ? lips.Aggregate(Vector3.Zero, (a, b) => a + b) / lips.Length : _eyeMid - Vector3.UnitY * _width;
        var up = _eyeMid - _mouth;
        up -= _left * Vector3.Dot(up, _left);
        if(up.LengthSquared() < 0.00000001f) throw new ArgumentException("Invalid face orientation.");
        _up = Vector3.Normalize(up);
        _forward = Vector3.Normalize(Vector3.Cross(_left, _up));
        var nose = bones.FirstOrDefault(x => x.Id.BoneName == "j_f_uhana");
        if(nose is not null && Vector3.Dot(_geometry[nose.Id].Position - _eyeMid, _forward) < 0) _forward = -_forward;
        var tip = bones.OrderByDescending(x => TongueSegment(x.Id.BoneName)).FirstOrDefault();
        if(tip is not null && (_tongueSegments = TongueSegment(tip.Id.BoneName)) > 0)
            _tongueTravel = Math.Max(0, Vector3.Dot(_mouth - _geometry[tip.Id].Position, _forward)) + _width * .6f;
        _jaw = bones.FirstOrDefault(x => x.Id.BoneName == "j_f_ago")?.Id;
        var jawPivot = _jaw is { } jaw ? _geometry[jaw].Position : Vector3.Zero;
        var upperLip = GetLipLandmarks(IsUpperLip);
        var lowerLip = GetLipLandmarks(IsLowerLip);
        var jawTip = lowerLip.Length > 0 ? Center(lowerLip, _geometry) : _mouth;
        _jawAxis = Vector3.Dot(Vector3.Cross(_left, jawTip - jawPivot), _up) > 0 ? -_left : _left;
        var parents = bones.ToDictionary(x => x.Id, x => x.Parent);
        foreach(var bone in bones)
        {
            if(IsLowerLip(bone.Id.BoneName) || bone.Id.BoneName is "j_f_dago" or "j_f_hagukidn")
                _jawChildren.Add(bone.Id);
            BonePoseInfoId? next = bone.Id;
            for(var n = 0; n < 256 && next is { } id; n++)
            {
                if(id == _jaw) { _jawChildren.Add(bone.Id); break; }
                next = parents.GetValueOrDefault(id);
            }
        }
        if(_jaw.HasValue && upperLip.Length > 0 && lowerLip.Length > 0)
        {
            var currentGap = Gap(upperLip, lowerLip, _local);
            var restGap = Gap(upperLip, lowerLip, _geometry);
            var hasNeutral = upperLip.Concat(lowerLip).All(id => bones.Any(b => b.Id == id && b.Neutral is { } neutral && Valid(neutral)));
            // Bone centers on closed lips are usually separated even when the mesh touches.
            var closed = Math.Min(currentGap, hasNeutral ? restGap : _width * .05f);
            var wideAngle = Quaternion.CreateFromAxisAngle(_jawAxis, 1f);
            var extraGap = Vector3.Dot(jawTip - (jawPivot + Vector3.Transform(jawTip - jawPivot, wideAngle)), _up);
            var open = Math.Max(Math.Max(currentGap, closed + _width * .70f), restGap + extraGap);
            _mouthAperture = new(upperLip, lowerLip, closed, open);
        }
        _leftEyeAperture = GetEyeAperture(1);
        _rightEyeAperture = GetEyeAperture(-1);

        var available = DetectControls(bones.Select(x => x.Id.BoneName));
        if(_mouthAperture is null) available.Remove(FaceControl.JawOpening);
        if(_leftEyeAperture is null && _rightEyeAperture is null) available.Remove(FaceControl.Eyelids);
        Available = available;
    }

    internal static HashSet<FaceControl> DetectControls(IEnumerable<string> boneNames)
    {
        var names = boneNames.ToHashSet(StringComparer.Ordinal);
        var available = new HashSet<FaceControl>();
        if(!names.Contains("j_f_eye_l") || !names.Contains("j_f_eye_r")) return available;
        available.UnionWith([FaceControl.GazeHeight, FaceControl.GazeSide, FaceControl.Convergence]);
        if(names.Any(IsLip)) available.Add(FaceControl.LipCurve);
        if(names.Contains("j_f_bero_03")) available.UnionWith([FaceControl.TongueSide, FaceControl.TongueBend]);
        if(names.Contains("j_f_ago"))
        {
            available.UnionWith([FaceControl.JawForward, FaceControl.JawSide]);
            if(names.Any(IsUpperLip) && names.Any(IsLowerLip)) available.Add(FaceControl.JawOpening);
        }
        if(names.Any(IsLip)) available.UnionWith([FaceControl.MouthCorners, FaceControl.Pucker]);
        if(names.Any(IsUpperLip)) available.UnionWith([FaceControl.UpperLip, FaceControl.UpperLipRoll]);
        if(names.Any(IsLowerLip)) available.UnionWith([FaceControl.LowerLip, FaceControl.LowerLipRoll]);
        if(names.Any(n => IsLowerLip(n) && Side(n) != 0)) available.Add(FaceControl.LipBite);
        if(names.Any(IsUpperLid) && names.Any(IsLowerLid)) available.Add(FaceControl.Eyelids);
        if(names.Any(IsLowerLid)) available.UnionWith([FaceControl.LowerEyelid, FaceControl.Squint]);
        if(names.Any(n => EyeCorner(n, "03in"))) available.Add(FaceControl.InnerEyeCorner);
        if(names.Any(n => EyeCorner(n, "02out"))) available.Add(FaceControl.OuterEyeCorner);
        if(names.Any(IsBrow)) available.Add(FaceControl.BrowHeight);
        if(names.Any(IsInnerBrow)) available.Add(FaceControl.InnerBrow);
        if(names.Any(n => IsPaired(n, "j_f_mmayu_"))) available.Add(FaceControl.BrowArch);
        if(names.Any(n => IsPaired(n, "j_f_mayu_"))) available.Add(FaceControl.BrowTail);
        if(names.Any(IsCheek)) available.UnionWith([FaceControl.CheekLift, FaceControl.CheekVolume]);
        if(names.Any(IsNoseSide)) available.UnionWith([FaceControl.NoseFlare, FaceControl.NoseTip]);
        if(names.Any(x => TongueSegment(x) != 0)) available.Add(FaceControl.TongueExtension);
        return available;
    }

    private BonePoseInfoId[] GetLipLandmarks(Func<string, bool> isLip)
    {
        var candidates = Bones.Where(b => isLip(b.Id.BoneName)).ToArray();
        var result = new List<BonePoseInfoId>(2);
        foreach(var side in new[] { 1, -1 })
        {
            var landmark = candidates.Where(b => Side(b.Id.BoneName) == side)
                .MinBy(b => Math.Abs(Vector3.Dot(_geometry[b.Id].Position - _mouth, _left)));
            if(landmark is not null) result.Add(landmark.Id);
        }
        if(result.Count == 0 && candidates.Length > 0) result.Add(candidates[0].Id);
        return [.. result];
    }

    private Aperture? GetEyeAperture(int side)
    {
        FaceRigBone? Landmark(Func<string, bool> match) => Bones
            .Where(b => Side(b.Id.BoneName) == side && match(b.Id.BoneName))
            .OrderByDescending(b => b.Id.BoneName.Contains("_01_", StringComparison.Ordinal))
            .ThenBy(b => b.Id.BoneName.Contains("03in", StringComparison.Ordinal) || b.Id.BoneName.Contains("02out", StringComparison.Ordinal))
            .FirstOrDefault();
        if(Landmark(IsUpperLid) is not { } upper || Landmark(IsLowerLid) is not { } lower) return null;
        BonePoseInfoId[] top = [upper.Id], bottom = [lower.Id];
        var restGap = Gap(top, bottom, _geometry);
        var currentGap = Gap(top, bottom, _local);
        var open = Math.Max(currentGap, Math.Max(restGap * 1.32f, _width * .14f));
        return new(top, bottom, Math.Min(0, currentGap), open);
    }

    private static Vector3 Center(BonePoseInfoId[] ids, IReadOnlyDictionary<BonePoseInfoId, Transform> pose)
    {
        var sum = Vector3.Zero;
        foreach(var id in ids) sum += pose[id].Position;
        return sum / ids.Length;
    }

    private float Gap(BonePoseInfoId[] upper, BonePoseInfoId[] lower, IReadOnlyDictionary<BonePoseInfoId, Transform> pose)
        => Vector3.Dot(Center(upper, pose) - Center(lower, pose), _up);

    internal Openings MeasureOpenings(Transform head, Func<BonePoseInfoId, Transform> readBone)
    {
        var inverse = Matrix4x4.Transpose(HeadRotation(head));
        float Measure(Aperture? aperture)
        {
            if(aperture is null) return 0;
            Vector3 Mean(BonePoseInfoId[] ids)
            {
                var sum = Vector3.Zero;
                foreach(var id in ids) sum += Vector3.TransformNormal(readBone(id).Position - head.Position, inverse);
                return sum / ids.Length;
            }
            var gap = Vector3.Dot(Mean(aperture.Upper) - Mean(aperture.Lower), _up);
            return float.IsFinite(gap) ? Math.Clamp((gap - aperture.Closed) / (aperture.Open - aperture.Closed), 0, 1) : 0;
        }
        return new(Measure(_mouthAperture), Measure(_leftEyeAperture), Measure(_rightEyeAperture));
    }

    public Dictionary<BonePoseInfoId, Transform> Solve(FaceControlValues controls)
        => Solve(controls, Head, Bones.ToDictionary(b => b.Id, b => b.Transform));

    internal Dictionary<BonePoseInfoId, Transform> Solve(FaceControlValues controls, Transform head, Dictionary<BonePoseInfoId, Transform> current)
    {
        if(controls.IsZero) return current;
        var headRotation = HeadRotation(head);
        var inverse = Matrix4x4.Transpose(headRotation);
        var local = current.ToDictionary(b => b.Key, b => RelativeToHead(b.Value, head.Position, inverse));
        var edited = new Dictionary<BonePoseInfoId, Transform>(Bones.Length);
        var tongueAmount = controls.Get(FaceControl.TongueExtension, "");
        var jawShift = _width * (.12f * _forward * controls.Get(FaceControl.JawForward, "")
            - .12f * _left * controls.Get(FaceControl.JawSide, ""));
        var bite = controls.Get(FaceControl.LipBite, "");
        foreach(var node in Bones)
        {
            var name = node.Id.BoneName;
            var t = local[node.Id];
            if(_jawChildren.Contains(node.Id)) t.Position += jawShift;
            var tongueSegment = TongueSegment(name);
            if(tongueAmount != 0 && tongueSegment > 0)
                t.Position += _forward * (_tongueTravel * tongueAmount * tongueSegment / _tongueSegments);
            if(IsLip(name))
                AdjustLip(ref t, name, _geometry[node.Id].Position, controls, bite);
            if(IsLowerLid(name))
                t.Position += _up * (_width * (.03f * controls.Get(FaceControl.LowerEyelid, name) + .042f * controls.Get(FaceControl.Squint, name)));
            if(EyeCorner(name, "03in"))
                t.Position += _up * (_width * .027f * controls.Get(FaceControl.InnerEyeCorner, name));
            if(EyeCorner(name, "02out"))
                t.Position += _up * (_width * .035f * controls.Get(FaceControl.OuterEyeCorner, name));
            if(IsBrow(name))
            {
                var lift = .07f * controls.Get(FaceControl.BrowHeight, name);
                if(IsInnerBrow(name)) lift += .055f * controls.Get(FaceControl.InnerBrow, name);
                if(IsPaired(name, "j_f_mmayu_")) lift += .055f * controls.Get(FaceControl.BrowArch, name);
                if(IsPaired(name, "j_f_mayu_")) lift += .06f * controls.Get(FaceControl.BrowTail, name);
                t.Position += _up * (_width * lift);
            }
            if(IsCheek(name))
            {
                var side = Side(name);
                var lift = controls.Get(FaceControl.CheekLift, name);
                var volume = controls.Get(FaceControl.CheekVolume, name);
                t.Position += _width * (.055f * lift * _up + volume * (.055f * _forward + .045f * side * _left));
            }
            if(IsNoseSide(name))
            {
                var flare = controls.Get(FaceControl.NoseFlare, name);
                t.Position += _width * (.035f * Side(name) * flare * _left + .025f * controls.Get(FaceControl.NoseTip, "") * _up);
            }
            edited.Add(node.Id, t);
        }

        // Solve against the mouth and eyes with the other slider edits in place.
        // This lets the displayed aperture double as a no-op at drag start.
        var jawPivot = _jaw is { } jaw ? edited[jaw].Position : Vector3.Zero;
        var (jawRotation, lipCorrection) = SolveJawOpening(controls.Left[(int)FaceControl.JawOpening], edited, jawPivot);
        var leftLid = SolveEyeOpening(_leftEyeAperture, controls.Left[(int)FaceControl.Eyelids], edited);
        var rightLid = SolveEyeOpening(_rightEyeAperture, controls.Right[(int)FaceControl.Eyelids], edited);
        var result = new Dictionary<BonePoseInfoId, Transform>(edited.Count);
        foreach(var node in Bones)
        {
            var name = node.Id.BoneName;
            var t = edited[node.Id];
            if(jawRotation != Quaternion.Identity && _jawChildren.Contains(node.Id))
            {
                t.Position = jawPivot + Vector3.Transform(t.Position - jawPivot, jawRotation);
                t.Rotation = Quaternion.Normalize(jawRotation * t.Rotation);
            }
            if(IsLowerLip(name)) t.Position -= _up * lipCorrection;
            // Bend after opening the jaw, in face space. Keep the tongue base anchored.
            if(TongueSegment(name) is 2 or 3)
            {
                var tip = TongueSegment(name) == 3;
                var bend = controls.Get(FaceControl.TongueBend, "");
                var side = controls.Get(FaceControl.TongueSide, "");
                if(bend != 0 || side != 0)
                {
                    t.Position += _width * (tip ? 1f : .28f) * (.30f * bend * _up - .33f * side * _left);
                    var axis = Vector3.Cross(_forward, bend * _up - side * _left);
                    var angle = axis.Length() * (tip ? .72f : .28f);
                    if(angle > .00001f)
                        t.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle) * t.Rotation);
                }
            }
            if(name is "j_f_eye_l" or "j_f_eye_r")
            {
                var vertical = controls.Get(FaceControl.GazeHeight, name);
                var horizontal = controls.Get(FaceControl.GazeSide, name) + Side(name) * controls.Get(FaceControl.Convergence, "");
                var axis = Vector3.Cross(_forward, vertical * _up - horizontal * _left);
                if(axis.LengthSquared() > .00000001f)
                    t.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), .58f * axis.Length()) * t.Rotation);
            }
            if(IsUpperLid(name))
            {
                var left = Side(name) > 0;
                var aperture = left ? _leftEyeAperture : _rightEyeAperture;
                var weight = (EyeCorner(name, "03in") || EyeCorner(name, "02out")) && aperture?.Upper[0] != node.Id ? .3f : 1f;
                t.Position += _up * (weight * (left ? leftLid : rightLid));
            }
            if(t.Equals(local[node.Id])) result.Add(node.Id, current[node.Id]);
            else
            {
                t = Rebase(t, headRotation);
                t.Position += head.Position;
                result.Add(node.Id, t);
            }
        }
        return result;
    }

    private float SolveEyeOpening(Aperture? eye, float value, IReadOnlyDictionary<BonePoseInfoId, Transform> local)
        => eye is not null && float.IsFinite(value)
            ? float.Lerp(eye.Closed, eye.Open, Math.Clamp(value, 0, 1)) - Gap(eye.Upper, eye.Lower, local)
            : 0;

    private (Quaternion Rotation, float LipCorrection) SolveJawOpening(float value, IReadOnlyDictionary<BonePoseInfoId, Transform> local,
        Vector3 pivot)
    {
        if(_mouthAperture is not { } mouth || !float.IsFinite(value)) return (Quaternion.Identity, 0);
        var requested = float.Lerp(mouth.Closed, mouth.Open, Math.Clamp(value, 0, 1));
        var upper = Center(mouth.Upper, local);
        var arm = Center(mouth.Lower, local) - pivot;
        float At(float radians) => Vector3.Dot(upper - pivot - Vector3.Transform(arm, Quaternion.CreateFromAxisAngle(_jawAxis, radians)), _up);
        var initial = At(0);
        if(Math.Abs(requested - initial) < .000001f) return (Quaternion.Identity, 0);

        // Find the nearest angle on the useful arc. Stop if the hinge stops opening
        // further in this direction, then let the lip bones provide the remainder.
        var direction = MathF.Sign(requested - initial);
        var start = 0f;
        var end = 0f;
        var last = initial;
        for(var step = 1; step <= 12; step++)
        {
            var angle = direction * (step / 12f);
            var gap = At(angle);
            if(direction * (gap - last) <= 0) break;
            start = end;
            end = angle;
            last = gap;
            if(direction * (gap - requested) >= 0)
            {
                for(var i = 0; i < 14; i++)
                {
                    var middle = (start + end) * .5f;
                    if(direction * (At(middle) - requested) < 0) start = middle;
                    else end = middle;
                }
                break;
            }
        }
        return (Quaternion.CreateFromAxisAngle(_jawAxis, end), requested - At(end));
    }

    private void AdjustLip(ref Transform t, string name, Vector3 reference, FaceControlValues controls, float bite)
    {
        var x = Vector3.Dot(reference - _mouth, _left);
        var side = Side(name);
        var cornerWeight = Math.Clamp(MathF.Abs(x) / (_width * .48f), 0, 1);
        var smile = controls.Get(FaceControl.MouthCorners, name);
        var curve = controls.Get(FaceControl.LipCurve, name);
        if(curve != 0)
            t.Position += _up * (_width * .042f * curve * MathF.Cos(MathF.Tau * cornerWeight));
        var pucker = controls.Get(FaceControl.Pucker, name);
        t.Position += _width * cornerWeight * smile * (.075f * _up + .025f * side * _left)
            + pucker * (_width * .08f * _forward - .15f * x * _left);

        var upper = IsUpperLip(name);
        var lower = IsLowerLip(name);
        if(upper || lower)
        {
            var lift = controls.Get(upper ? FaceControl.UpperLip : FaceControl.LowerLip, name);
            var roll = controls.Get(upper ? FaceControl.UpperLipRoll : FaceControl.LowerLipRoll, name);
            t.Position += _up * (_width * .045f * lift);
            if(roll != 0)
            {
                t.Position += _width * roll * ((upper ? -.014f : .014f) * _up - .03f * _forward);
                t.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(_left, (upper ? 1 : -1) * roll * .17f) * t.Rotation);
            }
        }

        if(bite == 0 || side == 0 || side == MathF.Sign(bite)) return;
        var amount = MathF.Abs(bite);
        if(lower)
        {
            var weight = 1f - .45f * cornerWeight;
            t.Position += _width * amount * weight * (.105f * _up - .085f * _forward);
            t.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(_left, -.38f * amount * weight) * t.Rotation);
        }
        t.Position += _width * amount * cornerWeight * (.037f * _up - .025f * side * _left);
    }

    private static int Side(string name) => name.EndsWith("_l", StringComparison.Ordinal) ? 1
        : name.EndsWith("_r", StringComparison.Ordinal) ? -1 : 0;
    private static bool IsPaired(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal) && Side(name) != 0;
    private static bool IsLip(string n) => IsUpperLip(n) || IsLowerLip(n) || IsPaired(n, "j_f_lip_");
    private static bool IsUpperLip(string n) => n.StartsWith("j_f_ulip_", StringComparison.Ordinal)
        || n.StartsWith("j_f_umlip_", StringComparison.Ordinal) || n.StartsWith("j_f_uslip_", StringComparison.Ordinal);
    private static bool IsLowerLip(string n) => n.StartsWith("j_f_dlip_", StringComparison.Ordinal)
        || n.StartsWith("j_f_dmlip_", StringComparison.Ordinal) || n.StartsWith("j_f_dslip_", StringComparison.Ordinal);
    private static bool IsUpperLid(string n) => IsPaired(n, "j_f_mabup_") || IsPaired(n, "j_f_umab_") || IsPaired(n, "j_f_mab_");
    private static bool IsLowerLid(string n) => IsPaired(n, "j_f_mabdn_") || IsPaired(n, "j_f_dmab_");
    private static bool EyeCorner(string n, string region) => (IsUpperLid(n) || IsLowerLid(n)) && n.Contains(region, StringComparison.Ordinal);
    private static bool IsInnerBrow(string n) => IsPaired(n, "j_f_miken_") || IsPaired(n, "j_f_dmiken_");
    private static bool IsBrow(string n) => IsInnerBrow(n) || IsPaired(n, "j_f_mmayu_") || IsPaired(n, "j_f_mayu_");
    private static bool IsCheek(string n) => IsPaired(n, "j_f_hoho_") || IsPaired(n, "j_f_dhoho_") || IsPaired(n, "j_f_shoho_");
    private static bool IsNoseSide(string n) => IsPaired(n, "j_f_hana_");
    private static int TongueSegment(string name) => name switch
    {
        "j_f_bero_01" => 1,
        "j_f_bero_02" => 2,
        "j_f_bero_03" => 3,
        _ => 0,
    };
    private static Transform RelativeToHead(Transform transform, Vector3 origin, Matrix4x4 inverseRotation)
    {
        transform.Position -= origin;
        return Rebase(transform, inverseRotation);
    }

    private static Matrix4x4 HeadRotation(Transform head)
        => Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(head.Rotation));
    public static Matrix4x4 HeadFrame(Transform head)
        => HeadRotation(head) * Matrix4x4.CreateTranslation(head.Position);
    public static Transform Rebase(Transform transform, Matrix4x4 frame)
    {
        if(!TryRebase(transform, frame, out var result)) throw new ArgumentException("Invalid facial transform.");
        return result;
    }

    public static bool TryRebase(Transform transform, Matrix4x4 frame, out Transform result)
    {
        result = default;
        if(!Matrix4x4.Decompose(transform.ToMatrix() * frame, out var s, out var q, out var p)) return false;
        result = new() { Position = p, Rotation = q, Scale = s };
        return true;
    }
}
