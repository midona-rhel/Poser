using System.Numerics;

namespace Poser.UI;

public sealed partial class PoseLibraryPane
{
    public void DrawInfoRail(Vector2 origin, Vector2 size)
    {
        int selected = _vm.Selected;
        var tile = (uint)selected < (uint)_vm.Tiles.Count ? _vm.Tiles[selected] : null;
        _details.Draw(origin, size, tile, _type == LibraryType.Objects);
    }
}
