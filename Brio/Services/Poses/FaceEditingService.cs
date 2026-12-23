using Brio.Capabilities.Actor;
using Brio.Capabilities.Posing;
using Brio.Core;
using Brio.Entities;
using Brio.Game.GPose;
using Brio.Game.Posing;
using Brio.Game.Posing.Skeletons;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static Brio.Game.Actor.ActionTimelineService;

namespace Brio.Services.Poses;

public sealed partial class FaceEditingService : IDisposable
{
    private readonly EntityManager _entities;
    private readonly GPoseService _gpose;
    private readonly SkeletonService _skeletons;
    private readonly HistoryService _history;
    private readonly Func<Bone, Transform, bool> _writeDelta;
    private readonly Dictionary<BonePoseInfoId, Transform> _offsets = [];
    private Dictionary<BonePoseInfoId, Bone> _bones = [];
    private Target? _target;
    private Bone? _head;
    private FaceControlValues? _pendingValues;
    private FaceControlValues? _inputStart;
    private StoredExpression? _stored;
    private int _sourceStamp;
    private bool _capture, _dirty, _commit, _finishStored, _hasUndoBaseline;

    public FacePoseSolver? Rig { get; private set; }
    public FaceControlValues Values { get; private set; } = new();
    public bool IsBound => Rig is not null && IsLive() && ReferenceEquals(_entities.SelectedEntity, _target!.Value.Capability.Entity);
    internal bool HasPendingEdit => _capture || _pendingValues is not null || _stored is not null || _library is not null;
    internal bool IsPendingFor(PosingCapability capability) => _target?.Capability == capability && HasPendingEdit;
    internal bool CaptureFailed { get; private set; }
    internal int ReferenceRevision { get; private set; }

    internal FacePoseSolver.Openings ReadOpenings()
        => Rig is { } rig && _head is { } head && PoseGeometry.IsFinite(head.LastTransform)
            ? rig.MeasureOpenings(head.LastTransform, id => _bones[id].LastTransform)
            : default;

    internal void PrepareReference(Target target)
    {
        if(Rig is null && !HasPendingEdit && !CaptureFailed)
        {
            _target = target;
            _capture = true;
        }
    }

    internal IEnumerable<(BonePoseInfoId Id, Transform Transform)> ReadPreview()
    {
        foreach(var (id, bone) in _bones) yield return (id, bone.LastTransform);
    }

    public FaceEditingService(EntityManager entities, GPoseService gpose, SkeletonService skeletons, HistoryService history)
    {
        _entities = entities;
        _gpose = gpose;
        _skeletons = skeletons;
        _history = history;
        _writeDelta = skeletons.ApplyFacialDelta;
        skeletons.CharacterPoseApplied += OnCharacterPoseApplied;
        skeletons.SkeletonUpdateEnd += OnUpdateEnd;
        gpose.OnGPoseStateChange += OnGPose;
    }

    internal readonly record struct Target(PosingCapability Capability, Skeleton Skeleton, PoseInfo PoseInfo);
    private sealed record StoredExpression(Dictionary<string, Transform> Bones, Transform? Head, bool ApplyPosition);

    internal Target? GetTarget()
    {
        if(!_gpose.IsGPosing || !_entities.TryGetCapabilityFromSelectedEntity<PosingCapability>(out var cap, considerParents: false)
            || !cap.Entity.TryGetCapability<SkeletonPosingCapability>(out var posing)
            || posing.CharacterSkeleton is not { IsValid: true } skeleton)
            return null;
        return new(cap, skeleton, posing.PoseInfo);
    }

    internal void RefreshReference(Target? selected)
    {
        if(_target is not { } target) return;
        if(selected != target || !IsLive())
            End();
        else if(Rig is not null && !HasPendingEdit
            && (target.Capability.SkeletonPosing.HasTransitiveActions || ReadSourceStamp(target) != _sourceStamp))
            End();
    }

    internal static IReadOnlySet<FaceControl> DetectControls(Skeleton skeleton)
        => FacePoseSolver.DetectControls(skeleton.Bones.Where(IsEditableFaceBone).Select(b => b.Name));

    private static bool IsEditableFaceBone(Bone bone)
        => !bone.IsPartialRoot && bone.Name.StartsWith("j_f_", StringComparison.Ordinal) && bone.IsFaceBone;

    private static BonePoseInfoId GetId(Bone bone) => new(bone.Name, bone.PartialId, PoseInfoSlot.Character);

    public bool Capture()
    {
        if(GetTarget() is not { } target || _stored is not null || _library is not null) return false;
        End();
        _target = target;
        _capture = true;
        return true;
    }

    public void FreezeCurrentFrame()
    {
        if(GetTarget() is { } target && target.Capability.Actor.TryGetCapability<ActionTimelineCapability>(out var timeline))
            timeline.SetOverallSpeedOverride(0f);
    }

    public bool Apply(FaceControlValues values)
    {
        if(GetTarget() is not { } target || _stored is not null || _library is not null) return false;
        if(_target != target)
        {
            if(values.IsZero) return false;
            End();
            _target = target;
        }

        _inputStart ??= Values;
        Values = values.Copy();
        _pendingValues = Values;
        CaptureFailed = false;
        return true;
    }

    public bool ApplyStoredExpression(LibraryPoseDocument document)
    {
        if(GetTarget() is not { } target || target.Capability.SkeletonPosing.HasTransitiveActions
            || HasPendingEdit && _target == target)
            return false;
        var bones = new Dictionary<string, Transform>(StringComparer.Ordinal);
        foreach(var bone in target.Skeleton.Bones)
            if(!bone.IsPartialRoot && bone.IsFaceBone && PoseGeometry.IsFacialBone(bone.Name)
                && document.Bones.TryGetValue(bone.Name, out var transform) && PoseGeometry.IsFinite(transform))
                bones.TryAdd(bone.Name, transform);
        if(bones.Count == 0) return false;

        var hasAnchor = document.Bones.TryGetValue("j_kao", out var anchor) && PoseGeometry.IsFinite(anchor);
        var sourceHead = hasAnchor ? (Transform)anchor! : (Transform?)null;
        End();
        _target = target;
        _stored = new(bones, sourceHead,
            hasAnchor && bones.Values.Any(t => t.Position.LengthSquared() > 0.00000001f));
        return true;
    }

    private void OnCharacterPoseApplied(Skeleton skeleton) => ProcessComposedFace(skeleton, _writeDelta);

    internal void ProcessComposedFace(Skeleton skeleton, Func<Bone, Transform, bool> writeDelta)
    {
        HoldExpression(skeleton, writeDelta);
        if(!HasPendingEdit || _target is not { } target || !ReferenceEquals(target.Skeleton, skeleton))
            return;
        if(GetTarget() != target)
        {
            End();
            return;
        }

        // The animation, existing bone stacks and queued pose imports have all
        // been composed, including the connection between head and face partials.
        var head = skeleton.Bones.FirstOrDefault(b => b.Name == "j_kao");
        if(head is null || !PoseGeometry.IsFinite(head.LastRawTransform))
        {
            RejectFrame();
            return;
        }

        if(_library is { } request)
        {
            ApplyLibrary(target, head.LastRawTransform, request, writeDelta);
            return;
        }
        if(_stored is { } stored)
        {
            ApplyStored(target, head.LastRawTransform, stored, writeDelta);
            return;
        }

        var values = _pendingValues;
        if(Rig is not null && ReadSourceStamp(target) != _sourceStamp)
        {
            // If another editor changed the face between ImGui input and this
            // pass, keep only the movement made by that input on the new face.
            if(values is not null && !values.IsZero) values = values.Difference(_inputStart!);
            var commit = _commit;
            End();
            _target = target;
            _commit = commit;
        }
        if(Rig is null && !CaptureReference(target, head))
        {
            RejectFrame();
            return;
        }

        _pendingValues = _inputStart = null;
        _capture = CaptureFailed = false;
        if(values is null) return;
        Values = values;
        ApplySliders(target, values, writeDelta);
    }

    private bool CaptureReference(Target target, Bone head)
    {
        var neutralMatrices = new Dictionary<Bone, Matrix4x4?>();
        var editable = target.Skeleton.Bones.Where(IsEditableFaceBone).ToArray();
        var bones = editable
            .Select(b => new FaceRigBone(GetId(b), b.Parent is { } parent ? GetId(parent) : null,
                b.LastRawTransform, ReadNeutral(b, neutralMatrices))).ToArray();
        FacePoseSolver rig;
        try { rig = new(head.LastRawTransform, bones); }
        catch(ArgumentException) { return false; }

        _bones = editable.ToDictionary(GetId);
        _head = head;
        Rig = rig;
        _sourceStamp = ReadSourceStamp(target);
        return true;
    }

    private static Transform? ReadNeutral(Bone bone, Dictionary<Bone, Matrix4x4?> cache)
    {
        if(GetNeutralMatrix(bone, cache) is not { } matrix
            || !Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var position))
            return null;
        return new Transform { Position = position, Rotation = rotation, Scale = scale };
    }

    private static unsafe Matrix4x4? GetNeutralMatrix(Bone bone, Dictionary<Bone, Matrix4x4?> cache)
    {
        if(bone.Name == "j_kao") return Matrix4x4.Identity;
        if(cache.TryGetValue(bone, out var cached)) return cached;
        // A separate face partial connects to the head; the game anchors its
        // root to that parent rather than applying the root's own local pose.
        cache[bone] = null;
        if(bone.Parent is not { } parent || GetNeutralMatrix(parent, cache) is not { } parentMatrix) return null;
        if(bone.IsPartialRoot) return cache[bone] = parentMatrix;
        var pose = bone.Partial.GetBestPose();
        if(pose == null || pose->Skeleton == null || pose->Skeleton->ReferencePose.Data == null
            || (uint)bone.Index >= (uint)pose->Skeleton->ReferencePose.Length)
            return null;
        Transform local = pose->Skeleton->ReferencePose[bone.Index];
        return PoseGeometry.IsFinite(local) ? cache[bone] = local.ToMatrix() * parentMatrix : null;
    }

    private void ApplySliders(Target target, FaceControlValues values, Func<Bone, Transform, bool> writeDelta)
    {
        // Reconstruct the composed frame before this editor's offsets.
        // Solving against that frame keeps animation and other face edits underneath.
        var baseline = new Dictionary<BonePoseInfoId, Transform>(_bones.Count);
        foreach(var (id, bone) in _bones)
        {
            var transform = bone.LastRawTransform;
            if(_offsets.TryGetValue(id, out var previous)) transform += previous.Inverted();
            if(!PoseGeometry.IsFinite(transform)) return;
            baseline.Add(id, transform);
        }

        var solved = Rig!.Solve(values, _head!.LastRawTransform, baseline);
        foreach(var (id, bone) in _bones)
        {
            if(bone.Freeze) continue;
            var previous = _offsets.GetValueOrDefault(id, Transform.Identity);
            var desired = solved[id].CalculateDiff(baseline[id]);
            desired.Filter(TransformComponents.Position | TransformComponents.Rotation);
            var delta = desired.CalculateDiff(previous);
            if(WriteDelta(target, bone, id, delta, writeDelta))
            {
                UpdateHeldBone(target, bone, _head.LastRawTransform);
                if(desired.IsApproximatelySame(Transform.Identity)) _offsets.Remove(id);
                else _offsets[id] = desired;
            }
        }

        _sourceStamp = ReadSourceStamp(target);
    }

    private void ApplyStored(Target target, Transform head, StoredExpression stored, Func<Bone, Transform, bool> writeDelta)
    {
        var source = stored.Head ?? head;
        if(!Matrix4x4.Invert(FacePoseSolver.HeadFrame(source), out var inverse))
        {
            RejectFrame();
            return;
        }
        var frame = inverse * FacePoseSolver.HeadFrame(head);
        foreach(var bone in target.Skeleton.Bones)
        {
            if(bone.Freeze || bone.IsPartialRoot || !bone.IsFaceBone || !stored.Bones.TryGetValue(bone.Name, out var saved)
                || !FacePoseSolver.TryRebase(saved, frame, out var desired))
                continue;
            var current = bone.LastRawTransform;
            if(!stored.ApplyPosition) desired.Position = current.Position;
            WriteDelta(target, bone, GetId(bone), desired.CalculateDiff(current), writeDelta);
        }
        _stored = null;
        _commit = _finishStored = true;
    }

    private bool WriteDelta(Target target, Bone bone, BonePoseInfoId id, Transform delta, Func<Bone, Transform, bool> writeDelta, bool includeScale = false)
    {
        if(!includeScale) delta.Filter(TransformComponents.Position | TransformComponents.Rotation);
        if(!PoseGeometry.IsFinite(delta) || delta.IsApproximatelySame(Transform.Identity)) return false;
        if(!_hasUndoBaseline)
        {
            Snapshot(target.Capability);
            _hasUndoBaseline = true;
        }
        if(!writeDelta(bone, delta)) return false;
        MergeDelta(target.PoseInfo.GetPoseInfo(id), delta);
        _dirty = true;
        return true;
    }

    private static void MergeDelta(BonePoseInfo info, Transform delta)
    {
        var stacks = info.Stacks;
        if(stacks.Count > 0 && stacks[^1].PropagateComponents == TransformComponents.None && stacks[^1].IKInfo.Equals(BoneIKInfo.Disabled))
        {
            var combined = stacks[^1].Transform + delta;
            if(combined.IsApproximatelySame(Transform.Identity)) stacks.RemoveAt(stacks.Count - 1);
            else stacks[^1] = stacks[^1] with { Transform = combined };
        }
        else
            stacks.Add(new(TransformComponents.None, BoneIKInfo.Disabled, delta));
    }

    private int ReadSourceStamp(Target target)
    {
        var hash = new HashCode();
        if(target.Capability.Actor.TryGetCapability<ActionTimelineCapability>(out var timeline))
        {
            Span<ushort> slots = stackalloc ushort[14];
            if(timeline.TryReadActiveTimelineIds(slots))
            {
                hash.Add(slots[(int)ActionTimelineSlots.Base]);
                hash.Add(slots[(int)ActionTimelineSlots.Facial]);
                hash.Add(slots[(int)ActionTimelineSlots.Lips]);
            }
            hash.Add(timeline.LipsOverride);
        }
        foreach(var (id, bone) in _bones)
        {
            var stacks = target.PoseInfo.GetPoseInfo(id).Stacks;
            hash.Add(bone.Freeze);
            hash.Add(stacks.Count);
            foreach(var stack in stacks) hash.Add(stack);
        }
        return hash.ToHashCode();
    }

    private void RejectFrame()
    {
        if(_library is { } request) request.Session.Failed = true;
        _library = null;
        _capture = false;
        Values = _inputStart ?? Values;
        _pendingValues = _inputStart = null;
        _stored = null;
        CaptureFailed = true;
    }

    private void Snapshot(PosingCapability cap)
        => _history.Snapshot(cap.Entity.Id, cap, new PosingCapability.PoseStack(cap.SkeletonPosing.PoseInfo.Clone(), cap.ModelPosing.Transform));

    public void Commit() => _commit = true;

    private void OnUpdateEnd()
    {
        if(_target is { } target && GetTarget() != target)
        {
            End();
            return;
        }
        if(!_commit || HasPendingEdit || !IsLive()) return;
        _commit = false;
        if(_dirty)
        {
            _dirty = false;
            Snapshot(_target!.Value.Capability);
        }
        if(_finishStored) End();
    }

    private bool IsLive() => _gpose.IsGPosing && _target is { } target && target.Skeleton.IsValid
        && _entities.TryGetEntity(target.Capability.Entity.Id, out var entity) && ReferenceEquals(entity, target.Capability.Entity)
        && entity.TryGetCapability<SkeletonPosingCapability>(out var posing)
        && ReferenceEquals(posing.CharacterSkeleton, target.Skeleton) && ReferenceEquals(posing.PoseInfo, target.PoseInfo);

    public void End()
    {
        if(_dirty && IsLive()) Snapshot(_target!.Value.Capability);
        if(_target is not null) ReferenceRevision++;
        _target = null;
        _head = null;
        _bones = [];
        _library = null;
        _offsets.Clear();
        _pendingValues = _inputStart = null;
        _stored = null;
        Rig = null;
        Values = new();
        _capture = _dirty = _commit = _finishStored = _hasUndoBaseline = CaptureFailed = false;
    }

    private void OnGPose(bool active)
    {
        if(!active)
        {
            End();
            _faceSessions?.Clear();
        }
    }

    public void Dispose()
    {
        End();
        _skeletons.CharacterPoseApplied -= OnCharacterPoseApplied;
        _skeletons.SkeletonUpdateEnd -= OnUpdateEnd;
        _gpose.OnGPoseStateChange -= OnGPose;
    }
}
