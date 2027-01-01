using System;

namespace Poser.UI.Widgets;

/// <summary>Reserve the existing space for brief work. Results and errors bypass this delay.</summary>
internal struct ProgressDelay
{
    private long? _started;

    public bool Show(bool pending)
    {
        if (!pending)
        {
            _started = null;
            return false;
        }
        var now = Environment.TickCount64;
        return now - (_started ??= now) >= 300;
    }
}
