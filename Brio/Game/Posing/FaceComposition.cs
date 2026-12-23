using Brio.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Brio.Game.Posing;

internal sealed record FaceRecipe(string Base, float Jaw = float.NaN, float Lids = float.NaN,
    float Cat = 0, float Corners = 0, float Asym = 0, float Pucker = 0, float Puff = 0, float Half = 0,
    float Tongue = 0, float Bend = 0, float Side = 0, float Up = 0, float Look = 0, float Cross = 0,
    float Lower = 0, float Upper = 0, float Bite = 0, float Brow = 0, bool AtTeeth = false)
{
    internal FaceControlValues Controls()
    {
        var v = new FaceControlValues();
        void Set(FaceControl control, float amount, float? right = null)
        {
            v.Left[(int)control] = amount;
            v.Right[(int)control] = right ?? amount;
        }
        // Tongue presets fit the jaw to the lip opening in head space below.
        Set(FaceControl.JawOpening, Tongue > 0 ? float.NaN : Jaw);
        Set(FaceControl.Eyelids, Lids);
        Set(FaceControl.MouthCorners, Corners + Asym, Corners - Asym);
        Set(FaceControl.LipCurve, Cat, Asym != 0 ? Cat * .35f : Cat);
        Set(FaceControl.Pucker, Pucker);
        Set(FaceControl.CheekVolume, Puff + Half, Puff);
        Set(FaceControl.GazeHeight, Up);
        Set(FaceControl.GazeSide, Look);
        Set(FaceControl.Convergence, Cross);
        Set(FaceControl.LowerLipRoll, Lower);
        Set(FaceControl.LowerLip, Lower * .45f);
        Set(FaceControl.UpperLipRoll, Upper);
        Set(FaceControl.UpperLip, -Upper * .45f);
        Set(FaceControl.LipBite, Bite);
        Set(FaceControl.BrowHeight, Brow, 0);
        return v;
    }
}

internal readonly record struct FaceJoint(string Name, int Parent, Transform Bind);
internal readonly record struct FaceChoice(FaceExpression Entry, int Frame, FaceRegion Region,
    bool Mirror = false, bool KeepGaze = false, float Strength = 1f)
{
    internal FaceRegion Part => Entry.Effective(Region);
    internal string Display => Entry.Frames > 1 ? $"{Entry.Label} · {Frame}" : Entry.Label;
}

internal static class FaceComposition
{
    internal static bool Includes(string name, FaceRegion part, bool keepGaze)
    {
        if(!name.StartsWith("j_f_", StringComparison.Ordinal) || name.StartsWith("j_f_noanim_", StringComparison.Ordinal))
            return false;
        var gaze = name.StartsWith("j_f_eye", StringComparison.Ordinal) || name.StartsWith("j_f_iris", StringComparison.Ordinal);
        if(keepGaze && gaze) return false;
        if(part == FaceRegion.Full) return true;
        var eyes = gaze || name.Contains("mab", StringComparison.Ordinal) || name.Contains("mayu", StringComparison.Ordinal)
            || name.Contains("miken", StringComparison.Ordinal) || name.Contains("memoto", StringComparison.Ordinal);
        if(part == FaceRegion.Eyes) return eyes;
        return name.Contains("lip_", StringComparison.Ordinal) || name.StartsWith("j_f_bero_", StringComparison.Ordinal)
            || name.StartsWith("j_f_haguki", StringComparison.Ordinal) || name is "j_f_ago" or "j_f_dago";
    }

    // PAP tracks contain local additive rotations about the parent, not
    // absolute animation poses. Resolve each node against this actor's bind pose.
    internal static Transform[] Compose(FaceJoint[] joints, Transform?[] sample)
    {
        if(joints.Length < sample.Length) throw new InvalidDataException();
        var result = new Transform[joints.Length];
        result[0] = new() { Rotation = Quaternion.Identity, Scale = Vector3.One };
        for(int i = 1; i < joints.Length; i++)
        {
            var (_, parent, local) = joints[i];
            if((uint)parent >= i) throw new InvalidDataException();
            if(i < sample.Length && sample[i] is { } d)
            {
                local.Position = Vector3.Transform(local.Position, d.Rotation) + d.Position;
                local.Rotation = Quaternion.Normalize(d.Rotation * local.Rotation);
                local.Scale *= d.Scale;
            }
            var p = result[parent];
            result[i] = new()
            {
                Position = p.Position + Vector3.Transform(p.Scale * local.Position, p.Rotation),
                Rotation = Quaternion.Normalize(p.Rotation * local.Rotation),
                Scale = p.Scale * local.Scale
            };
        }
        return result;
    }

    internal static Dictionary<string, Transform> Create(FaceJoint[] joints, Transform?[] sample, FaceChoice choice)
    {
        var neutral = Compose(joints, []);
        var posed = Compose(joints, sample);
        var head = neutral[0];
        BonePoseInfoId Id(int i) => new(joints[i].Name, 1, PoseInfoSlot.Character);
        var bones = Enumerable.Range(1, joints.Length - 1)
            .Where(i => Includes(joints[i].Name, FaceRegion.Full, false))
            .Select(i => new FaceRigBone(Id(i), Id(joints[i].Parent), posed[i], neutral[i])).ToArray();
        var result = choice.Entry.Recipe is { } recipe
            ? new FacePoseSolver(head, bones).Solve(recipe.Controls())
            : bones.ToDictionary(b => b.Id, b => b.Transform);
        var rest = bones.ToDictionary(b => b.Id, b => b.Neutral!.Value);
        var mouthAmount = choice.Strength;
        var tonguePose = choice.Part != FaceRegion.Eyes && choice.Entry.Recipe is { Tongue: > 0 } tongue
            && FitTongue(tongue, rest, result, choice.Strength, out mouthAmount);
        var axis = Vector3.Zero;
        if(choice.Mirror)
        {
            var leftEye = bones.First(x => x.Id.BoneName == "j_f_eye_l");
            var rightEye = bones.First(x => x.Id.BoneName == "j_f_eye_r");
            axis = Vector3.Normalize(rest[leftEye.Id].Position - rest[rightEye.Id].Position);
        }
        var output = new Dictionary<string, Transform>(StringComparer.Ordinal);
        foreach(var (id, original) in rest)
        {
            var name = id.BoneName;
            if(!Includes(name, choice.Part, choice.KeepGaze)) continue;
            var desired = result[id];
            if(choice.Mirror)
            {
                var other = id.GetMirrorBone() ?? id;
                if(!rest.TryGetValue(other, out var src)) continue;
                // Reflect the displacement, preserving asymmetric bind positions.
                var mirrored = result[other];
                desired.Position = original.Position + Vector3.Reflect(mirrored.Position - src.Position, axis);
                var q = mirrored.Rotation * Quaternion.Conjugate(src.Rotation);
                var reflected = -Vector3.Reflect(new(q.X, q.Y, q.Z), axis);
                desired.Rotation = Quaternion.Normalize(new Quaternion(reflected, q.W) * original.Rotation);
                desired.Scale = mirrored.Scale;
            }
            var amount = choice.Strength;
            if(tonguePose && Includes(name, FaceRegion.Mouth, false))
                amount = name is "j_f_bero_02" or "j_f_bero_03" ? 1f : mouthAmount;
            output.Add(name, original.Lerp(desired, amount));
        }
        return output;
    }

    // The tongue mesh projects past its last joint. Aim the whole chain through
    // the opening first, then turn its tip outside the lips. All distances are
    // relative to this face, independent of the actor's world transform.
    private static bool FitTongue(FaceRecipe recipe, Dictionary<BonePoseInfoId, Transform> rest,
        Dictionary<BonePoseInfoId, Transform> pose, float amount, out float mouthAmount)
    {
        mouthAmount = amount;
        static BonePoseInfoId Id(string name) => new(name, 1, PoseInfoSlot.Character);
        var root = Id("j_f_bero_01");
        var mid = Id("j_f_bero_02");
        var tip = Id("j_f_bero_03");
        var jaw = Id("j_f_ago");
        var ul = Id("j_f_ulip_02_l"); var ur = Id("j_f_ulip_02_r");
        var dl = Id("j_f_dlip_02_l"); var dr = Id("j_f_dlip_02_r");
        if(!rest.ContainsKey(root) || !rest.ContainsKey(mid) || !rest.ContainsKey(tip) || !rest.ContainsKey(jaw)
            || !rest.ContainsKey(ul) || !rest.ContainsKey(ur) || !rest.ContainsKey(dl) || !rest.ContainsKey(dr))
            return false;

        var eyes = rest[Id("j_f_eye_l")].Position - rest[Id("j_f_eye_r")].Position;
        var left = Vector3.Normalize(eyes);
        var segment = rest[tip].Position - rest[mid].Position;
        segment -= left * Vector3.Dot(segment, left);
        if(segment.LengthSquared() < .00000001f) return false;
        var length = Math.Clamp(segment.Length(), eyes.Length() * .23f, eyes.Length() * .32f);
        var forward = Vector3.Normalize(segment);
        var up = Vector3.Normalize(Vector3.Cross(forward, left));
        var upper = (pose[ul].Position + pose[ur].Position) * .5f;
        var lower = (pose[dl].Position + pose[dr].Position) * .5f;
        var closed = (rest[ul].Position + rest[ur].Position - rest[dl].Position - rest[dr].Position) * .5f;
        // Measure the extra gap above the closed-lip bind distance. The two
        // lip joints are already separated even when the lips touch.
        var gap = length * (.69f + recipe.Jaw * .77f);
        var pivot = pose[jaw].Position;
        var arm = lower - pivot;
        var y = Vector3.Dot(arm, up);
        var z = Vector3.Dot(arm, forward);
        var targetY = Vector3.Dot(upper - closed - pivot, up) - gap;
        var radius = MathF.Sqrt(y * y + z * z);
        if(radius < length || z <= 0) return false;
        var angle = MathF.Atan2(y, z) - MathF.Asin(Math.Clamp(targetY / radius, -1, 1));
        var turn = Quaternion.CreateFromAxisAngle(left, Math.Clamp(angle, -.5f, .5f));
        foreach(var id in pose.Keys)
        {
            var name = id.BoneName;
            if(id != jaw && id != root && name is not ("j_f_dago" or "j_f_hagukidn")
                && !(name.StartsWith("j_f_d", StringComparison.Ordinal) && name.Contains("lip_", StringComparison.Ordinal))) continue;
            var bone = pose[id];
            bone.Position = pivot + Vector3.Transform(bone.Position - pivot, turn);
            bone.Rotation = Quaternion.Normalize(turn * bone.Rotation);
            pose[id] = bone;
        }

        var opening = upper - up * ((Vector3.Dot(closed, up) + gap) * .5f);
        var teeth = recipe.AtTeeth;
        var reach = teeth ? -1.4f : (recipe.Tongue - .78f) * 1.75f;
        var bend = recipe.Bend;
        var side = -recipe.Side;
        // At partial strength open the jaw before extending, and curl only
        // once the tip has cleared the teeth.
        var open = mouthAmount = Math.Min(1, amount * 2);
        var extend = Math.Clamp((amount - .30f) / .70f, 0, 1);
        var curlAmount = Math.Clamp((amount - .7f) / .3f, 0, 1);
        var tuck = Math.Max(0, 1 - Math.Abs(amount * 4 - 1));
        var direction = (bend * up + side * left) * curlAmount;
        if(!teeth && bend > .5f) reach = Math.Max(reach, .26f);
        if(!teeth && bend < -.35f) reach = Math.Max(reach, -.14f);
        var lift = .115f - .72f * Math.Max(bend - .88f, 0) * curlAmount;
        var endpoint = opening + length * (reach * forward + lift * up + (teeth ? .22f : .08f) * direction);
        var middle = Vector3.Lerp(pose[root].Position, endpoint, .56f);
        middle += up * (Vector3.Dot(opening - middle, up) + length * .15f);
        Place(mid, middle, 0, .66f);
        Place(tip, endpoint, teeth ? .09f : .87f, .71f);
        return true;

        void Place(BonePoseInfoId id, Vector3 position, float curl, float width)
        {
            var bone = rest[id];
            var offset = position - bone.Position;
            bone.Position += offset * open + forward * (Vector3.Dot(offset, forward) * (extend - open))
                + length * tuck * (.085f * up - .28f * forward);
            var axis = Vector3.Cross(forward, direction);
            if(axis.LengthSquared() > .000001f)
                bone.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), curl * axis.Length()) * bone.Rotation);
            // Local X runs along the tongue, Y is thickness and Z is width.
            bone.Scale *= Vector3.Lerp(Vector3.One, new Vector3(1, .66f, width), open);
            pose[id] = bone;
        }
    }
}
