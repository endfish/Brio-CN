using Brio.Game.Actor.Appearance;
using Brio.Resources;
using Brio.Resources.Extra;
using Brio.UI.Controls.Stateless;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using System;
using System.Numerics;

namespace Brio.UI.Controls.Selectors;

public class GearSelector(string id) : Selector<ModelDatabase.ModelInfo>(id)
{
    protected override Vector2 MinimumListSize { get; } = new(300, 300);

    protected override float EntrySize => ImGui.GetTextLineHeight() * 3.2f;
    protected virtual Vector2 IconSize => new(ImGui.GetTextLineHeight() * 3f);

    protected override SelectorFlags Flags => SelectorFlags.AllowSearch | SelectorFlags.ShowOptions | SelectorFlags.AdaptiveSizing;

    private ActorEquipSlot _allowedSlots = ActorEquipSlot.None;

    protected override void PopulateList()
    {
        var models = GameDataProvider.Instance.ModelDatabase.GetAllGear();
        AddItems(models);
    }

    public void SetGearSelect(ModelDatabase.ModelInfo? item, ActorEquipSlot slots)
    {
        _allowedSlots = slots;
        Select(item, true, true, true);
    }

    // The base selector otherwise pins the previous prop above unrelated search results.
    protected override bool IsItemSelected(ModelDatabase.ModelInfo item)
        => _allowedSlots != ActorEquipSlot.Prop && base.IsItemSelected(item);

    protected override bool Filter(ModelDatabase.ModelInfo item, string search)
    {
        if((_allowedSlots & item.Slots) == 0)
            return false;

        if(item.Prop is { } prop)
            return prop.Matches(search) || item.ModelId.ToString() == search.Trim();

        return $"{item.Name} {item.ModelId}".Contains(search, StringComparison.InvariantCultureIgnoreCase);
    }

    protected override int Compare(ModelDatabase.ModelInfo itemA, ModelDatabase.ModelInfo itemB)
    {
        if(itemA.ModelId == 0 && itemB.ModelId != 0)
            return -1;

        if(itemA.ModelId != 0 && itemB.ModelId == 0)
            return 1;

        if(itemA.Prop != null && itemB.Prop != null)
        {
            var order = StringComparer.InvariantCultureIgnoreCase.Compare(itemA.OriginalName, itemB.OriginalName);
            return order != 0 ? order : itemA.ModelId.CompareTo(itemB.ModelId);
        }

        if(!string.IsNullOrEmpty(itemA.Name) && string.IsNullOrEmpty(itemB.Name))
            return -1;

        if(string.IsNullOrEmpty(itemA.Name) && !string.IsNullOrEmpty(itemB.Name))
            return 1;

        return string.Compare(itemA.Name, itemB.Name, StringComparison.InvariantCultureIgnoreCase);
    }

    protected override void DrawItem(ModelDatabase.ModelInfo item, bool isHovered)
    {
        ImBrio.BorderedGameIcon("icon", item.Icon, _allowedSlots.GetEquipSlotFallback(), flags: ImGuiButtonFlags.None, size: IconSize);

        ImGui.SameLine();

        if(_allowedSlots == ActorEquipSlot.Prop)
        {
            if(item.Prop is { } prop)
                DrawProp(prop);
            else
                ImGui.TextUnformatted(Localize.Text(item.Name));
            return;
        }

        string modelId;

        if(_allowedSlots.HasFlag(ActorEquipSlot.MainHand) || _allowedSlots.HasFlag(ActorEquipSlot.OffHand))
        {
            WeaponModelId weaponModelId = new()
            {
                Value = item.ModelId
            };

            weaponModelId.Value = item.ModelId;
            modelId = $"{weaponModelId.Id}, {weaponModelId.Type}, {weaponModelId.Variant}";
        }
        else
        {
            EquipmentModelId equipmentModelId = new()
            {
                Value = (uint)item.ModelId
            };
            modelId = $"{equipmentModelId.Id}, {equipmentModelId.Variant}";
        }
        ImGui.Text($"{item.Name}\n{modelId}\n{item.Slots}");
    }

    private static void DrawProp(PropInfo prop)
    {
        using var group = ImRaii.Group();
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X - 1);
        var name = prop.DisplayName;
        if(ImGui.CalcTextSize(name).X > width && prop.LocalName is { } local)
        {
            ImBrio.TruncatedText(local, width);
            ImBrio.TruncatedText(prop.EnglishName, width);
        }
        else
        {
            ImBrio.TruncatedText(name, width);
            if(prop.Description is { } description && description != prop.LocalName && description != prop.EnglishName)
                ImBrio.TruncatedText(description, width);
        }
        ImBrio.TruncatedText(prop.NumberLabel, width);
    }

    protected override void DrawTooltip(ModelDatabase.ModelInfo item)
    {
        if(item.Prop is { } prop)
            ImGui.SetTooltip(string.Join('\n', prop.Details()));
    }

    internal static void DrawPropName(string name)
    {
        if(ImBrio.TruncatedText(name, ImGui.GetContentRegionAvail().X) && ImGui.IsItemHovered())
            ImGui.SetTooltip(name);
    }

}
