using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Poser.Domain.Animation;
using Poser.Domain.Identity;
using Poser.Game.Core;
using Poser.Game.Natives;

namespace Poser.Game.Animation;

/// <summary>Stops GPose from replaying recorded motion over a stance or full-body animation.</summary>
internal sealed unsafe class GPoseMotionRecords
{
    // EventGPoseController.FindActorRecord (patchcheck): the actor's 0xC0 record, or null.
    private delegate byte* FindActorRecordDelegate(nint controller, Character* actor);
    private readonly FindActorRecordDelegate? _find;

    private const int RecordSize = NativeFields.GPoseActorRecord_Size;
    private const int KindOffset = NativeFields.GPoseActorRecord_Kind;    // patchcheck GPoseActorRecord.Kind: 1 emote, 2 action, 3 other
    private const int ActorOffset = NativeFields.GPoseActorRecord_Actor;   // patchcheck GPoseActorRecord.Actor
    private const int IdOffset = NativeFields.GPoseActorRecord_Id;         // patchcheck GPoseActorRecord.Id: the recorded motion

    // A stance has no full-body capture. Resetting a layer above it must
    // leave the recording disabled until the stance itself is restored.
    private sealed record Taken(nint Address, nint Record, uint EntityId, byte[] Bytes, BaseAnimationCapture? FullBody);
    private readonly Dictionary<ActorId, Taken> _taken = new();

    public GPoseMotionRecords(ISigScanner scanner, IPluginLog log)
    {
        try
        {
            if (scanner.TryScanText(Poser.Game.Natives.NativeSignatures.EventGPoseController_FindActorRecord, out var find)
                && find != 0)
                _find = Marshal.GetDelegateForFunctionPointer<FindActorRecordDelegate>(find);
            else
                log.Warning("Animation: the GPose motion record lookup was not found; a recorded GPose emote can replace Poser's.");
        }
        catch (Exception ex)
        {
            log.Warning($"Animation: the GPose motion record lookup failed ({ex.Message}).");
        }
    }

    private byte* Record(Character* character)
    {
        nint controller = GPoseObjectTable.ControllerAddress();
        if (_find == null || controller == 0)
            return null;
        byte* record = _find(controller, character);
        return record != null && *(Character**)(record + ActorOffset) == character ? record : null;
    }

    internal bool TakeOver(ActorId actor, Character* character, bool stance = false)
    {
        if (AnimationNativeState.IsRealPlayer(character))
            return false;
        byte* record = Record(character);
        // A motion without an id cannot be distinguished from an empty record on reset.
        if (record == null || record[KindOffset] == 0 || *(uint*)(record + IdOffset) == 0)
            return false;
        _taken[actor] = new Taken((nint)character, (nint)record, character->GameObject.EntityId,
            new ReadOnlySpan<byte>(record, RecordSize).ToArray(), stance ? null : AnimationNativeState.CaptureBase(character));
        record[KindOffset] = 0;
        return true;
    }

    internal void GiveBack(ActorId actor, Character* character, BaseAnimationCapture? fullBody = null)
    {
        if (!_taken.TryGetValue(actor, out var saved) || saved.FullBody != fullBody)
            return;
        _taken.Remove(actor);
        if (saved.Address != (nint)character || saved.EntityId != character->GameObject.EntityId)
            return;
        byte* record = Record(character);
        if ((nint)record == saved.Record && record[KindOffset] == 0 &&
            *(uint*)(record + IdOffset) == BitConverter.ToUInt32(saved.Bytes, IdOffset))
            saved.Bytes.CopyTo(new Span<byte>(record, RecordSize));
    }

    internal void Forget(ActorId actor) => _taken.Remove(actor);
}
