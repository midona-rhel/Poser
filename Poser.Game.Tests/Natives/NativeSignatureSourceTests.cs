using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Poser.Game.Tests.Natives;

/// <summary>Flags direct cleanup and model writes outside their native owners.</summary>
public sealed class NativeOwnershipSourceTests
{
    private static readonly Regex Prose = new(@"""(?:\\.|[^""\\])*""|//.*$", RegexOptions.Compiled);

    private static IEnumerable<(string Where, string Line)> ProductionLines()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Poser.Game")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var root = Path.Combine(dir.FullName, "Poser.Game");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !path.EndsWith(".g.cs", StringComparison.Ordinal)
                && !path.EndsWith(".Probe.cs", StringComparison.Ordinal)
                && !path.EndsWith(".ResetWatch.cs", StringComparison.Ordinal))
            .SelectMany(path => File.ReadLines(path).Select((line, i) =>
                ($"{Path.GetRelativePath(root, path)}:{i + 1}", line)));
    }

    [Fact]
    public void Owned_scene_object_cleanup_has_one_native_owner()
    {
        var cleanup = new Regex(@"->\s*(?:CleanupRender\s*\(|Dtor\s*\(\s*1\s*\))");
        var offenders = ProductionLines()
            .Where(x => !x.Where.Contains("OwnedSceneObjectLifetime.cs:", StringComparison.Ordinal)
                && cleanup.IsMatch(Prose.Replace(x.Line, "")))
            .Select(x => $"{x.Where}: {x.Line.Trim()}").ToList();
        Assert.True(offenders.Count == 0,
            "Use OwnedSceneObjectLifetime to clean up scene objects before destroying them.\n"
            + string.Join("\n", offenders));
    }

    [Fact]
    public void Character_model_mutations_have_one_native_owner()
    {
        var assignment = new Regex(@"(?:ModelContainer\s*\.\s*ModelCharaId|->Models\s*\[[^\]]+\])\s*=(?!=)");
        var refCountWrite = new Regex(@"\bRefCount\s*(?:[+*/-]?=(?!=)|\+\+|--)");
        var offenders = ProductionLines()
            .Where(x =>
            {
                var code = Prose.Replace(x.Line, "");
                return refCountWrite.IsMatch(code)
                    || (assignment.IsMatch(code) && !x.Where.Contains("CharacterModelNative.cs:", StringComparison.Ordinal));
            })
            .Select(x => $"{x.Where}: {x.Line.Trim()}").ToList();
        Assert.True(offenders.Count == 0,
            "Character model writes must use CharacterModelNative. Reference counts must use native lifetime operations.\n"
            + string.Join("\n", offenders));
    }
}
