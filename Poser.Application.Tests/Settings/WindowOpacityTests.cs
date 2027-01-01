using Poser.Documents.Config;
using Xunit;

namespace Poser.Application.Tests.Settings;

public sealed class WindowOpacityTests
{
    [Fact]
    public void Window_opacity_respects_the_slider_range_and_recovers_invalid_settings()
    {
        foreach (var (input, expected) in new[] { (0.1f, 0.25f), (0.25f, 0.25f), (0.38f, 0.38f), (1.1f, 1f), (float.NaN, 1f) })
        {
            var ui = new UIConfiguration { FillOpacity = input };
            Assert.Equal(expected, ui.FillOpacity);
        }
    }
}
