using Brio.Config;
using Brio.Game.Actor;
using Brio.Game.Actor.Appearance;
using Brio.Game.Actor.Extensions;
using Brio.Game.Core;
using Brio.Game.GPose;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Glamourer.Api.Enums;
using Glamourer.Api.Helpers;
using Glamourer.Api.IpcSubscribers;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Brio.IPC;

public class GlamourerService : BrioIPC
{
    public override string Name { get; } = "Glamourer";

    public override bool IsAvailable
        => CheckStatus() == IPCStatus.Available;

    public override bool AllowIntegration
        => _configurationService.Configuration.IPC.AllowGlamourerIntegration;

    public override int APIMajor => 1;
    public override int APIMinor => 4;

    public override (int Major, int Minor) GetAPIVersion()
        => _glamourerApiVersion.Invoke();

    public override IDalamudPluginInterface GetPluginInterface()
        => _pluginInterface;

    //

    private readonly ConfigurationService _configurationService;
    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ActorRedrawService _redrawService;
    private readonly IFramework _framework;
    private readonly ICommandManager _commandManager;
    private readonly IObjectTable _gameObjects;
    private readonly DalamudService _dalamudService;
    private readonly GPoseService _gPoseService;

    //
    //

    public event Action<nint, StateFinalizationType>? OnGlamourerStateFinalized;

    private readonly EventSubscriber<nint, StateFinalizationType> _glamourerStateFinalizedSubscriber;
    private readonly EventSubscriber _glamourerInitializedSubscriber;
    private readonly ApiVersion _glamourerApiVersion;

    private readonly GetState _glamourerGetState;
    private readonly ApplyState _glamourerApplyState;
    private readonly RevertState _glamourerRevertCharacter;
    private readonly RevertStateName _glamourerRevertByName;
    private readonly GetStateBase64 _glamourerGetAllCustomization;

    private readonly UnlockState _glamourerUnlock;
    private readonly UnlockStateName _glamourerUnlockByName;

    private readonly GetDesignList _glamourerGetDesignList;
    private readonly ApplyDesign _glamourerApplyDesign;
    private readonly OpenEquipmentBarIndex _glamourerEnsureActorState;
    private readonly SetItem _glamourerSetItem;

    //

    private readonly uint LockCode = 0x6D617265;
    private static readonly List<byte> UndyedStains = [0, 0];

    internal bool SyncAppearance => _configurationService.Configuration.IPC.SyncGlamourerAppearance && IsAvailable;

    internal bool TrySyncAppearance(ICharacter actor, ActorAppearance before, ActorAppearance after,
        AppearanceImportOptions options, bool replace, out bool applied)
    {
        applied = false;
        if(!SyncAppearance || !_gPoseService.IsGPosing || !actor.IsGPose() || !actor.IsValid()
            || _gameObjects[actor.ObjectIndex]?.Address != actor.Address
            || !GlamourerAppearance.Supported(before) || !GlamourerAppearance.Supported(after))
            return false;

        try
        {
            var design = GlamourerAppearance.Build(before, after, options, replace, out var flags);
            if(flags == ApplyFlag.Once)
                return true;

            var (status, _) = _glamourerGetState.Invoke(actor.ObjectIndex, 0);
            if(status != GlamourerApiEc.Success && (status != GlamourerApiEc.ActorNotFound || !EnsureActorState(actor)))
                return false;

            var result = _glamourerApplyState.Invoke(design, actor.ObjectIndex, 0, flags);
            applied = result == GlamourerApiEc.Success;
            if(!applied)
                Brio.Log.Debug($"Glamourer could not apply appearance for {actor.ObjectIndex}: {result}");
            return applied;
        }
        catch(Exception ex)
        {
            Brio.Log.Debug(ex, $"Could not synchronize appearance for {actor.ObjectIndex}");
            return false;
        }
    }

    public GlamourerService(IDalamudPluginInterface pluginInterface, GPoseService gPoseService, IObjectTable gameObjects, ICommandManager commandManager, DalamudService dalamudService, ConfigurationService configurationService, IFramework framework, ActorRedrawService redrawService)
    {
        _pluginInterface = pluginInterface;
        _configurationService = configurationService;
        _framework = framework;
        _redrawService = redrawService;
        _commandManager = commandManager;
        _dalamudService = dalamudService;
        _gameObjects = gameObjects;
        _gPoseService = gPoseService;

        _glamourerInitializedSubscriber = Initialized.Subscriber(_pluginInterface, OnConfigurationChanged);
        _glamourerStateFinalizedSubscriber = StateFinalized.Subscriber(_pluginInterface, HandleGlamourerStateFinalized);

        _glamourerApiVersion = new ApiVersion(_pluginInterface);

        _glamourerGetState = new GetState(_pluginInterface);
        _glamourerApplyState = new ApplyState(_pluginInterface);
        _glamourerRevertCharacter = new RevertState(_pluginInterface);

        _glamourerRevertByName = new RevertStateName(_pluginInterface);
        _glamourerGetAllCustomization = new GetStateBase64(_pluginInterface);
        _glamourerUnlock = new UnlockState(_pluginInterface);
        _glamourerUnlockByName = new UnlockStateName(_pluginInterface);

        _glamourerGetDesignList = new GetDesignList(_pluginInterface);
        _glamourerApplyDesign = new ApplyDesign(_pluginInterface);
        _glamourerEnsureActorState = new OpenEquipmentBarIndex(_pluginInterface);
        _glamourerSetItem = new SetItem(_pluginInterface);

        OnConfigurationChanged();

        _configurationService.OnConfigurationChanged += OnConfigurationChanged;
    }

    public void OpenGlamourer()
    {
        _commandManager.ProcessCommand("/glamourer");
    }

    private void HandleGlamourerStateFinalized(nint actorAddress, StateFinalizationType type)
    {
        Brio.Log.Debug($"Glamourer state finalized event received. Type: {type}");
        OnGlamourerStateFinalized?.Invoke(actorAddress, type);
    }

    public bool CheckForLock(IGameObject? character)
    {
        if(IsAvailable == false || character is null)
            return false;

        var (key, _) = _glamourerGetState.Invoke(character!.ObjectIndex);

        Brio.Log.Verbose("Glamourer CheckForLock... " + key);

        return key == GlamourerApiEc.InvalidKey;
    }

    public string GetState(IGameObject? character)
    {
        if(IsAvailable == false || character is null)
            return string.Empty;

        var (key, customization) = _glamourerGetAllCustomization.Invoke(character!.ObjectIndex);

        if(key is not GlamourerApiEc.Success || customization is null)
        {
            Brio.Log.Info($"Glamourer GetState was not Successful: {key}");
            return string.Empty;
        }

        return customization;
    }

    /// <summary>
    /// Ensures Glamourer has created state for an actor without opening its main window.
    /// Glamourer's state read IPC only returns existing state, while the plugin UI API
    /// creates state for valid actors as part of selecting them.
    /// </summary>
    public bool EnsureActorState(IGameObject? character)
    {
        if(IsAvailable == false || character is null || character.Address == nint.Zero)
            return false;

        var (status, _) = _glamourerGetState.Invoke(character.ObjectIndex);
        if(status is GlamourerApiEc.Success)
            return true;

        try
        {
            // Closing the equipment bar has no visible main-window side effect, but its
            // actor-index path asks Glamourer to create/select the actor state.
            _glamourerEnsureActorState.Invoke(false, character.ObjectIndex);
            (status, _) = _glamourerGetState.Invoke(character.ObjectIndex);
        }
        catch(Exception ex)
        {
            Brio.Log.Debug(ex, $"Failed to register gameobject {character.ObjectIndex} with Glamourer");
            return false;
        }

        if(status is not GlamourerApiEc.Success)
            Brio.Log.Info($"Glamourer could not register gameobject {character.ObjectIndex}: {status}");

        return status is GlamourerApiEc.Success;
    }

    /// <summary>
    /// Selects an actor in Glamourer without opening any Glamourer window.
    /// </summary>
    public bool SelectActor(IGameObject? character)
    {
        if(IsAvailable == false || character is null || character.Address == nint.Zero)
            return false;

        try
        {
            _glamourerEnsureActorState.Invoke(false, character.ObjectIndex);
            var (status, _) = _glamourerGetState.Invoke(character.ObjectIndex);
            if(status is GlamourerApiEc.Success)
                return true;

            Brio.Log.Info($"Glamourer could not select gameobject {character.ObjectIndex}: {status}");
        }
        catch(Exception ex)
        {
            Brio.Log.Debug(ex, $"Failed to select gameobject {character.ObjectIndex} in Glamourer");
        }

        return false;
    }

    public GlamourerApiEc ApplyItem(IGameObject? character, ApiEquipSlot slot, ulong itemId)
    {
        if(IsAvailable == false || character is null || character.Address == nint.Zero)
            return GlamourerApiEc.UnknownError;

        try
        {
            // Dalamud's IPC fallback serializes byte arrays as Base64 when the provider
            // expects IReadOnlyList<byte>. A List<byte> stays a numeric JSON array and
            // can be converted safely, so pass both explicit undyed channels this way.
            var result = _glamourerSetItem.Invoke(character.ObjectIndex, slot, itemId, UndyedStains, LockCode, ApplyFlag.Once);
            if(result is GlamourerApiEc.ActorNotFound && EnsureActorState(character))
                result = _glamourerSetItem.Invoke(character.ObjectIndex, slot, itemId, UndyedStains, LockCode, ApplyFlag.Once);

            if(result is not GlamourerApiEc.Success)
                Brio.Log.Info($"Glamourer SetItem was not successful for gameobject {character.ObjectIndex}: {result}");

            return result;
        }
        catch(Exception ex)
        {
            Brio.Log.Warning(ex, $"Failed to apply item {itemId} to gameobject {character.ObjectIndex} through Glamourer");
            return GlamourerApiEc.UnknownError;
        }
    }

    public bool CopyTo(IGameObject? character, IGameObject? targetCharacter)
    {
        if(IsAvailable == false || character is null || targetCharacter is null)
            return false;

        var (key, customization) = _glamourerGetState.Invoke(character!.ObjectIndex);

        if(key is not GlamourerApiEc.Success || customization is null)
        {
            Brio.Log.Info($"Glamourer CopyTo was not Successful: {key}");
            return false;
        }

        _glamourerApplyState.Invoke(customization, targetCharacter!.ObjectIndex);

        return true;
    }

    public bool UnlockAndRevertCharacterByName(string name)
    {
        if(IsAvailable == false || name.IsNullOrEmpty())
            return false;

        Brio.Log.Debug("Starting glamourer UnlockAndRevertByName...");

        var success = _glamourerUnlockByName.Invoke(name, LockCode);

        if(success is not GlamourerApiEc.Success)
        {
            Brio.Log.Info($"Glamourer UnlockAndRevertCharacterByName was not Successful: {success}");
            return false;
        }

        return true;
    }

    public bool UnlockAndRevertCharacter(IGameObject? character)
    {
        if(IsAvailable == false || character is null)
            return false;

        Brio.Log.Debug("Starting glamourer UnlockAndRevert...");

        var success = _glamourerRevertCharacter.Invoke(character!.ObjectIndex, LockCode);

        if(success is GlamourerApiEc.ActorNotFound && EnsureActorState(character))
            success = _glamourerRevertCharacter.Invoke(character.ObjectIndex, LockCode);

        if(success is not GlamourerApiEc.Success)
        {
            Brio.Log.Info($"Glamourer UnlockAndRevertCharacter was not Successful: {success}");
            return false;
        }

        return true;
    }

    public Task RevertCharacter(IGameObject? character)
    {
        if(IsAvailable == false || character is null)
            return Task.CompletedTask;

        Brio.Log.Debug("Starting glamourer Revert...");

        var success = _glamourerRevertCharacter.Invoke(character!.ObjectIndex);

        if(success is GlamourerApiEc.ActorNotFound && EnsureActorState(character))
            success = _glamourerRevertCharacter.Invoke(character.ObjectIndex);

        if(success == Glamourer.Api.Enums.GlamourerApiEc.InvalidKey)
        {
            Brio.Log.Info("Glamourer character was locked..");
            UnlockAndRevertCharacter(character);
            return Task.CompletedTask;
        }

        if(success == Glamourer.Api.Enums.GlamourerApiEc.Success)
        {
            Brio.Log.Debug("Glamourer revert Started");
            return _framework.RunOnTick(async () =>
            {
                await _redrawService.WaitForDrawing(character!);
                Brio.Log.Debug("Glamourer revert complete");
            }, delayTicks: 5);
        }

        Brio.Log.Info($"Glamourer RevertCharacter was not Successful: {success}");

        return Task.CompletedTask;
    }

    public Dictionary<Guid, string>? GetDesignList()
    {
        if(IsAvailable == false)
            return null;

        return _glamourerGetDesignList.Invoke();
    }

    public async Task RevertByNameAsync(string name)
    {
        if(IsAvailable == false || _dalamudService.IsZoning) return;

        await _framework.RunOnFrameworkThread(() =>
        {
            RevertByName(name);

        }).ConfigureAwait(false);
    }

    public void SetState(IGameObject? character, string? customization)
    {
        if(IsAvailable == false || string.IsNullOrEmpty(customization)) return;
        try
        {
            _glamourerApplyState.Invoke(customization, character!.ObjectIndex);
        }
        catch(Exception ex)
        {
            Brio.Log.Debug(ex, "Failed to apply Glamourer data");
        }
    }

    public void ApplyAllAsync(IGameObject? character, string? customization, Guid applicationId)
    {
        if(IsAvailable == false || string.IsNullOrEmpty(customization)) return;

        try
        {
            Brio.Log.Debug("[{appid}] Calling on IPC: GlamourerApplyAll", applicationId);
            _glamourerApplyState.Invoke(customization, character!.ObjectIndex, LockCode);
        }
        catch(Exception ex)
        {
            Brio.Log.Debug(ex, "[{appid}] Failed to apply Glamourer data", applicationId);
        }
    }

    public void RevertByName(string name)
    {
        if(IsAvailable == false || _dalamudService.IsZoning) return;

        try
        {
            _glamourerRevertByName.Invoke(name, LockCode);
            _glamourerUnlockByName.Invoke(name, LockCode);
            
        }
        catch(Exception ex)
        {
            Brio.Log.Warning(ex, "Error during Glamourer RevertByName");
        }
    }

    public async Task<string> GetCharacterCustomizationAsync(IntPtr character)
    {
        if(IsAvailable == false) return string.Empty;

        try
        {
            return await _framework.RunOnFrameworkThread(() =>
            {
                var gameObj = _gameObjects.CreateObjectReference(character);
                if(gameObj is ICharacter c)
                {
                    return _glamourerGetAllCustomization!.Invoke(c.ObjectIndex).Item2 ?? string.Empty;
                }
                return string.Empty;
            }).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    public bool ApplyDesign(Guid design, IGameObject? character)
    {
        if(IsAvailable == false || character is null)
            return false;

        var result = _glamourerApplyDesign.Invoke(design, character!.ObjectIndex);

        if(result is GlamourerApiEc.ActorNotFound && EnsureActorState(character))
            result = _glamourerApplyDesign.Invoke(design, character.ObjectIndex);

        if(result is not GlamourerApiEc.Success)
            Brio.Log.Info($"Glamourer ApplyDesign was not Successful: {result}");

        return result is GlamourerApiEc.Success;
    }

    private void OnConfigurationChanged()
        => CheckStatus();

    public override void Dispose()
    {
        _configurationService.OnConfigurationChanged -= OnConfigurationChanged;

        _glamourerInitializedSubscriber.Dispose();
        _glamourerStateFinalizedSubscriber.Dispose();

        GC.SuppressFinalize(this);
    }
}
