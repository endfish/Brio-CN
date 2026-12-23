using Brio.Game.Actor.Appearance;
using Brio.Resources;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using System;

namespace Brio.Game.Actor;

// Keep both dye channels and the visibility flags, including for empty hands.
public readonly record struct ActionProps(ulong MainHand, ulong OffHand, bool MainHidden = false, bool OffHidden = false)
{
    internal static ActionProps FromAppearance(in ActorAppearance appearance) => new(
        appearance.Weapons.MainHand.Value, appearance.Weapons.OffHand.Value,
        appearance.Runtime.IsMainHandHidden, appearance.Runtime.IsOffHandHidden);

    internal static ActionProps Parse(string pair)
    {
        static ulong Model(string value)
        {
            if(value == "-")
                return 0;
            var fields = value.Split('/');
            return new WeaponModelId
            {
                Id = ushort.Parse(fields[0]),
                Type = ushort.Parse(fields[1]),
                Variant = ushort.Parse(fields[2]),
            }.Value;
        }

        var hands = pair.Split('|');
        return new(Model(hands[0]), Model(hands[1]));
    }

    internal ActionProps Swap() => new(OffHand, MainHand, OffHidden, MainHidden);
}

// One custom pair per action. Trying another built-in choice must not erase it.
public sealed record ActionPropPreference(ActionProps? Custom, ActionProps? Selected)
{
    internal static ActionProps? Resolve(ActionTimelineMetadata action, ActionPropPreference? preference)
    {
        if(action.Npc is not { } npc)
            return null;
        if(preference?.Selected is { } choice && Array.IndexOf(npc.HandProps, choice) >= 0)
            return choice;
        return preference?.Custom ?? (npc.HandProps.Length == 0 ? null : npc.HandProps[0]);
    }
}

// The snapshots belong to the actor, never to the shared selector or the saved configuration.
internal sealed class ActionPropSession(ActionTimelineMetadata action, ActionProps original)
{
    public ActionTimelineMetadata Action { get; } = action;
    public ActionProps? Applied { get; private set; }
    private ActionProps _original = original;

    public void Apply(ActionProps current, ActionProps next)
    {
        if(Applied == null)
            _original = current;
        Applied = next;
    }

    public void Remember(ActionProps current) => Applied = current;

    public ActionProps Restore(ActionProps current)
    {
        if(Applied is not { } last)
            return current;

        Applied = null;
        // A gear edit made after playback wins, independently for each hand.
        var main = current.MainHand == last.MainHand && current.MainHidden == last.MainHidden;
        var off = current.OffHand == last.OffHand && current.OffHidden == last.OffHidden;
        return _original = new(
            main ? _original.MainHand : current.MainHand, off ? _original.OffHand : current.OffHand,
            main ? _original.MainHidden : current.MainHidden, off ? _original.OffHidden : current.OffHidden);
    }
}
