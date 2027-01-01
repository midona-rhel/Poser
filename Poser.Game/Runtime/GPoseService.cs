using System;
using Dalamud.Plugin.Services;
using Poser.Application.Lifecycle;
using Poser.Domain.Operations;
using Poser.Game.Posing;
using Poser.Application.Events;
using Poser.Game.Core;

namespace Poser.Game;

/// <summary>Observe GPose changes on the framework thread. Finish autosave cleanup
/// and restore actors before publishing the state change that removes them.</summary>
public class GPoseService : IGPoseService
{
    private readonly IClientState _clientState;
    private readonly IFramework _framework;
    private readonly IEventBus _eventBus;
    private readonly IPluginLog _log;
    private readonly SessionLifecycleCoordinator _lifecycle;
    private readonly Func<PoseImportCapture>? _importControl;
    private readonly IObjectTable? _objects;
    private int _entryDiagnosticTicks;
    private readonly object _stateGate = new();

    private bool _lastGPoseState = false;
    private bool _sessionActive;
    private bool _unloadExitHandled;
    private bool _closing;

    public bool IsGPosing => _clientState.IsGPosing;

    public GPoseService(
        IClientState clientState,
        IFramework framework,
        IEventBus eventBus,
        IPluginLog log,
        SessionLifecycleCoordinator lifecycle,
        Func<PoseImportCapture>? importControl = null,
        IObjectTable? objects = null)
    {
        _clientState = clientState;
        _framework = framework;
        _eventBus = eventBus;
        _log = log;
        _lifecycle = lifecycle;
        _importControl = importControl;
        _objects = objects;

        _framework.Update += OnFrameworkUpdate;
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (!framework.IsInFrameworkUpdateThread)
        {
            _log.Error(
                "GPose state observation skipped: callback was not on the framework update thread.");
            return;
        }

        lock (_stateGate)
        {
            if (_closing)
                return;

            var currentState = _clientState.IsGPosing;
            if (currentState && _entryDiagnosticTicks > 0 && --_entryDiagnosticTicks == 0)
                Diagnostics.GPoseTransitionLog.Snapshot(_log, "enter+10-updates", _objects);

            if (currentState == _lastGPoseState)
                return;

            _lastGPoseState = currentState;
            if (currentState)
            {
                Diagnostics.GPoseTransitionLog.Snapshot(_log, "enter-observed", _objects);
                _entryDiagnosticTicks = 10;
                var generation = _lifecycle.OnGposeEntered();
                if (!generation.HasValue)
                    return;

                _sessionActive = true;
                _unloadExitHandled = false;
                _eventBus.Publish(new GPoseStateChangedEvent(true));
                Diagnostics.GPoseTransitionLog.Snapshot(_log, "enter-handlers-complete", _objects);
            }
            else
            {
                if (ProcessExitEdge())
                {
                    _eventBus.Publish(new GPoseStateChangedEvent(false));
                    Diagnostics.GPoseTransitionLog.Snapshot(_log, "exit-handlers-complete", _objects);
                }
            }
        }
    }

    /// <summary>
    /// Host unload entry point. It must run before the service provider starts
    /// disposing graph/session collaborators, and it deliberately shares the
    /// normal edge so unload cannot duplicate the false GPose notification.
    /// </summary>
    public void ExitForUnload()
    {
        if (!_framework.IsInFrameworkUpdateThread)
        {
            _log.Error("Plugin unload GPose exit was not requested on the framework thread.");
            return;
        }

        lock (_stateGate)
        {
            _closing = true;
            if (_unloadExitHandled)
                return;
            if (!_sessionActive && !_clientState.IsGPosing)
                return;

            _unloadExitHandled = true;
            _lastGPoseState = false;
            if (!_sessionActive)
            {
                if (!_lifecycle.OnGposeEntered().HasValue)
                    return;
                _sessionActive = true;
            }

            if (ProcessExitEdge())
                _eventBus.Publish(new GPoseStateChangedEvent(false));
        }
    }

    private bool ProcessExitEdge()
    {
        if (!_sessionActive)
            return false;

        _entryDiagnosticTicks = 0;
        Diagnostics.GPoseTransitionLog.Snapshot(_log, "exit-before-cleanup", _objects);

        var imports = _importControl?.Invoke();
        if (imports?.IsPending == true)
        {
            var drained = imports.CancelActive("GPose session exited.");
            if (drained.OperationReceipt is not
                { State: OperationReceiptState.Cancelled })
            {
                _log.Error(
                    $"GPose exit pose-import drain failed: {drained.Detail ?? "unknown failure"}");
            }
        }

        _sessionActive = false;
        try
        {
            _lifecycle.OnGposeExit();
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Could not finish autosave cleanup when leaving GPose.");
        }

        // Separate from the state-change notification: actor-list subscribers
        // clear bindings there, before later subscribers can restore tint.
        _eventBus.Publish(new GPoseExitingEvent());
        return true;
    }

    public void Dispose()
    {
        lock (_stateGate)
            _closing = true;
        _framework.Update -= OnFrameworkUpdate;
        _lifecycle.InvalidateForUnload();
        GC.SuppressFinalize(this);
    }
}
