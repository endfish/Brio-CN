using Brio.Capabilities.Actor;
using Brio.Capabilities.Posing;
using Brio.Entities.Actor;
using Brio.Entities.Core;
using Brio.Files;
using Brio.Game.Actor.Appearance;
using Brio.Game.Actor.Extensions;
using Brio.Game.Actor.Interop;
using Brio.Game.Posing.Skeletons;
using Dalamud.Game.ClientState.Objects.Types;
using System;
using System.Collections.Generic;

namespace Brio.Game.Actor;

public partial class ActorSpawnService
{
    private readonly Dictionary<nint, PoseData> _pendingCopies = [];

    private unsafe void CopyWorldActor(ICharacter source)
    {
        // Read a single frame while the source is still valid. No world pointers survive this call.
        var pose = new PoseData();
        try
        {
            Capture(source.GetCharacterBase(), pose.Bones);
            Capture(source.GetWeaponCharacterBase(ActorEquipSlot.MainHand), pose.MainHand);
            Capture(source.GetWeaponCharacterBase(ActorEquipSlot.OffHand), pose.OffHand);
            Capture(source.GetWeaponCharacterBase(ActorEquipSlot.Prop), pose.Prop);
        }
        catch(Exception ex)
        {
            Brio.Log.Debug(ex, "World pose could only be read partially");
        }

        if(!CloneCharacter(source, out var copy, SpawnFlags.Default, disableSpawnCompanion: true))
            return;

        var address = copy.Address;
        var index = copy.ObjectIndex;
        _pendingCopies[address] = pose;
        _ = _framework.RunOnTick(() => ApplyWorldPose(index, address, pose, 180), delayTicks: 2);
    }

    private static unsafe void Capture(BrioCharacterBase* model, Dictionary<string, PoseData.Bone> target)
    {
        if(model == null || model->CharacterBase.Skeleton == null
            || model->CharacterBase.Skeleton->PartialSkeletons == null)
            return;
        using var skeleton = Skeleton.Create(model);
        if(skeleton is null || skeleton.RootBone is null)
            return;
        skeleton.UpdateCachedTransforms(CacheTypes.LastRawTransform);
        foreach(var bone in skeleton.Bones)
        {
            if(!bone.IsPartialRoot || bone.IsSkeletonRoot)
                target[bone.Name] = bone.LastRawTransform;
        }
    }

    private void ApplyWorldPose(ushort index, nint address, PoseData pose, int remaining)
    {
        if(!_pendingCopies.TryGetValue(address, out var pending) || pending != pose)
            return;

        if(!_gPoseService.IsGPosing || remaining <= 0 || _objectTable[index] is not ICharacter copy
            || copy.Address != address || !copy.IsValid())
        {
            _pendingCopies.Remove(address);
            return;
        }

        if(!_entityManager.TryGetEntity<ActorEntity>(new EntityId(copy), out var actor)
            || !actor.TryGetCapability<SkeletonPosingCapability>(out var posing)
            || posing.CharacterSkeleton is not { IsValid: true })
        {
            _ = _framework.RunOnTick(() => ApplyWorldPose(index, address, pose, remaining - 1), delayTicks: 1);
            return;
        }

        _pendingCopies.Remove(address);
        _entityManager.SetSelectedEntity(actor.Id);
        if(pose.Bones.Count == 0)
            return;

        if(actor.TryGetCapability<ActionTimelineCapability>(out var timeline))
            timeline.SetOverallSpeedOverride(0f);
        posing.ImportWorldPose(pose);
    }
}
