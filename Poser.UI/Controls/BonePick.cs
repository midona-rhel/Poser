using System;
using Dalamud.Bindings.ImGui;
using Poser.Domain.Identity;
using Poser.UI.Widgets;

namespace Poser.UI.Controls;

/// <summary>One crosshair button owns viewport clicks until a bone is picked
/// or the button disappears. Ctrl keeps a multiple pick open.</summary>
public sealed class BonePick
{
    private Action<BoneId>? _onPick;
    private object? _owner;
    private SelectionId _target;
    private int _lastFrame;
    private bool _multi;

    public bool Active => _onPick != null;
    public ActorId? OnlyActor { get; private set; }

    public void Button(PageForm.ActionScope actions, object owner, SelectionId target, bool multi,
        Action<BoneId> onPick, ActorId? onlyActor, string help, bool disabled = false)
    {
        if (ReferenceEquals(_owner, owner))
        {
            if (disabled || _target != target || OnlyActor != onlyActor)
                Cancel();
            else
            {
                _lastFrame = ImGui.GetFrameCount();
                _onPick = onPick;
            }
        }
        actions.IconButton(TablerIcon.Crosshair, () =>
        {
            _owner = owner;
            _target = target;
            _lastFrame = ImGui.GetFrameCount();
            OnlyActor = onlyActor;
            _multi = multi;
            _onPick = onPick;
        }, disabled, help);
    }

    // The overlay can draw before the Inspector, so its previous frame counts.
    internal void Pump(bool visible)
    {
        if (Active && (!visible || ImGui.GetFrameCount() - _lastFrame > 1))
            Cancel();
    }

    public void Take(BoneId bone, bool keepGoing)
    {
        var pick = _onPick;
        if (!_multi || !keepGoing)
            Cancel();
        pick?.Invoke(bone);
    }

    public void Cancel()
    {
        _owner = null;
        OnlyActor = null;
        _onPick = null;
    }
}
