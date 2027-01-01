using System;
using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using Poser.Application.Input;
using Poser.Domain.Preferences;

namespace Poser.Game.Input;

/// <summary>
/// Detours the game's keyboard-message processor so a handler can take a
/// message before the game's keybinds read it. A handled message skips the
/// original processor; clearing a key state later in the frame is too late.
/// </summary>
public sealed unsafe class KeyEventHook : IKeyEvents, IDisposable
{
    private const string InputNotificationSignature =
        Poser.Game.Natives.NativeSignatures.KeyboardDevice_ProcessKeyboardInputMessage;
    private const uint WmKeyDown = 0x100;
    private const uint WmKeyUp = 0x101;
    private const uint WmSysKeyDown = 0x104;
    private const uint WmSysKeyUp = 0x105;

    // KeyboardDevice.ProcessKeyboardInputMessage is void with pointer-sized
    // WPARAM/LPARAM, not the return-value ABI of a Windows window procedure.
    private delegate void InputNotificationDelegate(nint hWnd, uint message, nint wParam, nint lParam);

    private readonly Hook<InputNotificationDelegate>? _hook;
    private readonly IPluginLog _log;

    public event KeyEventHandler? KeyEvent;

    public bool Available { get; private set; }

    public KeyEventHook(ISigScanner sigScanner, IGameInteropProvider hooks, IPluginLog log)
    {
        _log = log;
        try
        {
            _hook = hooks.HookFromAddress<InputNotificationDelegate>(
                sigScanner.ScanText(InputNotificationSignature), InputNotificationDetour);
            _hook.Enable();
            Available = true;
        }
        catch (Exception ex)
        {
            _hook?.Dispose();
            _log.Warning($"KeyEventHook: input notification unavailable, chords are polled: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (!Available)
            return;
        Available = false;
        _hook!.Dispose();
    }

    private void InputNotificationDetour(nint hWnd, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (DecodeKeyMessage(message, lParam) is { } kind
                && KeyEvent is { } handlers
                && (kind == KeyEventKind.Released || !TextInputActive()))
            {
                var key = (KeyCode)(int)wParam;
                bool handled = false;
                foreach (KeyEventHandler handler in handlers.GetInvocationList())
                    handled |= handler(key, kind);
                if (handled)
                    return;
            }
        }
        catch (Exception ex)
        {
            _log.Error($"KeyEventHook: handler failed: {ex}");
        }
        _hook!.Original(hWnd, message, wParam, lParam);
    }

    // Alt chords arrive as WM_SYSKEY*, not WM_KEY*. Both families carry
    // the previous-key-state flag in bit 30; bit 29 is Alt context, not repeat.
    // Decode only: unbound/system keys still reach the original processor.
    internal static KeyEventKind? DecodeKeyMessage(uint message, nint lParam) =>
        message switch
        {
            WmKeyUp or WmSysKeyUp => KeyEventKind.Released,
            WmKeyDown or WmSysKeyDown => (lParam & ((nint)1 << 30)) != 0
                ? KeyEventKind.Held : KeyEventKind.Down,
            _ => null,
        };

    /// <summary>The game's own text input (chat, a name field) owns every
    /// key while it is active; nothing is raised then.</summary>
    private static bool TextInputActive()
    {
        var module = UIModule.Instance();
        if (module == null)
            return false;
        var atk = module->GetRaptureAtkModule();
        return atk != null && atk->AtkModule.IsTextInputActive();
    }
}
