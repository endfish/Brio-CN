using Brio.Game.Actor;
using System.Collections.Concurrent;

namespace Brio.Config;

public class TimelineConfiguration
{
    public bool AutoEquipNpcProps { get; set; } = true;
    public ConcurrentDictionary<string, ActionPropPreference> NpcProps { get; set; } = new();

    public double PlaybackFramesPerSecond { get; set; } = 60;
    public bool Loop { get; set; } = true;

    public bool OpenWithGPose { get; set; }

    public bool ShowInspector { get; set; } = true;
}
