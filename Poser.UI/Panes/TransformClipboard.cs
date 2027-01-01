using Poser.Domain.Transforms;

namespace Poser.UI;

/// <summary>Inspectors share copied transforms. Bone coordinates are relative to the model and actor coordinates are relative to the world.</summary>
public sealed class TransformClipboard
{
    public Transform? Actor { get; set; }
    public Transform? Bone { get; set; }
}
