using Brio.Core;
using Brio.Game.Actor.Appearance;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Brio.Resources.Extra;

public class ModelDatabase
{
    private readonly MultiValueDictionary<ulong, ModelInfo> _modelLookupTable;
    private readonly List<ModelInfo> _modelsList;

    public ModelDatabase(ResourceProvider _resourceProvider, GameDataProvider gameDataProvider)
    {
        _modelLookupTable = new();
        _modelsList = [];

        // From Game
        foreach(var item in gameDataProvider.GetExcelSheet<Item>())
        {
            var slots = item.EquipSlotCategory.ValueNullable?.GetEquipSlots() ?? ActorEquipSlot.None;
            if(slots != ActorEquipSlot.None)
            {
                var modelInfo = new ModelInfo(item.ModelMain, item.RowId, item.Name.ToString(), item.Icon, slots, item);
                AddModel(modelInfo);

                if(item.ModelSub != 0)
                {
                    modelInfo = new ModelInfo(item.ModelSub, item.RowId, item.Name.ToString(), item.Icon, ActorEquipSlot.OffHand, item);
                    AddModel(modelInfo);
                }
            }
        }

        // A name can refer to many models. Keep alternate labels for a single model together.
        var props = _resourceProvider.GetResourceDocument<List<PropsFileEntry>>("Data.Props.json")
            .Concat(_resourceProvider.GetResourceDocument<List<PropsFileEntry>>("Data.AdditionalProps.json"));
        foreach(var group in props.GroupBy(entry => entry.ParseModel()))
        {
            var prop = new PropInfo(group.Key.Number,
                [.. group.Select(item => item.Name.Trim()).Distinct()],
                [.. group.Select(item => item.Description).OfType<string>().Where(d => d.Length > 0).Distinct()]);
            AddModel(new ModelInfo(group.Key.Value, 0, prop.Names[0], 0, ActorEquipSlot.Prop, null) { Prop = prop });
        }

        // Special
        var none = new ModelInfo(0, 0, "None", 0, ActorEquipSlot.All, null);
        AddModel(none);

        var smallclothes = new ModelInfo(SpecialAppearances.Smallclothes.Value, 0, "Smallclothes", 0, ActorEquipSlot.AllButWeapons, null);
        AddModel(smallclothes);
    }

    public ModelInfo? GetModelById(ulong modelId, ActorEquipSlot slot)
    {
        if(_modelLookupTable.TryGetValues(modelId & 0x00FFFFFFFFFFFFFF, out var values))
            return values.FirstOrDefault(x => x != null && (x.Slots & slot) != 0, null);

        return null;
    }

    // Weapon model IDs contain the dye ID in them (Stain0 specifcally). Mask it out.
    public ModelInfo? GetModelById(WeaponModelId modelId, ActorEquipSlot slot) => GetModelById(modelId.Value & 0x0000FFFFFFFFFFFF, slot);
    public ModelInfo? GetModelById(EquipmentModelId modelId, ActorEquipSlot slot) => GetModelById((ulong)modelId.Value & 0x00FFFFFF, slot);

    public IEnumerable<ModelInfo> GetEquippableInSlots(ActorEquipSlot slots)
    {
        List<ModelInfo> models = [];
        foreach(var model in _modelsList)
        {
            if(model.Slots.HasFlag(slots))
                models.Add(model);
        }
        return models;
    }

    public IEnumerable<ModelInfo> GetAllGear() => _modelsList;

    private void AddModel(ModelInfo info)
    {
        _modelsList.Add(info);
        _modelLookupTable.Add(info.ModelId, info);
    }

    public record class ModelInfo(ulong ModelId, uint ItemId, string OriginalName, uint Icon, ActorEquipSlot Slots, Item? Item)
    {
        public PropInfo? Prop { get; init; }
        public string Name => Prop?.DisplayName ?? OriginalName;
    }

    private class PropsFileEntry
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string? Slot { get; set; }

        public (ulong Value, string Number) ParseModel()
        {
            var parts = Id.Split(',', StringSplitOptions.TrimEntries).Select(ushort.Parse).ToArray();
            return parts switch
            {
                [var id, var type, var variant] =>
                    (new WeaponModelId { Id = id, Type = type, Variant = variant }.Value, $"{id}/{type}/{variant}"),
                [var id, var variant] =>
                    (new EquipmentModelId { Id = id, Variant = checked((byte)variant) }.Value, $"{id}/{variant}"),
                _ => throw new FormatException($"Invalid prop model: {Id}"),
            };
        }
    }

}
