using Brio.Capabilities.Actor;
using Brio.Game.Actor.Appearance;
using Brio.UI.Controls.Selectors;
using Brio.Game.Types;
using Brio.UI.Controls.Stateless;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Brio.UI.Controls.Editors;

public static class AppearanceEditorCommon
{
    // Helpers for color handling (Thank you Ny, from https://github.com/Ottermandias/Glamourer/blob/0a9693daea99f79c44b2a69e1bfb006573a721a0/Glamourer/Interop/Material/MaterialValueManager.cs#L43-L53)

    // TODO Move this to MathHelpers or something (Ken)
    private static Vector4 Square(Vector4 value) => new(Square(value.X), Square(value.Y), Square(value.Z), Square(value.W));
    private static Vector3 Square(Vector3 value) => new(Square(value.X), Square(value.Y), Square(value.Z));
    private static float Square(float value) => value < 0 ? -value * value : value * value;

    private static Vector4 Root(Vector4 value) => new(Root(value.X), Root(value.Y), Root(value.Z), Root(value.W));
    private static Vector3 Root(Vector3 value) => new(Root(value.X), Root(value.Y), Root(value.Z));
    private static float Root(float value) => value < 0 ? MathF.Sqrt(-value) : MathF.Sqrt(value);

    //

    private static readonly NpcSelector _globalNpcSelector = new("global_npc_selector");
    private static MapNpcSelector? _mapNpcs;
    private static bool _byMap;

    private static string CollectionLabel => global::Brio.Resources.Localize.Text("Collection");
    private static string DesignLabel => global::Brio.Resources.Localize.Text("Design");
    private static string ProfileLabel => global::Brio.Resources.Localize.Text("Profile");

    private static float _lableWidth => ImGui.CalcTextSize(CollectionLabel).X - (44 * ImGuiHelpers.GlobalScale) + 110;

    //

    private static string _search = "";

    private static bool _isCollectionsOpen = false;
    private static bool _isDesignsOpen = false;
    private static Dictionary<Guid, string>? _collections = [];
    private static List<IPCProfileDataTuple> _profiles = [];

    public static void DrawPenumbraCollectionSwitcher(ActorAppearanceCapability capability)
    {
        if(!capability.HasPenumbraIntegration)
            return;

        ImBrio.VerticalPadding(1);

        if(ImBrio.FontIconButton(FontAwesomeIcon.EarthOceania))
        {
            capability.PenumbraService.OpenPenumbra();
        }

        ImBrio.AttachToolTip(global::Brio.Resources.Localize.Text("Open Penumbra"));
        ImGui.SameLine();

        var currentCollection = capability.CurrentCollection;

        ImGui.SetNextItemWidth(_lableWidth * ImGuiHelpers.GlobalScale);

        var currentCollectionLabel = currentCollection == "Default"
            ? global::Brio.Resources.Localize.Text("Default")
            : currentCollection;
        using(var combo = ImRaii.Combo(CollectionLabel, currentCollectionLabel))
        {
            if(combo.Success)
            {
                if(_isCollectionsOpen is false)
                {
                    _isCollectionsOpen = true;
                    _collections = capability.PenumbraService.GetCollections();
                }

                if(ImGui.InputTextWithHint($"###search", global::Brio.Resources.Localize.Text("Search"), ref _search, 256))
                {
                    _collections = capability.PenumbraService.GetCollections();

                    _collections = _collections
                        ?.Where(collection => collection.Value.Contains(_search, StringComparison.OrdinalIgnoreCase))
                        .ToDictionary(collection => collection.Key, collection => collection.Value);
                }

                foreach(var collection in from col in _collections orderby col.Value ascending select col)
                {
                    bool isSelected = collection.Value.Equals(currentCollection);
                    if(ImGui.Selectable(collection.Value, isSelected))
                        capability.SetCollection(collection.Key);
                }
            }
            else if(_isCollectionsOpen)
            {
                _isCollectionsOpen = false;
                _collections = [];
                _search = "";
            }
        }

        ImBrio.AttachToolTip(global::Brio.Resources.Localize.Get("ui.actor.applyPenumbraCollection", "Apply Penumbra Collection."));

        ImGui.SameLine();

        if(ImBrio.FontIconButtonRight("actorappearancewidget_reset", FontAwesomeIcon.Undo, 1, global::Brio.Resources.Localize.Text("Reset Collection"), capability.IsCollectionOverridden))
            capability.ResetCollection();
    }

    public static void DrawGlamourerDesignSwitcher(ActorAppearanceCapability capability)
    {
        if(!capability.HasGlamourerIntegration)
            return;
        ImBrio.VerticalPadding(2);

        if(ImBrio.FontIconButton(FontAwesomeIcon.TheaterMasks))
        {
            capability.GlamourerService.OpenGlamourer();
        }

        ImBrio.AttachToolTip(global::Brio.Resources.Localize.Text("Open Glamourer"));
        ImGui.SameLine();

        var currentDesign = capability.CurrentDesign;

        ImGui.SetNextItemWidth(_lableWidth * ImGuiHelpers.GlobalScale);

        using(ImRaii.Disabled(capability.HasMCDF))
        using(var combo = ImRaii.Combo(DesignLabel, global::Brio.Resources.Localize.Text("Apply Design")))
        {
            if(combo.Success)
            {
                if(_isDesignsOpen == false)
                {
                    _isDesignsOpen = true;
                    _collections = capability.GlamourerService.GetDesignList();
                }

                if(ImGui.InputTextWithHint($"###search", global::Brio.Resources.Localize.Text("Search"), ref _search, 256))
                {
                    _collections = capability.GlamourerService.GetDesignList();

                    _collections = _collections
                        ?.Where(collection => collection.Value.Contains(_search, StringComparison.OrdinalIgnoreCase))
                        .ToDictionary(collection => collection.Key, collection => collection.Value);
                }

                if(_collections is not null)
                {
                    foreach(var collection in from col in _collections orderby col.Value ascending select col)
                    {
                        bool isSelected = collection.Value.Equals(currentDesign);
                        if(ImGui.Selectable(collection.Value, isSelected))
                        {
                            capability.CurrentDesign = (collection.Value, collection.Key);
                            capability.SetDesign(collection.Key);
                        }
                    }
                }
            }
            else if(_isDesignsOpen)
            {
                _isDesignsOpen = false;
                _collections = [];
                _search = "";
            }
        }

        if(capability.HasMCDF)
            ImBrio.AttachToolTip(global::Brio.Resources.Localize.Text("Unable to apply Glamourer Design while a MCDF is applied!"));
        else
            ImBrio.AttachToolTip(global::Brio.Resources.Localize.Get("ui.actor.applyGlamourerDesign", "Apply Glamourer Design."));

        ImGui.SameLine();

        using(ImRaii.Disabled(capability.HasMCDF))
            if(ImBrio.FontIconButtonRight("actorappearancewidget_DesignReset", FontAwesomeIcon.Undo, 1, global::Brio.Resources.Localize.Text("Reset Design")))
                capability.ResetDesign();

    }

    private static bool _isProfileOpen = false;
    public static void DrawCustomizePlusProfileSwitcher(ActorAppearanceCapability capability)
    {
        if(!capability.HasCustomizePlusIntegration)
            return;

        ImBrio.VerticalPadding(2);

        if(ImGui.Button(global::Brio.Resources.Localize.Text("C+"), new Vector2(25 * ImGuiHelpers.GlobalScale)))
        {
            capability.CustomizePlusService.OpenCustomizePlus();
        }

        ImBrio.AttachToolTip(global::Brio.Resources.Localize.Text("Open Customize+"));
        ImGui.SameLine();

        ImGui.SetNextItemWidth(_lableWidth * ImGuiHelpers.GlobalScale);

        if(capability.SelectedDesign.name is null)
        {
            capability.SetSelectedProfile();
        }

        using(ImRaii.Disabled(capability.HasMCDF))
        using(var combo = ImRaii.Combo(ProfileLabel, capability.SelectedDesign.id is null
            ? global::Brio.Resources.Localize.Text("None") : capability.SelectedDesign.name!))
        {
            if(combo.Success)
            {
                if(_isProfileOpen == false)
                {
                    _isProfileOpen = true;
                    _profiles = [.. capability.CustomizePlusService.GetProfiles()];

                    _profiles.Add(new IPCProfileDataTuple { Name = "None", UniqueId = Guid.Empty });

                    if(capability.SelectedDesign.id is null)
                        capability.SetSelectedProfile();
                }

                if(ImGui.InputTextWithHint($"###search", global::Brio.Resources.Localize.Text("Search"), ref _search, 256))
                {
                    _profiles = [.. capability.CustomizePlusService.GetProfiles()];
                    _profiles.Add(new IPCProfileDataTuple { Name = "None", UniqueId = Guid.Empty });

                    _profiles = [.. _profiles.Where(profile => (profile.UniqueId == Guid.Empty
                        ? global::Brio.Resources.Localize.Text("None") : profile.Name).Contains(_search, StringComparison.OrdinalIgnoreCase))];

                    if(capability.SelectedDesign.id is null)
                        capability.SetSelectedProfile();
                }

                if(_profiles is not null)
                {
                    foreach(IPCProfileDataTuple collection in from col in _profiles orderby col.Name ascending select col)
                    {
                        bool isSelected = collection.UniqueId.Equals(capability.CurrentProfile.id);
                        if(ImGui.Selectable(collection.UniqueId == Guid.Empty
                            ? global::Brio.Resources.Localize.Text("None") : collection.Name, isSelected))
                        {
                            capability.ResetProfile();
                            var (_, data) = capability.CustomizePlusService.GetProfile(collection.UniqueId);

                            if(collection.UniqueId == Guid.Empty)
                            {
                                capability.SelectedDesign = ("None", null);
                                capability.SetProfileToNone(true);
                            }
                            else if(string.IsNullOrEmpty(data) == false)
                            {
                                capability.SelectedDesign = (collection.Name, collection.UniqueId);
                                capability.SetProfile(data);
                            }
                        }
                    }
                }
            }
            else if(_isProfileOpen)
            {
                _isProfileOpen = false;
                _profiles = [];
                _search = "";
            }
        }

        if(capability.HasMCDF)
            ImBrio.AttachToolTip(global::Brio.Resources.Localize.Text("Unable to apply Customize+ profile while a MCDF is applied!"));
        else
            ImBrio.AttachToolTip(global::Brio.Resources.Localize.Text("Apply Customize+ profile."));

        ImGui.SameLine();

        using(ImRaii.Disabled(capability.HasMCDF))
            if(ImBrio.FontIconButtonRight("actorappearancewidget_ProfileReset", FontAwesomeIcon.Undo, 1, global::Brio.Resources.Localize.Text("Reset C+ Profile")))
                capability.ResetProfile();
    }

    //
    //

    public static void ResetNPCSelector()
    {
        _globalNpcSelector.Select(null, false);
    }

    public static bool DrawNPCSelector(ActorAppearanceCapability capability, AppearanceImportOptions options)
    {
        if(ImGui.RadioButton($"{Resources.Localize.Text("All")}###all_npcs", !_byMap))
            _byMap = false;
        ImGui.SameLine();
        if(ImGui.RadioButton($"{Resources.Localize.Text("By map")}###map_npcs", _byMap))
            _byMap = true;

        if(_byMap)
        {
            _mapNpcs ??= new();
            if(_mapNpcs.Draw() is { } npc)
                _ = capability.EditAppearance(new ActorAppearanceUnion(npc), options & ~AppearanceImportOptions.Weapon, true);
            return false; // Keep the list open when trying several outfits on the same actor.
        }

        _globalNpcSelector.Draw();

        if(_globalNpcSelector.SelectionChanged && _globalNpcSelector.Selected != null)
        {
            _ = capability.EditAppearance(_globalNpcSelector.Selected.Appearance, options, true);
            return true;
        }

        return false;
    }

    public static bool DrawExtendedColor(ref Vector4 color, string id, string label)
    {
        using(ImRaii.PushId($"color_{id}"))
        {
            bool didChange = false;

            var tempColor = Root(color);
            if(ImGui.ColorButton($"{label}###{id}", tempColor, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel))
            {
                ImGui.OpenPopup($"{id}_color_popup");
            }

            using(var popup = ImRaii.Popup($"{id}_color_popup"))
            {
                if(popup.Success)
                {
                    if(ImGui.ColorPicker4(global::Brio.Resources.Localize.Text("###color"), ref tempColor))
                    {
                        color = Square(tempColor);
                        didChange = true;
                    }
                }
            }

            return didChange;
        }
    }

    public static bool DrawExtendedColor(ref Vector3 color, string id, string label)
    {
        using(ImRaii.PushId($"color_{id}"))
        {
            bool didChange = false;

            var tempColor = Root(color);
            var tempColor4 = new Vector4(tempColor, 0.0f);
            var flags = ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoLabel | ImGuiColorEditFlags.NoAlpha;
            if(ImGui.ColorButton($"{label}###{id}", tempColor4, flags))
            {
                ImGui.OpenPopup($"{id}_color_popup");
            }

            using(var popup = ImRaii.Popup($"{id}_color_popup"))
            {
                if(popup.Success)
                {
                    if(ImGui.ColorPicker3(global::Brio.Resources.Localize.Text("###color"), ref tempColor))
                    {
                        color = Square(tempColor);
                        didChange = true;
                    }
                }
            }

            return didChange;
        }
    }
}
