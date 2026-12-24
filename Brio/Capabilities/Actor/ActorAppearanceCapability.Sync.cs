using Brio.Game.Actor;
using Brio.Game.Actor.Appearance;
using Brio.Game.Actor.Extensions;
using Brio.IPC;
using System.Threading.Tasks;

namespace Brio.Capabilities.Actor;

public partial class ActorAppearanceCapability
{
    private const AppearanceImportOptions SharedOptions = AppearanceImportOptions.Customize | AppearanceImportOptions.Equipment;
    private bool _synced;
    private ActionProps? _brioHands;
    private int _restoreVersion;

    private bool CanSync => Actor.IsAttached && UseGlamourerIntegration && _gposeService.IsGPosing && Character.IsGPose()
        && !HasMCDF && _glamourerService.SyncAppearance;

    private unsafe ActorAppearance ReadAppearance()
    {
        var result = _actorAppearanceService.GetActorAppearance(Character);
        if(!CanSync || result.ModelCharaId != 0)
            return result;

        // Glamourer can change the rendered human without changing the actor's base DrawData.
        // Read on demand, never echo external edits back to IPC from a redraw callback.
        var human = Character.GetHuman();
        if(human == null)
            return result;

        var visible = *(ActorCustomize*)&human->Human.Customize;
        if((byte)visible.BodyType != 1 || (byte)visible.Race is < 1 or > 8)
            return result;

        result.Customize = visible;
        var head = result.Equipment.Head;
        result.Equipment = *(ActorEquipment*)&human->Human.Head;
        if(result.Runtime.IsHatHidden && result.Equipment.Head.Id == 0)
            result.Equipment.Head = head;
        return result;
    }

    internal Task EditAppearance(ActorAppearance appearance, AppearanceImportOptions options, bool replace = false)
    {
        if(!CanSync || !IsHuman || !GlamourerAppearance.Supported(appearance))
            return SetAppearance(appearance, options, replace);

        var current = CurrentAppearance;
        if(!GlamourerAppearance.Supported(current))
            return SetAppearance(appearance, options, replace);
        _originalAppearance ??= current;
        _brioHands ??= ActionProps.FromAppearance(current);
        if(_glamourerService.TrySyncAppearance(Character, current, appearance, options, replace, out var applied))
        {
            _synced |= applied;
            if(options.HasFlag(AppearanceImportOptions.Equipment) && current.Facewear != appearance.Facewear)
                _actorAppearanceService.SetFacewear(Character, appearance.Facewear);
            options &= ~SharedOptions;
            replace = false;
        }

        // An unavailable or locked state can fall back to the native editor, but never unlock
        // or revert an unrelated Glamourer design as part of an edit.
        return ApplyAppearance(appearance, options, replace, false);
    }

    internal void RememberHands(ActionProps hands)
    {
        if(!_isResettingAppearance && CanSync)
            _brioHands = hands;
    }

    private void ScheduleHandsRestore()
    {
        if(_brioHands is null || _isResettingAppearance || !CanSync)
            return;

        var version = ++_restoreVersion;
        _ = _framework.RunOnTick(() =>
        {
            if(version != _restoreVersion || _brioHands is not { } hands || _isResettingAppearance
                || !Actor.IsAttached || !Character.IsValid() || Character.Address != Actor.ObjectAddress
                || !CanSync || !IsHuman)
                return;

            var current = ActorAppearanceService.GetHands(Character);
            if(current != hands)
                ActorAppearanceService.SetHands(Character, current, hands);
        }, delayTicks: 2);
    }
}
