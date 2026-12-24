using Brio.Game.Actor.Appearance;
using Brio.Resources;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Brio.UI.Controls.Selectors;

internal sealed class MapNpcSelector
{
    private sealed record Entry(ENpcBase[] Variants, string Name, string Race, string Gender, string Top)
    {
        public string Details { get; } = Gender.Length == 0 ? Race : $"{Race} · {Gender}";
        public string Search { get; } = $"{Name} {Race}{Gender} {Top} {string.Join(" ", Variants.Select(v => v.RowId))}";
        public int Index { get; set; }
        public ENpcBase Npc => Variants[Index];
        public string Label => Variants.Length == 1 ? Name : $"{Name}  {Index + 1}/{Variants.Length}";
    }

    private readonly Task<MapNpcIndex[]> _maps = Task.Run(() =>
    {
        try { return MapNpcIndex.Build(GameDataProvider.Instance.GameData); }
        catch(Exception ex)
        {
            Brio.Log.Warning(ex, "Failed to index NPC locations");
            return [];
        }
    });
    private MapNpcIndex? _area;
    private Entry[] _entries = [];
    private Entry[] _matches = [];
    private string _mapSearch = string.Empty;
    private string _search = string.Empty;
    private string _language = string.Empty;
    private uint _selected;
    private bool _scrollTop;

    public ENpcBase? Draw()
    {
        var width = Math.Max(300 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X);
        if(!_maps.IsCompletedSuccessfully || _maps.Result.Length == 0)
        {
            ImGui.TextDisabled(Localize.Text(_maps.IsCompleted ? "No NPC locations found" : "Reading NPC locations…"));
            ImGui.Dummy(new Vector2(width, ImGui.GetTextLineHeight() * 12));
            return null;
        }

        var maps = _maps.Result;
        if(_area is null || _language != Localize.CurrentLanguage)
            SelectArea(_area ?? maps[0]);

        ImGui.SetNextItemWidth(width);
        if(ImGui.BeginCombo("###npc_map", _area!.Name, ImGuiComboFlags.HeightLarge))
        {
            if(ImGui.IsWindowAppearing())
                _mapSearch = string.Empty;
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("###map_find", Localize.Text("Find map or ID"), ref _mapSearch, 128);
            bool? group = null;
            foreach(var map in maps)
            {
                if(_mapSearch.Length > 0 && !map.Name.Contains(_mapSearch, StringComparison.OrdinalIgnoreCase)
                    && !map.Id.ToString().Contains(_mapSearch))
                    continue;
                if(group != map.City)
                {
                    group = map.City;
                    ImGui.TextDisabled(Localize.Text(map.City ? "Cities and hubs" : "Other maps"));
                }
                if(ImGui.Selectable($"{map.Name}  ·  {map.Id}###area_{map.Id}", map == _area))
                    SelectArea(map);
            }
            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(width);
        if(ImGui.InputTextWithHint("###npc_find", Localize.Text("NPC name, race, gender or top"), ref _search, 128))
            Filter();

        using var list = ImRaii.Child("###npc_by_map", new Vector2(width, ImGui.GetTextLineHeight() * 17), true);
        if(!list.Success)
            return null;
        if(_scrollTop)
        {
            ImGui.SetScrollY(0);
            _scrollTop = false;
        }
        if(_matches.Length == 0)
            ImGui.TextDisabled(Localize.Text("No matching NPCs"));

        var rowWidth = ImGui.GetContentRegionAvail().X;
        var line = ImGui.GetTextLineHeight();
        foreach(var entry in _matches)
        {
            var pos = ImGui.GetCursorScreenPos();
            if(ImGui.Selectable($"###map_npc_{entry.Variants[0].RowId}", _selected == entry.Npc.RowId,
                ImGuiSelectableFlags.DontClosePopups, new Vector2(0, line * 2.35f)))
            {
                if(_selected == entry.Npc.RowId && !uint.TryParse(_search, out _))
                    entry.Index = (entry.Index + 1) % entry.Variants.Length;
                _selected = entry.Npc.RowId;
                return entry.Npc;
            }
            if(!ImGui.IsItemVisible())
                continue;

            var draw = ImGui.GetWindowDrawList();
            var end = pos.X + rowWidth;
            var raceX = end - ImGui.CalcTextSize(entry.Details).X;
            draw.PushClipRect(pos, new Vector2(raceX - line * .35f, pos.Y + line), true);
            draw.AddText(pos, ImGui.GetColorU32(ImGuiCol.Text), entry.Label);
            draw.PopClipRect();
            draw.AddText(new Vector2(raceX, pos.Y), ImGui.GetColorU32(ImGuiCol.TextDisabled), entry.Details);
            draw.AddText(pos + new Vector2(0, line * 1.15f), ImGui.GetColorU32(ImGuiCol.TextDisabled), entry.Top);
            if(ImGui.IsItemHovered())
            {
                var hint = entry.Variants.Length > 1 ? "\n" + Localize.Text("Click again to cycle through looks") : "";
                ImGui.SetTooltip($"{entry.Label}  ·  {entry.Details}\n{entry.Top}\nNPC {entry.Npc.RowId}{hint}");
            }
        }
        return null;
    }

    private void SelectArea(MapNpcIndex map)
    {
        var data = GameDataProvider.Instance;
        var names = data.GetExcelSheet<ENpcResident>();
        var sheet = data.GetExcelSheet<ENpcBase>();
        var unique = new HashSet<(string, int, string, string)>();
        var entries = new Dictionary<(string Name, string Race, string Gender, string Top), List<ENpcBase>>();
        foreach(var id in map.Residents)
        {
            var npc = sheet.GetRow(id);
            var name = names.GetRow(id).Singular.ToString().Trim();
            var look = ActorAppearance.FromENpc(npc);
            // This selector keeps the actor's hands. Don't list another copy just for a
            // different weapon, dye or quest phase. The full selector still has every ID.
            var gear = MemoryMarshal.Cast<ActorEquipment, EquipmentModelId>(MemoryMarshal.CreateSpan(ref look.Equipment, 1));
            foreach(ref var item in gear)
                item.Value &= 0xFFFFFF;
            if(!unique.Add((name, look.ModelCharaId, Key(look.Customize), Key(look.Equipment))))
                continue;

            var race = npc.Race.ValueNullable?.Masculine.ToString();
            var gender = string.Empty;
            if(string.IsNullOrWhiteSpace(race))
                race = Localize.Text("Special model");
            else if(npc.Race.RowId != 0 && npc.Gender <= 1 && (npc.ModelChara.RowId == 0 || npc.ModelChara.ValueNullable?.Type == 1))
                gender = Localize.Text(npc.Gender == 0 ? "Male" : "Female");
            var top = look.Equipment.Top;
            var label = data.ModelDatabase.GetModelById(top, ActorEquipSlot.Body)?.Name;
            if(top.Id == 0)
                label = Localize.Text(look.ModelCharaId == 0 ? "No top" : "Special model");
            else if(label == "Smallclothes")
                label = Localize.Text("NPC smallclothes");
            else if(string.IsNullOrWhiteSpace(label))
                label = Localize.Format("Top model {0}", $"{top.Id}-{top.Variant}");
            var title = (name, race, gender, label);
            if(!entries.TryGetValue(title, out var variants))
                entries[title] = variants = [];
            variants.Add(npc);
        }
        _area = map;
        _language = Localize.CurrentLanguage;
        _entries = entries.Select(e => new Entry([.. e.Value], e.Key.Name, e.Key.Race, e.Key.Gender, e.Key.Top))
            .OrderBy(e => e.Name).ThenBy(e => e.Race).ThenBy(e => e.Gender).ThenBy(e => e.Top).ToArray();
        _search = string.Empty;
        _selected = 0;
        Filter();
    }

    private static string Key<T>(T data) where T : unmanaged
        => Convert.ToHexString(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref data, 1)));

    private void Filter()
    {
        var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var male = Localize.Text("Male");
        var female = Localize.Text("Female");
        _matches = words.Length == 0 ? _entries : _entries.Where(e =>
            words.All(w => w.Equals(male, StringComparison.OrdinalIgnoreCase) || w.Equals(female, StringComparison.OrdinalIgnoreCase)
                ? w.Equals(e.Gender, StringComparison.OrdinalIgnoreCase)
                : e.Search.Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray();
        if(uint.TryParse(_search, out var id))
        {
            foreach(var entry in _matches)
            {
                var index = Array.FindIndex(entry.Variants, npc => npc.RowId == id);
                if(index >= 0)
                    entry.Index = index;
            }
        }
        _scrollTop = true;
    }
}
