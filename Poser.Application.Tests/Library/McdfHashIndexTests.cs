using Poser.Application.Tests.Files;
using System.IO;
using System.Security.Cryptography;
using Poser.Documents.Library;

namespace Poser.Application.Tests.Library;

public sealed class McdfHashIndexTests
{
    [Fact]
    public void A_package_replaced_in_place_cannot_serve_its_old_digest()
    {
        using var fixture = new StoreFixture();
        var first = new byte[] { 1, 2, 3 };
        var second = new byte[] { 4, 5, 6 };
        string path = Path.Combine(fixture.Root, "package.mcdf");
        File.WriteAllBytes(path, first);

        var token = TestContext.Current.CancellationToken;
        var index = new McdfHashIndex(() => fixture.Root);
        Assert.Equal(path, index.Find(Digest(first), token));

        var stamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllBytes(path, second);
        File.SetLastWriteTimeUtc(path, stamp);

        Assert.Equal(path, index.Find(Digest(second), token));
        Assert.Null(index.Find(Digest(first), token));
    }

    private static string Digest(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));
}
