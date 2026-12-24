using Brio.Config;
using Brio.Game.Actor;
using Brio.Resources;
using Dalamud.Game.ClientState.Objects.Types;
using System.Collections.Generic;
using static Brio.Game.Actor.ActionTimelineService;

namespace Brio.Capabilities.Actor;

public partial class ActionTimelineCapability
{
    private readonly ConfigurationService _config;
    internal ActionPropSession? PropSession { get; private set; }

    private void BeginActionProps(ushort timeline, ICharacter character)
    {
        if(!Brio.TryGetService<GameDataProvider>(out var data) || IsFacialTimeline(timeline)
            || (data.ActionTimelines.TryGetRow(timeline, out var row)
                && (ActionTimelineSlots)row.Slot is ActionTimelineSlots.Facial or ActionTimelineSlots.Lips))
            return;

        ReleaseWorldPose();
        if(!data.ActionTimelineMetadata.TryGet(timeline, out var action)
            || action.Npc == null || action.Key.Length == 0
            || GetAnimationContext() is not { } native || !CanEquipForAction(action, native))
        {
            EndActionProps();
            return;
        }

        var current = ActorAppearanceService.GetHands(character);
        // Carry the original hands across actions without briefly loading the old weapons.
        var baseline = PropSession?.Restore(current) ?? current;
        PropSession = new(action, baseline);
        var options = _config.Configuration.Timeline;
        var next = options.AutoEquipNpcProps
            ? ActionPropPreference.Resolve(action, options.NpcProps.GetValueOrDefault(action.PropKey)) : null;
        if(next is { } pair)
            PropSession.Apply(baseline, pair);
        if((next ?? baseline) != current)
            SetPropHands(character, current, next ?? baseline);
    }

    private bool CanEquipForAction(ActionTimelineMetadata action, ActionTimelineContext native)
    {
        // Some props (e.g. signal sticks) belong to specific non-human NPCs.
        if(action.Supports(native))
            return true;
        if(native.ModelKind != ActionTimelineModelKind.Human)
            return false;
        return !action.HasExactContexts
            || (_crossRaceAnimations.GetPlaybackContext(Actor.ObjectAddress) is { } playback && action.Supports(playback));
    }

    private void ApplyProps(ICharacter character, ActionProps current, ActionProps pair)
    {
        PropSession!.Apply(current, pair);
        if(pair != current)
            SetPropHands(character, current, pair);
    }

    private void SetPropHands(ICharacter character, ActionProps current, ActionProps pair)
    {
        if(Actor.TryGetCapability<ActorAppearanceCapability>(out var appearance))
            appearance.RememberHands(pair);
        ActorAppearanceService.SetHands(character, current, pair);
    }

    private bool TryGetPropActor(out ICharacter character)
        => TryGetLiveCharacter(out character) && !_drawObjectInvalidated && _gPoseService.IsGPosing
            && PropSession != null && GetAnimationContext() is { } native
            && (native.ModelKind == ActionTimelineModelKind.Human || PropSession.Action.Supports(native));

    internal ActionProps? CurrentProps => PropSession != null && TryGetPropActor(out var actor)
        ? ActorAppearanceService.GetHands(actor) : null;

    internal void RememberProps()
    {
        if(PropSession is not { } session || CurrentProps is not { } current)
            return;
        session.Remember(current);
        _config.Configuration.Timeline.NpcProps[session.Action.PropKey] = new(current, null);
        _config.Save();
    }

    internal void ChooseProps(ActionProps pair, bool custom = false)
    {
        if(PropSession is not { } session || !TryGetPropActor(out var actor))
            return;
        var key = session.Action.PropKey;
        var choices = _config.Configuration.Timeline.NpcProps;
        ApplyProps(actor, ActorAppearanceService.GetHands(actor), pair);
        choices[key] = custom ? new(pair, null) : new(choices.GetValueOrDefault(key)?.Custom, pair);
        _config.Save();
    }

    internal void ForgetProps()
    {
        if(PropSession is not { } session)
            return;
        _config.Configuration.Timeline.NpcProps.TryRemove(session.Action.PropKey, out _);
        _config.Save();
        RestoreProps();
    }

    internal void RestoreProps()
    {
        if(PropSession?.Applied == null || !TryGetPropActor(out var actor))
            return;
        var current = ActorAppearanceService.GetHands(actor);
        var restored = PropSession.Restore(current);
        if(restored != current)
            SetPropHands(actor, current, restored);
    }

    internal void SetAutoProps(bool enabled)
    {
        if(!enabled)
            RestoreProps();
        else if(PropSession is { } session && TryGetPropActor(out var actor)
            && ActionPropPreference.Resolve(session.Action, _config.Configuration.Timeline.NpcProps.GetValueOrDefault(session.Action.PropKey)) is { } pair)
            ApplyProps(actor, ActorAppearanceService.GetHands(actor), pair);
    }

    private void EndActionProps(bool restore = true)
    {
        if(restore)
            RestoreProps();
        PropSession = null;
    }
}
