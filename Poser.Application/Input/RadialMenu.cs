using Poser.Documents.Config;

namespace Poser.Application.Input;

/// <summary>A direction runs its action unless it has children. Each menu has eight directions.</summary>
public sealed class RadialMenu
{
    private readonly Dictionary<string, string[]> _children = new();
    public string[] Root { get; }
    public string Path { get; private set; } = "";
    public string[] Items => Path.Length == 0 ? Root : _children[Path];
    public string Title => Path.Length == 0 ? "Actions" : At(Path[..^1])[Path[^1] - '0'];

    public RadialMenu(UIConfiguration settings)
    {
        Root = Copy(settings.RadialActions);
        foreach (var (path, items) in settings.RadialSubmenus)
            if (path.Length > 0 && items != null)
                _children[path] = Copy(items);
    }

    private static string[] Copy(string[]? items) =>
        Enumerable.Range(0, 8).Select(i => items?.ElementAtOrDefault(i) ?? "").ToArray();

    private string[] At(string path) => path.Length == 0 ? Root : _children[path];

    public Dictionary<string, string[]> Submenus() =>
        _children.Where(pair => pair.Value.Any(id => id.Length > 0))
            .ToDictionary(pair => pair.Key, pair => Copy(pair.Value));

    public bool HasChildren(int slot) =>
        _children.TryGetValue(Path + slot, out var children) && children.Any(id => id.Length > 0);

    public void EditChildren(int slot)
    {
        if (Items[slot].Length == 0) return;
        Path += slot;
        if (!_children.ContainsKey(Path)) _children[Path] = Copy(null);
    }

    public void Assign(int slot, string id)
    {
        Items[slot] = id;
        if (id.Length > 0) return;
        foreach (var path in _children.Keys.Where(key => key.StartsWith(Path + slot, StringComparison.Ordinal)).ToArray())
            _children.Remove(path);
    }

    public void Back()
    {
        if (Path.Length > 0) Path = Path[..^1];
    }

    public string? Choose(int slot)
    {
        if (slot < 0 || slot >= Items.Length || Items[slot].Length == 0) return null;
        if (!HasChildren(slot)) return Items[slot];
        Path += slot;
        return null;
    }
}
