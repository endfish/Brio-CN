using Brio.API;
using Brio.Core;
using Brio.Entities;
using Brio.Entities.Actor;
using Brio.Entities.Core;
using Brio.Files;
using Brio.Game.Actor;
using Brio.Game.Actor.Appearance;
using Brio.Game.Actor.Extensions;
using Brio.Game.Actor.Interop;
using Brio.Game.Core;
using Brio.Game.GPose;
using Brio.Game.Types;
using Brio.IPC;
using Brio.MCDF.Game.Services;
using Brio.Resources;
using Brio.UI.Widgets.Actor;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Glamourer.Api.Enums;
using System;
using System.Text;
using System.Threading.Tasks;

namespace Brio.Capabilities.Actor;

public partial class ActorAppearanceCapability : ActorCharacterCapability
{
    private readonly ActorAppearanceService _actorAppearanceService;
    private readonly TargetService _targetService;
    private readonly PenumbraService _penumbraService;
    private readonly CustomizePlusService _customizePlusService;
    private readonly GlamourerService _glamourerService;

    private readonly CharacterHandlerService _characterHandlerService;
    private readonly EntityManager _entityManager;

    private readonly GPoseService _gposeService;
    private readonly IFramework _framework;
    private readonly MCDFService _mCDFService;

    public string CurrentCollection => _penumbraService.GetCollectionForObject(Character);
    public PenumbraService PenumbraService => _penumbraService;

    public bool IsCollectionOverridden => _oldCollection != null;
    private string? _oldCollection = null;

    public bool IsDesignOverridden;
    public bool IsProfileOverridden;

    public (string? data, Guid? id) CurrentDesign { get; set; } = ("None", null);
    public GlamourerService GlamourerService => _glamourerService;


    public (string? name, Guid? id) SelectedDesign { get; set; } = ("None", null);
    public (string? data, Guid? id) CurrentProfile => _customizePlusService.GetActiveProfile(Character);
    public CustomizePlusService CustomizePlusService => _customizePlusService;


    private ActorAppearance? _originalAppearance = null;
    private bool _isResettingAppearance;
    private bool _isReapplyingAfterPenumbraRedraw;
    public bool IsAppearanceOverridden => _originalAppearance.HasValue || HasMCDF || IsDesignOverridden || IsProfileOverridden | IsCollectionOverridden;

    public bool HasPenumbraIntegration => _penumbraService.IsAvailable;
    private bool UseGlamourerIntegration => Actor.Parent is not ActorEntity;
    public bool HasGlamourerIntegration => UseGlamourerIntegration && _glamourerService.IsAvailable;
    public bool HasCustomizePlusIntegration => _customizePlusService.IsAvailable;

    public ActorAppearance CurrentAppearance => ReadAppearance();

    public ActorAppearance OriginalAppearance => _originalAppearance ?? CurrentAppearance;

    public ModelShaderOverride _modelShaderOverride = new();

    public unsafe bool IsHuman => Character.GetHuman() != null;

    public bool CanTint => _actorAppearanceService.CanTint;

    public bool HasMCDF { get; set; }
    public bool CanMCDF => _mCDFService.IsIPCAvailable;
    public bool IsSelf => _targetService.IsSelf(GameObject);

    public bool IsAnyMCDFLoading => _mCDFService.IsApplyingMCDF;

    public bool IsHidden => CurrentAppearance.ExtendedAppearance.Transparency == 0;

    public ActorAppearanceCapability(ActorEntity parent, CharacterHandlerService characterHandlerService, EntityManager entityManager, MCDFService mCDFService, IFramework framework, ActorAppearanceService actorAppearanceService,
        CustomizePlusService customizePlusService, PenumbraService penumbraService, TargetService targetService, GlamourerService glamourerService,
        GPoseService gPoseService) : base(parent)
    {
        _actorAppearanceService = actorAppearanceService;
        _penumbraService = penumbraService;
        _glamourerService = glamourerService;
        _gposeService = gPoseService;
        _customizePlusService = customizePlusService;
        _framework = framework;
        _entityManager = entityManager;
        _mCDFService = mCDFService;
        _targetService = targetService;
        _characterHandlerService = characterHandlerService;

        Widget = new ActorAppearanceWidget(this);

        _gposeService.OnGPoseStateChange += OnGPoseStateChanged;
        _penumbraService.OnPenumbraRedraw += OnPenumbraRedraw;
        _glamourerService.OnGlamourerStateFinalized += OnGlamourerStateFinalized;

        SetSelectedProfile();
    }

    //

    public (bool Has, Guid Id) HasDesignOverride()
    {
        if(IsDesignOverridden && SelectedDesign.id.HasValue)
        {
            return (true, SelectedDesign.id.Value);
        }

        return (false, Guid.Empty);
    }
    public string GetCurrentDesign()
    {
        return _glamourerService.GetState(Character);
    }

    public (bool Has, Guid Id) HasProfileOverride()
    {
        if(IsProfileOverridden && CurrentProfile.id.HasValue)
        {
            return (true, CurrentProfile.id.Value);
        }

        var data = _customizePlusService.GetActiveProfile(Character);
        if(data.Item2 is not null)
        {
            return (true, data.Item2.Value);
        }

        return (false, Guid.Empty);
    }

    public (bool Has, Guid Id) HasClollectionOverride()
    {
        var collection = _penumbraService.GetCollectionGuidForObject(Character);
        if(collection is not null)
        {
            return (true, collection.Value);
        }

        return (false, Guid.Empty);
    }

    //

    public async Task<BrioApiResult> LoadMCDF(string path)
    {
        try
        {
            if(_mCDFService.IsApplyingMCDF)
            {
                Brio.NotifyError("Another MCDF is loading, Please wait for it to finish.");
                return BrioApiResult.IsApplyingMCDF;
            }

            Entity.LoadingDescription = "Loading MCDF...";
            Entity.IsLoading = true;

            await _mCDFService.LoadMCDFHeader(path);
            await _mCDFService.ApplyMCDF(GameObject);

            HasMCDF = true;
        }
        catch(Exception ex)
        {
            Brio.Log.Warning(ex, "Exception while Loading MCDF");
            Brio.NotifyError("MCDF Loading failed! Try again!");

            return BrioApiResult.UnknownError;
        }
        finally
        {
            Entity.IsLoading = false;
        }

        if(HasMCDF)
            return BrioApiResult.Success;

        return BrioApiResult.UnknownError;
    }

    public async Task<BrioApiResult> SaveMcdf(string path, string dis)
    {
        try
        {
            Entity.LoadingDescription = "Saving MCDF...";
            Entity.IsLoading = true;
            await _mCDFService.SaveMCDF(path, dis, GameObject);

            return BrioApiResult.Success;
        }
        catch(Exception ex)
        {
            Brio.Log.Warning(ex, "Exception while Loading MCDF");
            Brio.NotifyError("MCDF Export failed! Try again!");

            return BrioApiResult.UnknownError;
        }
        finally
        {
            Entity.IsLoading = false;
        }
    }

    public async void SetCollection(Guid collection)
    {
        if(IsCollectionOverridden && collection.ToString().Equals(_oldCollection))
        {
            ResetCollection();
            return;
        }

        var old = _penumbraService.SetCollectionForObject(Character, collection);

        if(!IsCollectionOverridden && old is not null)
            _oldCollection = old.ToString();

        _ = _actorAppearanceService.Redraw(Character, HasMCDF, UseGlamourerIntegration);
    }
    public async void ResetCollection()
    {
        if(IsCollectionOverridden)
        {
            _penumbraService.SetCollectionForObject(Character, Guid.Parse(_oldCollection!));
            _oldCollection = null;
            _ = _actorAppearanceService.Redraw(Character, HasMCDF, UseGlamourerIntegration);
        }
    }

    public void SetDesign(Guid design)
    {
        if(!UseGlamourerIntegration)
            return;

        IsDesignOverridden = true;
        CurrentDesign = (null, design);
        _ = _glamourerService.ApplyDesign(design, Character);
    }
    public void ResetDesign(bool checkResetLock = true)
    {
        if(IsDesignOverridden)
        {
            HasMCDF = false;
            IsDesignOverridden = false;
            if(UseGlamourerIntegration)
                _glamourerService.RevertCharacter(Character);

            if(checkResetLock && UseGlamourerIntegration && _glamourerService.CheckForLock(Character))
            {
                ResetCollection();
                ResetProfile(false);
            }
        }
    }
    public void SetProfile(string data)
    {
        IsProfileOverridden = true;

        _customizePlusService.SetProfile(Character, data);
    }
    public void ResetProfile(bool checkResetLock = true)
    {
        if(IsProfileOverridden)
        {
            IsProfileOverridden = false;
            _customizePlusService.RemoveTemporaryProfile(Character);

            if(checkResetLock && UseGlamourerIntegration && _glamourerService.CheckForLock(Character))
            {
                ResetCollection();
                ResetDesign(false);
            }

            SetSelectedProfile();
        }
    }
    public Guid? GetActiveProfile()
    {
        return _customizePlusService.GetActiveProfile(Character).Item2;
    }
    public void SetSelectedProfile()
    {
        var profiles = _customizePlusService.GetProfiles();

        var activeProfile = GetActiveProfile();
        if(activeProfile is not null)
        {
            foreach(IPCProfileDataTuple item in profiles)
            {
                if(item.UniqueId == activeProfile.Value)
                {
                    SelectedDesign = (item.Name, activeProfile.Value);
                }
            }
        }
        else
        {
            SelectedDesign = ("None", null);
        }
    }
    public void SetProfileToNone(bool force = false)
    {
        var profile = _customizePlusService.GetActiveProfile(Character);

        if(profile.Item1 is null && force is false)
        {
            ResetProfile();
        }
        else
        {
            SetProfile(Convert.ToBase64String(Encoding.UTF8.GetBytes("{}")));
        }
    }

    public async void SetAppearanceAsTask(ActorAppearance appearance, AppearanceImportOptions options)
        => await SetAppearance(appearance, options);

    public async Task SetAppearance(ActorAppearance appearance, AppearanceImportOptions options, bool forceRedaw = false)
        => await ApplyAppearance(appearance, options, forceRedaw, UseGlamourerIntegration);

    private async Task ApplyAppearance(ActorAppearance appearance, AppearanceImportOptions options, bool forceRedaw, bool useGlamourer)
    {
        Brio.Log.Debug($"Setting appearance for gameobject {GameObject.ObjectIndex}...");

        _originalAppearance ??= CurrentAppearance;
        if(options.HasFlag(AppearanceImportOptions.Weapon) && !_isReapplyingAfterPenumbraRedraw)
            RememberHands(ActionProps.FromAppearance(appearance));
        _ = await _actorAppearanceService.SetCharacterAppearance(Character, appearance, options, forceRedaw, useGlamourer);

        if(options.HasFlag(AppearanceImportOptions.Shaders))
        {
            ApplyShaderOverride();
        }
        else
        {
            _modelShaderOverride.Reset();
        }

        Brio.Log.Debug($"Appearance set for gameobject {GameObject.ObjectIndex}.");
    }

    public void ImportAppearance(string file, AppearanceImportOptions options)
    {
        var doc = ResourceProvider.Instance.GetFileDocument<AnamnesisCharaFile>(file);
        if(doc.Race == 0 && doc.ModelType == 0)
        {
            Brio.NotifyError("Invalid character appearance file.");
            return;
        }

        if(doc != null)
            _ = SetAppearance(doc, options);
    }

    public unsafe void ExportAppearance(string file)
    {
        var currentAppearance = CurrentAppearance;
        BrioHuman.ShaderParams* shaders = Character.GetShaderParams();

        ActorAppearanceExtended actor = new() { Appearance = currentAppearance };
        if(shaders != null)
        {
            actor.ShaderParams = *shaders;
        }

        AnamnesisCharaFile appearance = actor;
        ResourceProvider.Instance.SaveFileDocument(file, appearance);
    }

    public Task MakeHuman() => SetAppearance(new ActorAppearanceUnion(SpecialAppearances.DefaultHumanEventNpc), AppearanceImportOptions.All);

    public PoseMetaData GetPoseMetaData()
    {
        var appearance = CurrentAppearance;
        return new PoseMetaData
        (
            appearance.ModelCharaId,
            DataPathResolver.ToDataPath(appearance.Customize.Tribe, appearance.Customize.Gender, false).ToString(),
            appearance.Customize.FaceType
        );
    }

    public Task RemoveAllEquipment()
    {
        //

        var appearance = CurrentAppearance;
        appearance.Equipment = new ActorEquipment();
        appearance.Weapons.MainHand = SpecialAppearances.EmperorsMainHand;
        appearance.Weapons.OffHand = SpecialAppearances.EmperorsOffHand;
        appearance.Facewear = 0;
        return EditAppearance(appearance, AppearanceImportOptions.Gear);
    }

    public Task ApplySmallclothes()
    {
        var appearance = CurrentAppearance;
        appearance.Equipment = ActorEquipment.Smallclothes();
        appearance.Weapons.MainHand = SpecialAppearances.EmperorsMainHand;
        appearance.Weapons.OffHand = SpecialAppearances.EmperorsOffHand;
        appearance.Facewear = 0;
        return EditAppearance(appearance, AppearanceImportOptions.Gear);
    }

    public Task ApplyInvisibleClothes()
    {
        var appearance = CurrentAppearance;
        appearance.Equipment = ActorEquipment.Invisible();
        appearance.Facewear = 0;
        return EditAppearance(appearance, AppearanceImportOptions.Gear);
    }

    public Task ToggleHide()
    {
        var appearance = CurrentAppearance;

        if(IsHidden)
        {
            appearance.ExtendedAppearance.Transparency = 1f;
        }
        else
        {
            appearance.ExtendedAppearance.Transparency = 0f;
        }

        return SetAppearance(appearance, AppearanceImportOptions.ExtendedAppearance);
    }

    public Task Hide()
    {
        var appearance = CurrentAppearance;
        appearance.ExtendedAppearance.Transparency = 1f;
        return SetAppearance(appearance, AppearanceImportOptions.ExtendedAppearance);
    }

    public Task Show()
    {
        var appearance = CurrentAppearance;
        appearance.ExtendedAppearance.Transparency = 0f;
        return SetAppearance(appearance, AppearanceImportOptions.ExtendedAppearance);
    }

    public Task ApplyEmperors()
    {
        var appearance = CurrentAppearance;
        appearance.Equipment = ActorEquipment.Emperors();
        appearance.Weapons.MainHand = SpecialAppearances.EmperorsMainHand;
        appearance.Weapons.OffHand = SpecialAppearances.EmperorsOffHand;
        appearance.Facewear = 0;
        return EditAppearance(appearance, AppearanceImportOptions.Gear);
    }

    public async Task Redraw()
    {
        await _actorAppearanceService.Redraw(Character, HasMCDF, UseGlamourerIntegration);

        ApplyShaderOverride();

        return;
    }

    public async Task ResetAppearance()
    {
        if(_isResettingAppearance)
            return;

        _isResettingAppearance = true;
        var editedInSyncMode = _brioHands.HasValue;
        _brioHands = null;
        try
        {
            if(HasMCDF)
            {
                await _characterHandlerService.Revert(GameObject, useGlamourer: UseGlamourerIntegration);
                HasMCDF = false;
            }
            else
            {
                // Reset all integrations as one operation. The individual reset helpers
                // each request their own redraw, which can feed Penumbra redraw events
                // back into appearance reapplication for companions.
                if(IsDesignOverridden)
                {
                    IsDesignOverridden = false;
                    if(UseGlamourerIntegration)
                        await _glamourerService.RevertCharacter(Character);
                }

                if(IsCollectionOverridden)
                {
                    _penumbraService.SetCollectionForObject(Character, Guid.Parse(_oldCollection!));
                    _oldCollection = null;
                }

                if(IsProfileOverridden)
                {
                    IsProfileOverridden = false;
                    _customizePlusService.RemoveTemporaryProfile(Character);
                    SetSelectedProfile();
                }
            }

            _modelShaderOverride.Reset();
            if(_originalAppearance.HasValue)
            {
                var oldAppearance = _originalAppearance.Value;
                _originalAppearance = null;
                if(_synced && CanSync && Character.IsValid())
                    _glamourerService.TrySyncAppearance(Character, CurrentAppearance, oldAppearance, SharedOptions, false, out _);
                var useGlamourer = !editedInSyncMode && !_synced && UseGlamourerIntegration;
                _synced = false;
                await _actorAppearanceService.SetCharacterAppearance(Character, oldAppearance, AppearanceImportOptions.All, true, useGlamourer);
            }
        }
        finally
        {
            // Penumbra publishes redraw completion asynchronously. Keep the guard for a
            // few more framework ticks so that completion is not mistaken for a new edit.
            await _framework.RunOnTick(() => _isResettingAppearance = false, delayTicks: 5);
        }
    }

    public unsafe void AttachWeapon()
    {
        _framework.RunOnTick(() =>
        {
            Character.Native()->Timeline.TimelineSequencer.PlayTimeline(5616);
        }, delayTicks: 5);
    }

    public Task SetProp(WeaponModelId modelId)
    {
        var appearance = _actorAppearanceService.GetActorAppearance(Character);
        appearance.Weapons.MainHand = modelId;
        return SetAppearance(appearance, AppearanceImportOptions.Weapon);
    }

    public WeaponModelId GetProp()
    {
        var appearance = _actorAppearanceService.GetActorAppearance(Character);
        return appearance.Weapons.MainHand;
    }

    private unsafe void ApplyShaderOverride()
    {
        var shaders = Character.GetShaderParams();
        if(shaders != null)
        {
            _modelShaderOverride.Apply(ref *shaders);
        }
    }

    private void OnGPoseStateChanged(bool newState)
    {
        if(newState)
            return;

        ResetCollection();
        ResetProfile();
        _ = ResetAppearance();
    }

    private void OnGlamourerStateFinalized(nint actorAddress, StateFinalizationType type)
    {
        if(actorAddress == Actor.ObjectAddress)
            ScheduleHandsRestore();
    }
    private async void OnPenumbraRedraw(int gameObjectId)
    {
        if(Actor.ObjectIndex == gameObjectId && CanSync && !_isResettingAppearance)
        {
            ScheduleHandsRestore();
            if(IsAppearanceOverridden && Actor.IsAttached && Character.IsValid())
                ApplyShaderOverride();
            return;
        }

        if(Character.ObjectIndex != gameObjectId || !IsAppearanceOverridden || _isResettingAppearance || _isReapplyingAfterPenumbraRedraw)
            return;

        _isReapplyingAfterPenumbraRedraw = true;
        try
        {
            await SetAppearance(CurrentAppearance, AppearanceImportOptions.All);
        }
        finally
        {
            _isReapplyingAfterPenumbraRedraw = false;
        }
    }

    public override void Dispose()
    {
        _gposeService.OnGPoseStateChange -= OnGPoseStateChanged;
        _penumbraService.OnPenumbraRedraw -= OnPenumbraRedraw;
        _glamourerService.OnGlamourerStateFinalized -= OnGlamourerStateFinalized;

        ResetCollection();
        ResetProfile();
        _ = ResetAppearance();
    }
}
