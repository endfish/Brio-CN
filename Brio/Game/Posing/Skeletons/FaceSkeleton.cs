using Brio.Core;
using System;
using System.Text.RegularExpressions;

namespace Brio.Game.Posing.Skeletons;

// Copy only the face bind data while Brio is already reading this skeleton.
// Search, frame scrubbing and the catalog never walk live game pointers.
internal sealed record FaceSkeleton(int Partial, string Directory, FaceJoint[] Joints, bool HasTongue)
{
    internal static unsafe FaceSkeleton? Read(PartialSkeleton part)
    {
        var pose = part.GetBestPose();
        if(pose == null || pose->Skeleton == null) return null;
        var sk = pose->Skeleton;
        var count = sk->Bones.Length;
        if(count is < 3 or > 512 || sk->ReferencePose.Data == null || sk->ReferencePose.Length < count
            || sk->ParentIndices.Data == null || sk->ParentIndices.Length < count)
            return null;
        // The Havok name is often just "skeleton". The resolved SKLB contains
        // the EST face id, which need not equal the character creation face.
        var game = part.Skeleton.GameSkeleton;
        var name = sk->Name.String ?? "";
        if(game != null && (uint)part.Id < game->PartialSkeletonCount && game->SkeletonResourceHandles != null)
        {
            var handle = game->SkeletonResourceHandles[part.Id];
            if(handle != null && handle->FileName.Length is > 0 and <= 1024)
                name = handle->FileName.ToString() + "|" + name;
        }
        var match = Regex.Match(name.ToLowerInvariant(), @"(c[0-9]{4})(f[0-9]{4})");
        if(!match.Success) return null;
        var joints = new FaceJoint[count];
        for(int i = 0; i < count; i++)
        {
            var parent = sk->ParentIndices[i];
            if(part.GetBone(i) is not { } bone || i > 0 && (uint)parent >= i) return null;
            joints[i] = new(bone.Name, parent, (Transform)sk->ReferencePose[i]);
        }
        var path = $"chara/human/{match.Groups[1].Value}/animation/{match.Groups[2].Value}/";
        return new(part.Id, path, joints, part.GetBone("j_f_bero_03") is not null);
    }
}
