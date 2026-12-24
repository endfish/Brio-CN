using Brio.Game.Actor.Extensions;
using Brio.Game.Actor.Interop;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Lumina.Excel.Sheets;
using DalamudCharacter = Dalamud.Game.ClientState.Objects.Types.ICharacter;

namespace Brio.Game.Actor.Appearance;

public struct ActorAppearance()
{
    public int ModelCharaId;
    public ushort Facewear;
    public ActorWeapons Weapons = new();
    public ActorEquipment Equipment = new();
    public ActorCustomize Customize = new();
    public ActorRuntimeOptions Runtime = new();
    public ActorExtendedAppearance ExtendedAppearance = new();

    public unsafe static ActorAppearance FromCharacter(DalamudCharacter character)
    {
        var native = character.Native();
        ActorAppearance actorAppearance = new()
        {
            ModelCharaId = native->ModelContainer.ModelCharaId
        };

        actorAppearance.Weapons.MainHand = native->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).ModelId;
        actorAppearance.Weapons.OffHand = native->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand).ModelId;

        fixed(EquipmentModelId* slot = native->DrawData.EquipmentModelIds)
        {
            actorAppearance.Equipment = *(ActorEquipment*)slot;
        }

        actorAppearance.Facewear = native->DrawData.GlassesIds[0]; //character.BrioDrawData()->Facewear;

        actorAppearance.Customize = *(ActorCustomize*)&native->DrawData.CustomizeData;

        actorAppearance.Runtime.IsHatHidden = native->DrawData.IsHatHidden;
        actorAppearance.Runtime.IsVisorToggled = native->DrawData.IsVisorToggled;
        actorAppearance.Runtime.IsVieraEarsHidden = native->DrawData.VieraEarsHidden;

        actorAppearance.Runtime.IsMainHandHidden = character.GetWeaponDrawObjectData(ActorEquipSlot.MainHand)->IsHidden;
        actorAppearance.Runtime.IsOffHandHidden = character.GetWeaponDrawObjectData(ActorEquipSlot.OffHand)->IsHidden;
        actorAppearance.Runtime.IsPropHandHidden = character.GetWeaponDrawObjectData(ActorEquipSlot.Prop)->IsHidden;

        actorAppearance.ExtendedAppearance.Transparency = native->Alpha;

        var charaBase = character.GetCharacterBase();
        if(charaBase != null)
        {
            actorAppearance.ExtendedAppearance.CharacterTint = charaBase->Tint;
            actorAppearance.ExtendedAppearance.Wetness = charaBase->Wetness;
            actorAppearance.ExtendedAppearance.WetnessDepth = charaBase->WetnessDepth;

            actorAppearance.ExtendedAppearance.HeightMultiplier = charaBase->ScaleFactor2;
        }

        charaBase = character.GetWeaponCharacterBase(ActorEquipSlot.MainHand);
        if(charaBase != null)
            actorAppearance.ExtendedAppearance.MainHandTint = charaBase->Tint;

        charaBase = character.GetWeaponCharacterBase(ActorEquipSlot.OffHand);
        if(charaBase != null)
            actorAppearance.ExtendedAppearance.OffHandTint = charaBase->Tint;

        return actorAppearance;
    }

    public static ActorAppearance FromModelChara(int modelId)
    {
        ActorAppearance actorAppearance = new()
        {
            ModelCharaId = modelId
        };
        return actorAppearance;
    }

    public static ActorAppearance FromBNpc(BNpcBase npc)
    {
        ActorAppearance actorAppearance = new()
        {
            ModelCharaId = (int)npc.ModelChara.RowId
        };


        if(npc.BNpcCustomize.RowId != 0 && npc.BNpcCustomize.ValueNullable is not null)
        {
            actorAppearance.Customize = FromBNpcCustomize(npc.BNpcCustomize.Value!);
        }

        if(npc.NpcEquip.RowId != 0 && npc.NpcEquip.ValueNullable is not null)
        {
            var (mainHand, offHand, equipment) = FromNpcEquip(npc.NpcEquip.Value!);
            actorAppearance.Weapons.MainHand = mainHand;
            actorAppearance.Weapons.OffHand = offHand;
            actorAppearance.Equipment = equipment;
        }

        // TODO: Can NPCs have facewear?
        actorAppearance.Facewear = 0;

        return actorAppearance;
    }

    public static ActorAppearance FromTransformation(Transformation transformation)
    {
        ActorAppearance actorAppearance = new()
        {
            ModelCharaId = (int)transformation.Model.RowId
        };

        if(transformation.BNpcCustomize.RowId != 0 && transformation.BNpcCustomize.ValueNullable is not null)
        {
            actorAppearance.Customize = FromBNpcCustomize(transformation.BNpcCustomize.Value!);
        }

        if(transformation.NpcEquip.RowId != 0 && transformation.NpcEquip.ValueNullable is not null)
        {
            var (mainHand, offHand, equipment) = FromNpcEquip(transformation.NpcEquip.Value!);
            actorAppearance.Weapons.MainHand = mainHand;
            actorAppearance.Weapons.OffHand = offHand;
            actorAppearance.Equipment = equipment;
        }

        // Transformation actions, VFX and scale are runtime behavior and are
        // intentionally not part of the imported actor appearance.
        return actorAppearance;
    }

    public static ActorAppearance FromENpc(ENpcBase npc)
    {
        ActorAppearance actorAppearance = new()
        {
            ModelCharaId = (int)npc.ModelChara.RowId
        };

        actorAppearance.Customize.Race = (Races)npc.Race.RowId;
        actorAppearance.Customize.Gender = (Genders)npc.Gender;
        actorAppearance.Customize.BodyType = (BodyTypes)npc.BodyType;
        actorAppearance.Customize.Tribe = (Tribes)npc.Tribe.RowId;
        actorAppearance.Customize.Height = npc.Height;
        actorAppearance.Customize.FaceType = npc.Face;
        actorAppearance.Customize.HairStyle = npc.HairStyle;
        actorAppearance.Customize.HasHighlights = npc.HairHighlight;
        actorAppearance.Customize.SkinTone = npc.SkinColor;
        actorAppearance.Customize.REyeColor = npc.EyeHeterochromia;
        actorAppearance.Customize.HairColor = npc.HairColor;
        actorAppearance.Customize.HairHighlightColor = npc.HairHighlightColor;
        actorAppearance.Customize.FaceFeatures = (FacialFeature)npc.FacialFeature;
        actorAppearance.Customize.FaceFeaturesColor = npc.FacialFeatureColor;
        actorAppearance.Customize.Eyebrows = npc.Eyebrows;
        actorAppearance.Customize.LEyeColor = npc.EyeColor;
        actorAppearance.Customize.EyeShape = npc.EyeShape;
        actorAppearance.Customize.NoseShape = npc.Nose;
        actorAppearance.Customize.JawShape = npc.Jaw;
        actorAppearance.Customize.LipStyle = npc.Mouth;
        actorAppearance.Customize.LipColor = npc.LipColor;
        actorAppearance.Customize.RaceFeatureSize = npc.BustOrTone1;
        actorAppearance.Customize.RaceFeatureType = npc.ExtraFeature1;
        actorAppearance.Customize.BustSize = npc.ExtraFeature2OrBust;
        actorAppearance.Customize.Facepaint = npc.FacePaint;
        actorAppearance.Customize.FacePaintColor = npc.FacePaintColor;

        // The equipment reference is a complete fallback set, not a layer under the inline equipment.
        if(npc.ModelBody == 0 && npc.ModelLegs == 0 && npc.NpcEquip.RowId != 0 && npc.NpcEquip.ValueNullable is { } set)
        {
            (actorAppearance.Weapons.MainHand, actorAppearance.Weapons.OffHand, actorAppearance.Equipment) = FromNpcEquip(set);
            return actorAppearance;
        }

        actorAppearance.Weapons.MainHand = new()
        {
            Value = npc.ModelMainHand,
            Stain0 = (byte)npc.DyeMainHand.RowId,
            Stain1 = (byte)npc.Dye2MainHand.RowId,
        };
        actorAppearance.Weapons.OffHand = new()
        {
            Value = npc.ModelOffHand,
            Stain0 = (byte)npc.DyeOffHand.RowId,
            Stain1 = (byte)npc.Dye2OffHand.RowId,
        };
        actorAppearance.Equipment.Head = new()
        {
            Value = npc.ModelHead,
            Stain0 = (byte)npc.DyeHead.RowId,
            Stain1 = (byte)npc.Dye2Head.RowId,
        };
        actorAppearance.Equipment.Top = new()
        {
            Value = npc.ModelBody,
            Stain0 = (byte)npc.DyeBody.RowId,
            Stain1 = (byte)npc.Dye2Body.RowId,
        };
        actorAppearance.Equipment.Arms = new()
        {
            Value = npc.ModelHands,
            Stain0 = (byte)npc.DyeHands.RowId,
            Stain1 = (byte)npc.Dye2Hands.RowId,
        };
        actorAppearance.Equipment.Legs = new()
        {
            Value = npc.ModelLegs,
            Stain0 = (byte)npc.DyeLegs.RowId,
            Stain1 = (byte)npc.Dye2Legs.RowId,
        };
        actorAppearance.Equipment.Feet = new()
        {
            Value = npc.ModelFeet,
            Stain0 = (byte)npc.DyeFeet.RowId,
            Stain1 = (byte)npc.Dye2Feet.RowId,
        };
        actorAppearance.Equipment.Ear = new()
        {
            Value = npc.ModelEars,
            Stain0 = (byte)npc.DyeEars.RowId,
            Stain1 = (byte)npc.Dye2Ears.RowId,
        };
        actorAppearance.Equipment.Neck = new()
        {
            Value = npc.ModelNeck,
            Stain0 = (byte)npc.DyeNeck.RowId,
            Stain1 = (byte)npc.Dye2Neck.RowId,
        };
        actorAppearance.Equipment.Wrist = new()
        {
            Value = npc.ModelWrists,
            Stain0 = (byte)npc.DyeWrists.RowId,
            Stain1 = (byte)npc.Dye2Wrists.RowId,
        };
        actorAppearance.Equipment.RFinger = new()
        {
            Value = npc.ModelRightRing,
            Stain0 = (byte)npc.DyeRightRing.RowId,
            Stain1 = (byte)npc.Dye2RightRing.RowId,
        };
        actorAppearance.Equipment.LFinger = new()
        {
            Value = npc.ModelLeftRing,
            Stain0 = (byte)npc.DyeLeftRing.RowId,
            Stain1 = (byte)npc.Dye2LeftRing.RowId,
        };

        // TODO: Can NPCs have facewear?
        // yes? but I don't know where they are in the sheet, Probably one of the unknowns. I will look later
        actorAppearance.Facewear = 0;

        return actorAppearance;
    }

    private static ActorCustomize FromBNpcCustomize(BNpcCustomize customize)
    {
        ActorCustomize actorCustomize = new();

        actorCustomize.Race = (Races)customize.Race.RowId;
        actorCustomize.Gender = (Genders)customize.Gender;
        actorCustomize.BodyType = (BodyTypes)customize.BodyType;
        actorCustomize.Tribe = (Tribes)customize.Tribe.RowId;
        actorCustomize.Height = customize.Height;
        actorCustomize.FaceType = customize.Face;
        actorCustomize.HairStyle = customize.HairStyle;
        actorCustomize.HasHighlights = customize.HairHighlight;
        actorCustomize.SkinTone = customize.SkinColor;
        actorCustomize.REyeColor = customize.EyeHeterochromia;
        actorCustomize.HairColor = customize.HairColor;
        actorCustomize.HairHighlightColor = customize.HairHighlightColor;
        actorCustomize.FaceFeatures = (FacialFeature)customize.FacialFeature;
        actorCustomize.FaceFeaturesColor = customize.FacialFeatureColor;
        actorCustomize.Eyebrows = customize.Eyebrows;
        actorCustomize.LEyeColor = customize.EyeColor;
        actorCustomize.EyeShape = customize.EyeShape;
        actorCustomize.NoseShape = customize.Nose;
        actorCustomize.JawShape = customize.Jaw;
        actorCustomize.LipStyle = customize.Mouth;
        actorCustomize.LipColor = customize.LipColor;
        actorCustomize.RaceFeatureSize = customize.BustOrTone1;
        actorCustomize.RaceFeatureType = customize.ExtraFeature1;
        actorCustomize.BustSize = customize.ExtraFeature2OrBust;
        actorCustomize.Facepaint = customize.FacePaint;
        actorCustomize.FacePaintColor = customize.FacePaintColor;

        return actorCustomize;
    }

    private static (WeaponModelId, WeaponModelId, ActorEquipment) FromNpcEquip(NpcEquip npcEquip)
    {
        var equipment = new ActorEquipment();
        var mainHand = new WeaponModelId();
        var offHand = new WeaponModelId();

        equipment.Head.Value = npcEquip.ModelHead;
        equipment.Head.Stain0 = (byte)npcEquip.DyeHead.RowId;
        equipment.Head.Stain1 = (byte)npcEquip.Dye2Head.RowId;
        equipment.Top.Value = npcEquip.ModelBody;
        equipment.Top.Stain0 = (byte)npcEquip.DyeBody.RowId;
        equipment.Top.Stain1 = (byte)npcEquip.Dye2Body.RowId;
        equipment.Arms.Value = npcEquip.ModelHands;
        equipment.Arms.Stain0 = (byte)npcEquip.DyeHands.RowId;
        equipment.Arms.Stain1 = (byte)npcEquip.Dye2Hands.RowId;
        equipment.Legs.Value = npcEquip.ModelLegs;
        equipment.Legs.Stain0 = (byte)npcEquip.DyeLegs.RowId;
        equipment.Legs.Stain1 = (byte)npcEquip.Dye2Legs.RowId;
        equipment.Feet.Value = npcEquip.ModelFeet;
        equipment.Feet.Stain0 = (byte)npcEquip.DyeFeet.RowId;
        equipment.Feet.Stain1 = (byte)npcEquip.Dye2Feet.RowId;
        equipment.Ear.Value = npcEquip.ModelEars;
        equipment.Ear.Stain0 = (byte)npcEquip.DyeEars.RowId;
        equipment.Ear.Stain1 = (byte)npcEquip.Dye2Ears.RowId;
        equipment.Neck.Value = npcEquip.ModelNeck;
        equipment.Neck.Stain0 = (byte)npcEquip.DyeNeck.RowId;
        equipment.Neck.Stain1 = (byte)npcEquip.Dye2Neck.RowId;
        equipment.Wrist.Value = npcEquip.ModelWrists;
        equipment.Wrist.Stain0 = (byte)npcEquip.DyeWrists.RowId;
        equipment.Wrist.Stain1 = (byte)npcEquip.Dye2Wrists.RowId;
        equipment.RFinger.Value = npcEquip.ModelRightRing;
        equipment.RFinger.Stain0 = (byte)npcEquip.DyeRightRing.RowId;
        equipment.RFinger.Stain1 = (byte)npcEquip.Dye2RightRing.RowId;
        equipment.LFinger.Value = npcEquip.ModelLeftRing;
        equipment.LFinger.Stain0 = (byte)npcEquip.DyeLeftRing.RowId;
        equipment.LFinger.Stain1 = (byte)npcEquip.Dye2LeftRing.RowId;

        mainHand.Value = npcEquip.ModelMainHand;
        mainHand.Stain0 = (byte)npcEquip.DyeMainHand.RowId;
        mainHand.Stain1 = (byte)npcEquip.Dye2MainHand.RowId;
        offHand.Value = npcEquip.ModelOffHand;
        offHand.Stain0 = (byte)npcEquip.DyeOffHand.RowId;
        offHand.Stain1 = (byte)npcEquip.Dye2OffHand.RowId;

        return (mainHand, offHand, equipment);
    }
}

public struct ActorAppearanceExtended
{
    public ActorAppearance Appearance;
    public BrioHuman.ShaderParams? ShaderParams;
}
