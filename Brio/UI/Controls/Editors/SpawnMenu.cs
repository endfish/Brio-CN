using Brio.Entities;
using Brio.Entities.Camera;
using Brio.Entities.Core;
using Brio.Game.Actor;
using Brio.Game.Camera;
using Brio.Game.Core;
using Brio.Game.World;
using Brio.Game.World.Interop;
using Brio.Game.WorldObjects;
using Brio.Services;
using Brio.UI.Controls.Core;
using Brio.UI.Controls.Stateless;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Brio.UI.Controls.Editors;

public class SpawnMenu
{
    private const float MenuWidth = 202f;

    private IServiceProvider provider = null!;

    private static VirtualCameraManager _cameraManager => Instance!.provider.GetRequiredService<VirtualCameraManager>();
    private static ActorSpawnService _actorSpawnService => Instance!.provider.GetRequiredService<ActorSpawnService>();
    private static LightingService _lightingService => Instance!.provider.GetRequiredService<LightingService>();
    private static WorldObjectService _worldObjectService => Instance!.provider.GetRequiredService<WorldObjectService>();
    private static EntityManager _entityManager => Instance!.provider.GetRequiredService<EntityManager>();
    private static ReferenceImageService _referenceImageService => Instance!.provider.GetRequiredService<ReferenceImageService>();
    private static ObjectMonitorService _objectMonitorService => Instance!.provider.GetRequiredService<ObjectMonitorService>();

    static SpawnMenu Instance = null!;
    public void Initialize(IServiceProvider serviceProvider)
    {
        Instance = this;
        provider = serviceProvider;
    }

    public static bool NeedsActivation { get; private set; } = false;
    public static void OpenUnifiedSpawnMenu()
    {
        NeedsActivation = true;
    }

    public static void PrepareUnifiedSpawnMenu()
    {
        if(NeedsActivation)
        {
            NeedsActivation = false;

            var itemSpacing = ImGui.GetStyle().ItemSpacing.Y;
            var separatorHeight = itemSpacing * 2;

            float yOffset = ImGui.GetTextLineHeight() + separatorHeight + itemSpacing;

            var popupPos = ImGui.GetMousePos() - new Vector2(0, yOffset);
            ImGui.SetNextWindowPos(popupPos, ImGuiCond.Appearing);
        }
    }

    public static void DrawUnifiedSpawnMenu()
    {
        PrepareUnifiedSpawnMenu();

        using var popup = ImRaii.Popup("UnifiedSpawnMenuPopup", ImGuiWindowFlags.NoMove);
        if(popup.Success is false)
            return;

        ImBrio.BlurPopup();

        var buttonSize = new Vector2(MenuWidth * ImGuiHelpers.GlobalScale, 0);

        using(ImRaii.PushColor(ImGuiCol.Button, UIConstants.Transparent))
        {
            if(_actorSpawnService != null)
            {
                ImBrio.SeparatorText(global::Brio.Resources.Localize.Text("Actors"));

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.User, global::Brio.Resources.Localize.Text("Actor"), buttonSize))
                {
                    _actorSpawnService.CreateCharacter(out _, SpawnFlags.Default, true);
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.PlusSquare, global::Brio.Resources.Localize.Text("Actor with Companion"), buttonSize))
                {
                    _actorSpawnService.CreateCharacter(out _, SpawnFlags.WithCompanionSlot, false);
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Globe, global::Brio.Resources.Localize.Get("ui.actor.spawnFromWorld", "Actor from World..."), buttonSize))
                {
                    ImGui.OpenPopup("FromWorldPopup");
                }

                using var fromWorldPopup = ImRaii.Popup("FromWorldPopup");
                if(fromWorldPopup.Success)
                {
                    var playerPosition = _objectMonitorService.ObjectTable.LocalPlayer?.Position ?? Vector3.Zero; // I hate this
                    var overworldActors = _objectMonitorService.GetOverworldActors().OrderBy(actor => Vector3.DistanceSquared(playerPosition, actor.Position));

                    if(!overworldActors.Any())
                    {
                        ImGui.TextDisabled(global::Brio.Resources.Localize.Text("No world actors found"));
                    }

                    ImGui.TextDisabled(global::Brio.Resources.Localize.Text("Copy with pose · Shift to link original"));
                    foreach(var actor in overworldActors)
                    {
                        if(actor == null || !actor.IsValid())
                            continue;

                        var distanceText = $" [{Vector3.Distance(playerPosition, actor.Position):0.0}]";

                        var name = string.IsNullOrWhiteSpace(actor.Name.ToString()) ? global::Brio.Resources.Localize.Text("Unknown") : actor.Name.ToString();
                        if(ImGui.MenuItem($"{name} {distanceText}##actor_{actor.ObjectIndex}"))
                        {
                            _actorSpawnService.AddFromWorld(actor, ImGui.GetIO().KeyShift);
                            ImGui.CloseCurrentPopup();
                        }
                    }
                }
            }

            if(_worldObjectService != null)
            {
                ImGui.Spacing();
                ImBrio.SeparatorText(global::Brio.Resources.Localize.Text("Objects"));

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Couch, global::Brio.Resources.Localize.Text("Open Object Catalog"), buttonSize))
                {
                    UIManager.Instance.ToggleCatalogWindow();
                    ImGui.CloseCurrentPopup();
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Eye, global::Brio.Resources.Localize.Text("World Model Preview"), buttonSize))
                {
                    UIManager.Instance.OpenModelPreviewBrowser();
                    ImGui.CloseCurrentPopup();
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Cubes, global::Brio.Resources.Localize.Text("Prop"), buttonSize))
                {
                    _worldObjectService.SpawnProp(new FFXIVClientStructs.FFXIV.Client.Graphics.Scene.WeaponCreateInfo
                    {
                        // this is an apple
                        WeaponModelId =
                            {
                                Id = 9001,
                                Type = 249,
                                Variant = 1,
                                Stain0 = 1,
                                Stain1 = 1,
                            },
                        AnimationVariant = 0,
                    });
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Chair, global::Brio.Resources.Localize.Text("Furniture Item"), buttonSize))
                {
                    _worldObjectService.SpawnFurniture("bgcommon/hou/outdoor/general/0332/asset/gar_b0_m0332.sgb");
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Boxes, global::Brio.Resources.Localize.Text("World Object"), buttonSize))
                {
                    _worldObjectService.SpawnBgObject("bg/ffxiv/fst_f1/twn/common/bgparts/f1t0_a0_taru1.mdl");
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Burst, global::Brio.Resources.Localize.Text("VFX"), buttonSize))
                {
                    _worldObjectService.SpawnStaticVfx("bgcommon/world/common/vfx_for_bg/eff/val_obj001_o.avfx");
                }
            }

            if(_lightingService != null)
            {
                ImGui.Spacing();
                ImBrio.SeparatorText(global::Brio.Resources.Localize.Text("Lights"));

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Lightbulb, global::Brio.Resources.Localize.Text("Spot Light"), buttonSize))
                {
                    _lightingService.SpawnLight(LightType.SpotLight);
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Lightbulb, global::Brio.Resources.Localize.Text("Point Light"), buttonSize))
                {
                    _lightingService.SpawnLight(LightType.PointLight);
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Lightbulb, global::Brio.Resources.Localize.Text("Flat Light"), buttonSize))
                {
                    _lightingService.SpawnLight(LightType.FlatLight);
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Globe, global::Brio.Resources.Localize.Get("ui.environment.lightFromWorld", "Light from World..."), buttonSize))
                {
                    ImGui.OpenPopup("FromWorldLightPopup");
                }

                using var fromWorldLightPopup = ImRaii.Popup("FromWorldLightPopup");
                if(fromWorldLightPopup.Success)
                {
                    var playerPosition = _objectMonitorService.ObjectTable.LocalPlayer?.Position ?? Vector3.Zero; // I hate this
                    var worldLights = new List<(nint, float)>();

                    unsafe
                    {
                        foreach(var light in _lightingService.WorldLights)
                        {
                            var blight = (BrioLight*)light;
                            worldLights.Add((light, Vector3.Distance(playerPosition, blight->Transform.Position)));
                        }

                        if(worldLights.Count == 0)
                        {
                            ImGui.TextDisabled(global::Brio.Resources.Localize.Text("No world lights found"));
                        }
                        else
                        {
                            if(ImGui.MenuItem(global::Brio.Resources.Localize.Format("Add All ({0})###containerwidgetpopup_addAllWorldLights", worldLights.Count)))
                            {
                                if(worldLights.Count == 0)
                                    return;

                                var folder = _entityManager.CreateEntityOnEntityContainer<FolderEntity>("World Lights");
                                folder.IsEditable = false;

                                foreach(var (light, _) in worldLights)
                                {
                                    var entity = _lightingService.AddWorldLight((BrioLight*)light);
                                    if(entity != null)
                                        _entityManager.AttachEntity(entity, folder, autoDetach: true);
                                }

                                ImGui.CloseCurrentPopup();
                            }
                            ImGui.Separator();
                            foreach(var (light, distance) in worldLights)
                            {
                                if(ImGui.MenuItem(global::Brio.Resources.Localize.Format("Light: {0:F1}y##worldlight_{1}", distance, light)))
                                {
                                    _lightingService.AddWorldLight((BrioLight*)light);
                                }
                            }
                        }
                    }
                }
            }

            if(_cameraManager != null)
            {
                ImGui.Spacing();
                ImBrio.SeparatorText(global::Brio.Resources.Localize.Text("Cameras"));

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Camera, global::Brio.Resources.Localize.Text("Brio Camera"), buttonSize))
                {
                    _cameraManager.CreateCamera(CameraType.Game);
                    ImGui.CloseCurrentPopup();
                }

                if(ImBrio.IconButtonWithText(FontAwesomeIcon.Video, global::Brio.Resources.Localize.Text("Free-Cam"), buttonSize))
                {
                    _cameraManager.CreateCamera(CameraType.Free);
                    ImGui.CloseCurrentPopup();
                }
            }

            ImGui.Spacing();
            ImBrio.SeparatorText(global::Brio.Resources.Localize.Text("Other"));

            if(ImBrio.IconButtonWithText(FontAwesomeIcon.Image, global::Brio.Resources.Localize.Text("Reference Image"), buttonSize))
            {
                ImGui.CloseCurrentPopup();

                UIManager.Instance.FileDialogManager.OpenFileDialog(
                    global::Brio.Resources.Localize.Text("Select Reference Image###ref_img_picker"),
                    global::Brio.Resources.Localize.Text("Images{.png,.jpg,.jpeg}"),
                    (success, path) =>
                    {
                        if(success)
                            _referenceImageService.Spawn(path);
                    });
            }

            if(ImBrio.IconButtonWithText(FontAwesomeIcon.FolderPlus, global::Brio.Resources.Localize.Text("Folder"), buttonSize))
            {
                _entityManager.CreateEntityOnEntityContainer<FolderEntity>($"Folder");
            }
        }
    }
}

