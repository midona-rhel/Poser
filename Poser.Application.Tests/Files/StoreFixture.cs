using System;
using System.IO;

namespace Poser.Application.Tests.Files;

internal sealed class StoreFixture(string fileName = "pose.pose") : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("poser-store-").FullName;
    public string Path => System.IO.Path.Combine(Root, fileName);

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
