using System;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using static Poser.UI.Widgets.PageForm;

namespace Poser.UI;

public partial class PoseInspectorPane
{
    // Bone or Scene entity was chosen in the Target dropdown and nothing is picked yet.
    private (TransformTargetId Target, IkTargetMode Mode)? _targetPicking;

    /// <summary>The current target stays in effect until the user picks a bone or scene entity.</summary>
    private void DrawIkTarget(FormScope form, BoneId endpoint, TransformTargetId target,
        IkChainConfig config, Action<IkTargetMode> set, Action<bool> keepRotation)
    {
        bool fabrik = config.Solver is IkSolver.Fabrik or IkSolver.Rope && config.Fabrik != null;
        var current = fabrik ? config.Fabrik!.Handle.Mode : config.TargetMode;
        var shown = _targetPicking is { } pick && pick.Target == target ? pick.Mode : current;
        void Choose(int next)
        {
            var mode = (IkTargetMode)next;
            if (mode is IkTargetMode.Bone or IkTargetMode.Entity)
            {
                _targetPicking = (target, mode);
                return;
            }
            _targetPicking = null;
            if (fabrik) _notices.Report(_ikPort.SetFabrikTarget(target, mode), "Target");
            else set(mode);
        }

        const string help = "Follow the actor, hold a world position or follow a bone or scene entity.";
        if (config.Solver == IkSolver.TwoJoint)
            form.Dropdown("Target", TargetModeItems, (int)shown, Choose, help: help);
        else
            form.Pair("Target", cell => cell.Dropdown("##ik-target", TargetModeItems, (int)shown, Choose, help: help),
                "Keep rotation", cell => cell.Switch("##ik-rotation", config.HoldRotation, keepRotation,
                    disabled: current == IkTargetMode.Actor, help: "Keep the tip aligned with the target."));

        if (shown == IkTargetMode.Bone) DrawIkBoneTarget(form, endpoint, target, fabrik);
        else if (shown == IkTargetMode.Entity) DrawIkEntityTarget(form, target, fabrik);
    }
}
