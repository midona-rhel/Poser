using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Poser.UI;

internal readonly record struct SidebarVisibilityPlan(
    float EyeOpacity,
    Vector2 PupilCenter,
    float PupilRadius,
    float PupilOpacity);
