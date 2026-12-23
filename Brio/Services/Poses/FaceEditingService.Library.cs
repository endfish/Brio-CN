using Brio.Core;
using Brio.Capabilities.Posing;
using Brio.Game.Posing;
using Brio.Game.Posing.Skeletons;
using Brio.IPC;
using Dalamud.Plugin.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Brio.Services.Poses;

public sealed partial class FaceEditingService
{
    private ConditionalWeakTable<Skeleton, FaceSession>? _faceSessions;
    private LibraryRequest? _library;
    private sealed record LibraryRequest(FaceSession Session, FaceChoice Choice,
        Dictionary<string, Transform> HeadSpace, bool ContinueDrag);

    internal sealed record FaceState(FaceChoice? Eyes = null, FaceChoice? Mouth = null);
    internal sealed record HeldBone(Transform Local, BonePoseTransformInfo[] Stacks);
    internal sealed record FaceCheckpoint(FaceState State, Dictionary<BonePoseInfoId, BonePoseTransformInfo[]> Stacks,
        Dictionary<Bone, HeldBone> Held);

    internal sealed class FaceSession(Target target)
    {
        internal Target Target { get; } = target;
        internal int Revision { get; } = target.PoseInfo.FaceRevision;
        internal Dictionary<Bone, HeldBone> Held { get; set; } = [];
        internal Bone? Head { get; } = target.Skeleton.Bones.FirstOrDefault(b => b.Name == "j_kao");
        internal FaceState State { get; set; } = new();
        internal List<FaceCheckpoint> History { get; } = [];
        internal bool Failed { get; set; }
        private FaceExpression? _last;
        private FaceAnimation? _animation;
        private FaceExpression[]? _available;

        internal FaceExpression[] Available => _available ??= GetAvailable();

        private FaceExpression[] GetAvailable()
        {
            if(!Brio.TryGetService<IDataManager>(out var data)) return FaceCatalog.Entries;
            var directory = Target.Skeleton.Face!.Directory;
            var existing = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool HasFile(FaceExpression entry)
            {
                var path = entry.Recipe is { } recipe ? FaceCatalog.ByKey[recipe.Base].Path : entry.Path;
                if(!existing.TryGetValue(path, out var found))
                    existing[path] = found = data.FileExists(directory + path);
                return found;
            }
            return FaceCatalog.Entries.Concat(FaceCatalog.Variants).Where(HasFile).ToArray();
        }

        private FaceAnimation Load(FaceExpression source, IDataManager data)
        {
            var path = Target.Skeleton.Face!.Directory + source.Path;
            if(Brio.TryGetService<PenumbraModActionService>(out var mods))
            {
                try
                {
                    var resolved = mods.ResolveFacePath(Target.Capability.Actor.ObjectIndex, path);
                    if(!string.Equals(path, resolved, StringComparison.OrdinalIgnoreCase)
                        && resolved.EndsWith(".pap", StringComparison.OrdinalIgnoreCase))
                    {
                        if(Path.IsPathFullyQualified(resolved))
                        {
                            using var file = File.OpenRead(resolved);
                            if(file.Length is > 0 and <= 8_000_000)
                            {
                                var bytes = new byte[(int)file.Length];
                                file.ReadExactly(bytes);
                                return FaceAnimation.Read(bytes, source.Key);
                            }
                        }
                        else if(data.GetFile(resolved) is { } swap)
                            return FaceAnimation.Read(swap.Data, source.Key);
                    }
                }
                catch(Exception ex)
                {
                    Brio.Log.Debug(ex, "Cannot use face override for {Path}, using the game file", path);
                }
            }
            return FaceAnimation.Read(data.GetFile(path)?.Data ?? throw new FileNotFoundException(), source.Key);
        }

        internal Dictionary<string, Transform> Resolve(FaceChoice choice, IDataManager data, bool reuse)
        {
            var face = Target.Skeleton.Face ?? throw new InvalidDataException();
            var source = choice.Entry.Recipe is { } custom ? FaceCatalog.ByKey[custom.Base] : choice.Entry;
            if(!reuse || _last != source || _animation is null)
            {
                _animation = Load(source, data);
                _last = source;
            }
            // Keep the phase when a particular skeleton has a different take length.
            int pos = choice.Entry.Frames <= 1 ? 0 : (int)MathF.Round((choice.Frame - 1f) * (_animation.Frames - 1) / (choice.Entry.Frames - 1));
            return FaceComposition.Create(face.Joints, _animation.Sample(pos), choice);
        }

        internal void Remember(FaceChoice choice, bool continueDrag)
        {
            if(!continueDrag || History.Count == 0)
            {
                // Keep the first checkpoint for reset, then the 31 most recent steps.
                if(History.Count >= 32) History.RemoveAt(1);
                var stacks = new Dictionary<BonePoseInfoId, BonePoseTransformInfo[]>();
                foreach(var bone in Target.Skeleton.Bones)
                {
                    if(bone.PartialId != Target.Skeleton.Face!.Partial || !IsEditableFaceBone(bone)) continue;
                    var id = GetId(bone);
                    stacks[id] = Target.PoseInfo.GetPoseInfo(id).Stacks.ToArray();
                }
                History.Add(new(State, stacks, new(Held)));
            }
            State = choice.Part switch
            {
                FaceRegion.Eyes => State with { Eyes = choice },
                FaceRegion.Mouth => State with { Mouth = choice },
                _ => new(choice, choice)
            };
            Failed = false;
        }
    }

    internal FaceSession? CurrentFace()
    {
        if(GetTarget() is not { } target || target.Skeleton.Face is null) return null;
        _faceSessions ??= new();
        if(_faceSessions.TryGetValue(target.Skeleton, out var session))
        {
            if(session.Target == target && session.Revision == target.PoseInfo.FaceRevision) return session;
            _faceSessions.Remove(target.Skeleton);
        }
        var next = new FaceSession(target);
        _faceSessions.Add(target.Skeleton, next);
        return next;
    }

    internal bool Choose(FaceSession session, FaceChoice choice, bool continueDrag)
    {
        var target = session.Target;
        if(GetTarget() != target || target.Capability.SkeletonPosing.HasTransitiveActions
            || _stored is not null || _pendingValues is not null || !Brio.TryGetService<IDataManager>(out var data))
            return false;
        try
        {
            var desired = session.Resolve(choice, data, continueDrag);
            if(desired.Count == 0 || desired.Values.Any(t => !PoseGeometry.IsFinite(t))) throw new InvalidDataException();
            var merge = continueDrag && _library is not { ContinueDrag: false };
            End();
            _target = target;
            _library = new(session, choice, desired, merge);
            session.Failed = false;
            return true;
        }
        catch(Exception ex)
        {
            Brio.Log.Warning(ex, "Cannot sample {Clip} for {Face}", choice.Entry.Key, target.Skeleton.Face?.Directory ?? "");
            session.Failed = true;
            return false;
        }
    }

    private void ApplyLibrary(Target target, Transform head, LibraryRequest request, Func<Bone, Transform, bool> writeDelta)
    {
        if(request.Session.Revision != target.PoseInfo.FaceRevision) { RejectFrame(); return; }
        head.Rotation = Quaternion.Normalize(head.Rotation);
        var changes = new List<(Bone Bone, Transform Delta)>();
        foreach(var bone in target.Skeleton.Bones)
        {
            if(bone.Freeze || bone.PartialId != target.Skeleton.Face!.Partial || !IsEditableFaceBone(bone)
                || !request.HeadSpace.TryGetValue(bone.Name, out var pose)) continue;
            var delta = FaceDelta(pose, head, bone.LastRawTransform);
            if(!PoseGeometry.IsFinite(delta))
            {
                RejectFrame();
                return;
            }
            changes.Add((bone, delta));
        }
        if(changes.Count == 0) { RejectFrame(); return; }
        request.Session.Remember(request.Choice, request.ContinueDrag);
        foreach(var (bone, delta) in changes)
        {
            var id = GetId(bone);
            if(WriteDelta(target, bone, id, delta, writeDelta, includeScale: true) || delta.IsApproximatelySame(Transform.Identity))
                request.Session.Held[bone] = new(request.HeadSpace[bone.Name], target.PoseInfo.GetPoseInfo(id).Stacks.ToArray());
        }
        _library = null;
        _commit = _finishStored = true;
    }

    private static Transform FaceDelta(Transform local, Transform head, Transform current)
    {
        local.Position = head.Position + Vector3.Transform(local.Position, head.Rotation);
        local.Rotation = Quaternion.Normalize(head.Rotation * local.Rotation);
        // Both signs represent the same rotation. Keep the shortest delta so
        // otherwise identical samples don't write a sign flip every frame.
        if(Quaternion.Dot(current.Rotation, local.Rotation) < 0) local.Rotation = -local.Rotation;
        return local.CalculateDiff(current);
    }

    // Reapply only transient deviations (blink, lip sync, moving head) after the
    // normal skeleton pass. These corrections must never grow the pose stacks.
    private void HoldExpression(Skeleton skeleton, Func<Bone, Transform, bool> writeDelta)
    {
        if(_faceSessions == null || !_faceSessions.TryGetValue(skeleton, out var session)) return;
        var target = session.Target;
        if(!skeleton.IsValid || !_gpose.IsGPosing || target.PoseInfo.FaceRevision != session.Revision
            || !_entities.TryGetEntity(target.Capability.Entity.Id, out var entity) || !ReferenceEquals(entity, target.Capability.Entity)
            || !target.Capability.Entity.TryGetCapability<SkeletonPosingCapability>(out var posing)
            || posing.CharacterSkeleton != skeleton || posing.PoseInfo != target.PoseInfo)
        {
            _faceSessions.Remove(skeleton);
            return;
        }
        if(session.Held.Count == 0 || session.Head is not { } head || !PoseGeometry.IsFinite(head.LastRawTransform)) return;
        var root = head.LastRawTransform;
        root.Rotation = Quaternion.Normalize(root.Rotation);
        foreach(var (bone, held) in session.Held)
        {
            var stacks = target.PoseInfo.GetPoseInfo(bone).Stacks;
            if(bone.Freeze || !CollectionsMarshal.AsSpan(stacks).SequenceEqual(held.Stacks))
            {
                // An explicit bone edit or imported pose takes precedence.
                session.Held.Remove(bone);
                continue;
            }
            if(_target == target && _stored?.Bones.ContainsKey(bone.Name) == true)
            {
                session.Held.Remove(bone);
                continue;
            }
            if(_target == target && _library?.HeadSpace.ContainsKey(bone.Name) == true)
                continue;
            var delta = FaceDelta(held.Local, root, bone.LastRawTransform);
            if(PoseGeometry.IsFinite(delta) && !delta.IsApproximatelySame(Transform.Identity, .000005f))
                writeDelta(bone, delta);
        }
    }

    private void UpdateHeldBone(Target target, Bone bone, Transform head)
    {
        if(_faceSessions == null || !_faceSessions.TryGetValue(target.Skeleton, out var session) || !session.Held.ContainsKey(bone)
            || !Matrix4x4.Invert(FacePoseSolver.HeadFrame(head), out var inverse)
            || !FacePoseSolver.TryRebase(bone.LastRawTransform, inverse, out var local)) return;
        session.Held[bone] = new(local, target.PoseInfo.GetPoseInfo(bone).Stacks.ToArray());
    }

    internal void UndoExpression(FaceSession session, bool reset = false)
    {
        if(GetTarget() != session.Target || session.History.Count == 0 || session.Revision != session.Target.PoseInfo.FaceRevision) return;
        End();
        var target = session.Target;
        var index = reset ? 0 : session.History.Count - 1;
        var checkpoint = session.History[index];
        Snapshot(target.Capability);
        foreach(var (id, previous) in checkpoint.Stacks)
        {
            var stacks = target.PoseInfo.GetPoseInfo(id).Stacks;
            stacks.Clear();
            stacks.AddRange(previous);
        }
        session.State = checkpoint.State;
        session.Held = checkpoint.Held;
        session.History.RemoveRange(index, session.History.Count - index);
        session.Failed = false;
        Snapshot(target.Capability);
    }
}
