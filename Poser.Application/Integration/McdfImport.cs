using Poser.Application.Lifecycle;
using Poser.Documents.Mcdf;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.Domain.Operations;
using Poser.Application.Transforms;

namespace Poser.Application.Integration;

/// <summary>
/// Reads an MCDF, applies its external appearance, and records resources for Reset.
/// Actor-changing callbacks check cancellation and the GPose session. On failure,
/// rollback attempts to restore the pre-import appearance and retains failed cleanup.
/// </summary>
internal sealed class McdfImport(
    IIntegrationResolutionPort actors,
    IPenumbraPort penumbra,
    IGlamourerPort glamourer,
    ICustomizePlusPort customizePlus,
    IMcdfFileBoundary files,
    ISessionGenerationSource sessions,
    IntegrationOwnership ownership,
    McdfTeardown teardown,
    SingleFlightOwner<McdfOperation, McdfProgress> flight,
    Lazy<IPoseSnapshotPort>? poses)
{
    private McdfOperation? _inFlight;

    /// <summary>Hard validation limits for incoming packages.</summary>
    public McdfLimits Limits { get; set; } = McdfLimits.Default;

    /// <summary>The import still able to mutate the actor, if any.</summary>
    internal McdfOperation? InFlight => _inFlight;

    /// <summary>
    /// Records the import targeted by cancellation and scene-removal cleanup.
    /// </summary>
    internal void Track(McdfOperation operation) => _inFlight = operation;

    // ── In-flight invalidation ───────────────────────────────────────────

    /// <summary>
    /// Marks the current import invalid before cancelling it, then rolls back its
    /// recorded changes on the framework thread. Later guarded callbacks reject it;
    /// the worker may still finish file work and retry cleanup.
    /// </summary>
    internal void InvalidateInFlight()
    {
        if (_inFlight is not { Invalidated: false } operation)
        {
            // Nothing to invalidate — a read-only export, or an import
            // already invalidated — but the cooperative cancel still applies.
            flight.Cancel();
            return;
        }
        // Invalidate first: cancelling a token can synchronously run callbacks.
        // Those callbacks must already see that this import cannot continue.
        operation.Invalidated = true;
        flight.Cancel();
        Rollback(operation);
    }

    /// <summary>
    /// Invalidates the import if its actor is absent from the new scene snapshot.
    /// </summary>
    internal void InvalidateIfTargetMissing(HashSet<ActorId> present)
    {
        if (_inFlight is { Invalidated: false } inFlight
            && !present.Contains(inFlight.Target))
            InvalidateInFlight();
    }

    // ── Import ───────────────────────────────────────────────────────────

    internal async Task Run(
        McdfOperation operation, string path, CancellationToken cancellation, McdfPackage? retained, McdfOperationDirectory? retainedDirectory,
        bool preservePose, Action<string>? captureDigest)
    {
        var actor = operation.Target;
        string fileName = operation.FileName;
        int filesTotal = 0;
        long bytesTotal = 0;
        ActorSnapshot? savedPose = null;
        McdfOwnership? previous = null;
        McdfOperation? restore = null;
        const string cancelledDetail = "The import was cancelled.";

        void Step(McdfPhase phase, int filesDone, long bytesDone, bool cancellable = true) =>
            flight.PublishStep(operation, new McdfProgress(
                actor, fileName, McdfOperationKind.Import,
                phase, filesDone, filesTotal, bytesDone, bytesTotal, cancellable, null));
        void Finish(string detail, bool success)
        {
            bool cancelled = !success
                && (cancellation.IsCancellationRequested || operation.Invalidated);
            var progress = new McdfProgress(actor, fileName, McdfOperationKind.Import,
                success ? McdfPhase.Completed
                    : cancelled ? McdfPhase.Cancelled : McdfPhase.Failed,
                filesTotal, filesTotal, bytesTotal, bytesTotal, false,
                new McdfOutcome(success, cancelled, detail,
                    filesTotal, bytesTotal, Array.Empty<string>()));
            var receipt = success
                ? OperationReceipt.Applied(
                    operation.OperationId, operation.Epoch, operation.Session, actor, detail)
                : cancelled
                    ? OperationReceipt.Cancelled(
                        operation.OperationId, operation.Epoch, operation.Session, actor, detail)
                    : OperationReceipt.Failed(
                        operation.OperationId, operation.Epoch, operation.Session, actor, detail);
            flight.PublishTerminal(operation, progress, receipt);
        }

        async Task<string?> RollbackRegistered(McdfOperation failed)
        {
            try
            {
                return await actors.OnFrameworkThread(() =>
                {
                    var failure = Rollback(failed);
                    // Reset or removal can invalidate the actor during the redraw wait.
                    if (failed == operation && !operation.Invalidated && previous != null)
                    {
                        restore = new McdfOperation
                        {
                            Target = actor, Session = operation.Session, Epoch = operation.Epoch,
                            OperationId = operation.OperationId, Kind = operation.Kind,
                            FileName = previous.FileName, SourcePath = previous.SourcePath,
                        };
                        Track(restore);
                    }
                    return failure;
                });
            }
            catch (Exception ex)
            {
                // Report the failed dispatch or cleanup; the exception does not
                // establish whether the actor or provider state still exists.
                return ex.Message;
            }
        }

        async Task FailAsync(string failure)
        {
            Step(McdfPhase.RollingBack, filesTotal, bytesTotal, cancellable: false);
            var leftover = await RollbackRegistered(operation);
            // Cleanup may need a redraw before files can be deleted. Use the disposal
            // token for that wait so a user cancellation does not skip cleanup.
            var retention = await teardown.ReleaseRetainedDirectory(actor, flight.Disposal);
            string detail = failure;
            if (leftover != null)
                detail += $" Rollback also failed: {leftover} Reset MCDF retries the cleanup.";
            if (retention != null)
                detail += $" {retention} Reset MCDF retries the cleanup.";
            // Only a live, unchanged actor can take back the previous package. User cancellation
            // stops the replacement, but must not interrupt restoring what it displaced.
            if (previous != null)
            {
                try
                {
                    var package = await actors.OnFrameworkThread(() =>
                    {
                        if (restore == null || restore.Invalidated || operation.Session != sessions.ActiveSessionGeneration
                            || !actors.IsResolvable(actor) || ownership.OverridesFor(actor).Mcdf != null
                            || teardown.Replacing is not { } old) return null;
                        restore.OperationDirectory = teardown.Directory(old.OperationDirectory);
                        return old;
                    });
                    if (package != null && await Apply(restore!, package, flight.Disposal, recovering: true) is { } error)
                        detail += $" Restoring the previous character file failed: {error}";
                }
                catch (Exception ex)
                {
                    detail += $" Restoring the previous character file failed: {ex.Message}";
                }
                if (restore != null && ReferenceEquals(_inFlight, restore))
                {
                    var rollback = await RollbackRegistered(restore);
                    var release = await teardown.ReleaseRetainedDirectory(actor, flight.Disposal);
                    detail = $"{detail} {rollback} {release}".TrimEnd();
                }
                var cleanup = await actors.OnFrameworkThread(teardown.EndReplacement);
                if (cleanup != null) detail += " " + cleanup;
            }
            Finish(detail, success: false);
        }

        try
        {
            // Allocate and register an extraction directory before reading the package.
            // A failed extraction can then leave its directory recorded for cleanup.
            // Package reading and extraction run off the framework thread.
            var allocated = files.CreateOperationDirectory();
            if (!allocated.Success || allocated.Value is not { } operationDirectory)
            {
                await FailAsync(allocated.Detail
                    ?? "The MCDF operation directory could not be allocated.");
                return;
            }
            await actors.OnFrameworkThread(() =>
            {
                operation.OperationDirectory = operationDirectory;
                teardown.Register(operationDirectory);
                return true;
            });
            var read = retained != null
                ? await files.CopyPackage(retained, retainedDirectory!, operationDirectory, cancellation)
                : await files.ReadPackage(path, Limits, operationDirectory, step =>
            {
                filesTotal = step.FilesTotal;
                bytesTotal = step.BytesTotal;
                Step(step.Phase, step.FilesDone, step.BytesDone);
            }, cancellation, captureDigest);
            if (!read.Success || read.Value is not { } package)
            {
                await FailAsync(read.Detail ?? "The package could not be read.");
                return;
            }
            filesTotal = package.FileCount;
            bytesTotal = package.TotalBytes;

            if (await Apply(operation, package, cancellation, recovering: false) is { } failure)
                await FailAsync(failure);
        }
        catch (Exception ex)
        {
            await FailAsync($"The import failed unexpectedly: {ex.Message}");
        }

        async Task<string?> Apply(McdfOperation attempt, McdfPackage package, CancellationToken token, bool recovering)
        {
            // Actor-changing callbacks check this before applying the package.
            // Cleanup callbacks have different rules because they must run after cancellation.
            string? Guard()
            {
                if (attempt.Invalidated || token.IsCancellationRequested)
                    return cancelledDetail;
                if (sessions.ActiveSessionGeneration is not { } live
                    || live != attempt.Session)
                {
                    attempt.Invalidated = true;
                    return "The GPose session ended before the import completed.";
                }
                return null;
            }

            string? bodyJson = null;
            if (package.CustomizePlusData.Length > 0)
            {
                try
                {
                    bodyJson = System.Text.Encoding.UTF8.GetString(
                        Convert.FromBase64String(package.CustomizePlusData));
                }
                catch (FormatException)
                {
                    return "The package's Customize+ payload is not valid base64.";
                }
            }

            // Preserve the posed result across a change of race, face, or skeleton.
            // The old bone offsets were calculated against the previous appearance.
            if (preservePose && !recovering)
                savedPose = await actors.OnFrameworkThread(() =>
                    Guard() == null ? poses?.Value.CaptureForAppearanceChange(actor.LogicalId) : null);

            // Check provider availability on the framework thread before applying data.
            if (!recovering) Step(McdfPhase.Preparing, filesTotal, bytesTotal);
            var prepared = await actors.OnFrameworkThread(() =>
            {
                if (Guard() is { } stop)
                    return stop;
                var missing = new List<string>();
                if (package.HasResources && !penumbra.Penumbra.Available)
                    missing.Add(penumbra.Penumbra.Detail);
                if (package.GlamourerData.Length > 0 && !glamourer.Glamourer.Available)
                    missing.Add(glamourer.Glamourer.Detail);
                if (package.CustomizePlusData.Length > 0 && !customizePlus.CustomizePlus.Available)
                    missing.Add(customizePlus.CustomizePlus.Detail);
                if (missing.Count > 0)
                    return "This package needs: " + string.Join(" ", missing);

                // Remove a previous MCDF and capture restore values for the new import.
                // Preparation can change the actor while removing the previous MCDF.
                var (baseline, detail) = PrepareImport(attempt, package, ref previous);
                if (detail != null || baseline == null)
                    return detail ?? "The import could not be prepared.";
                attempt.Baseline = baseline;
                attempt.Prepared = true;
                return null;
            });
            if (prepared != null) return prepared;

            if (!recovering && previous != null)
            {
                var release = await teardown.ReleaseRetainedDirectory(actor, token);
                if (release != null) return "Tearing down the active character file failed: " + release;
            }

            // Apply each component and record resources as they are created.
            // Later failures use those records to attempt rollback.
            string? failure = null;

            if (package.HasResources)
            {
                if (!recovering) Step(McdfPhase.ApplyingResources, filesTotal, bytesTotal);
                failure = await actors.OnFrameworkThread(() =>
                {
                    if (Guard() is { } stop)
                        return stop;
                    // Check the current collection immediately before assignment.
                    // Reject unrecognized temporary collections so they can be
                    // left under the plugin that created them.
                    var assignment = penumbra.GetCollectionAssignment(actor);
                    if (!assignment.Success || assignment.Value is not { } collectionState)
                        return assignment.Detail ?? "The Penumbra assignment could not be read.";
                    if (ownership.ForeignTemporaryCollectionDetail(
                            actor, ownership.OverridesFor(actor), collectionState) is { } foreign)
                        return foreign;
                    var created = penumbra.CreateTemporaryCollection($"Poser MCDF {attempt.FileName}");
                    if (!created.Success)
                        return created.Detail;
                    // Record the collection before assigning it, so rollback can delete it
                    // even when assignment fails.
                    attempt.TemporaryCollection = created.Value;
                    var assigned = penumbra.AssignTemporaryCollection(created.Value, actor);
                    if (!assigned.Success)
                        return assigned.Detail;
                    var paths = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var pair in package.ReplacedGamePaths)
                        paths[pair.Key] = pair.Value;
                    foreach (var pair in package.SwappedGamePaths)
                        paths[pair.Key] = pair.Value;
                    var mods = penumbra.AddTemporaryMods(
                        created.Value, paths, package.ManipulationData);
                    return mods.Success ? null : mods.Detail;
                });
            }

            if (failure == null && package.GlamourerData.Length > 0)
            {
                if (!recovering) Step(McdfPhase.ApplyingAppearance, filesTotal, bytesTotal);
                failure = await actors.OnFrameworkThread(() =>
                {
                    if (Guard() is { } stop)
                        return stop;
                    var applied = glamourer.HoldGlamourerState(actor, package.GlamourerData);
                    if (applied.Success)
                        attempt.GlamourerLocked = true;
                    return applied.Success ? null : applied.Detail;
                });
            }

            if (failure == null && package.HasResources)
            {
                if (!recovering) Step(McdfPhase.AwaitingRedraw, filesTotal, bytesTotal);
                var redraw = await penumbra.RedrawAndWait(
                    actor, McdfTeardown.RedrawBarrierTimeout, token);
                if (!redraw.Success)
                    failure = redraw.Detail;
            }

            if (failure == null && attempt.TemporaryCollection != null)
            {
                failure = await actors.OnFrameworkThread(() =>
                {
                    if (Guard() is { } stop)
                        return stop;
                    // Brio releases the load-only assignment after redraw so
                    // subsequent animations resolve against the normal collection.
                    // The loaded draw object still owns references to our files.
                    return teardown.ReleaseTemporaryCollection(
                        ref attempt.TemporaryCollection, ref attempt.RedrawPending);
                });
            }

            if (failure == null && bodyJson != null)
            {
                if (!recovering) Step(McdfPhase.ApplyingBodyProfile, filesTotal, bytesTotal);
                failure = await actors.OnFrameworkThread(() =>
                {
                    if (Guard() is { } stop)
                        return stop;
                    var applied = customizePlus.ApplyTemporaryBodyProfile(actor, bodyJson);
                    if (applied.Success)
                    {
                        attempt.TemporaryProfile = applied.Value;
                        attempt.BodyJson = bodyJson;
                        return null;
                    }
                    return applied.Detail;
                });
            }

            if (failure != null) return failure;

            if (savedPose != null)
            {
                var restored = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var started = await actors.OnFrameworkThread(() =>
                    Guard() == null && poses!.Value.Restore(savedPose,
                        () => Guard() == null && actors.IsResolvable(actor),
                        ok => restored.TrySetResult(ok)));
                if (!started || !await restored.Task.WaitAsync(token))
                    return "The character's pose could not be restored after applying its appearance.";
            }

            // After all components succeed, check cancellation and actor identity again.
            // Transfer resources to persistent MCDF state while retaining the original
            // restore values. Replaced components no longer use their selector state.
            if (!recovering) Step(McdfPhase.Committing, filesTotal, bytesTotal, cancellable: false);
            return await actors.OnFrameworkThread(() =>
            {
                if (Guard() is { } stop)
                    return stop;
                // The exact generation must still resolve at the moment of
                // ownership mutation — a despawned or replaced actor rolls
                // back instead of committing onto a stale id.
                if (!actors.IsResolvable(actor))
                    return "The actor is no longer available.";
                var current = ownership.OverridesFor(actor);
                if (!recovering) teardown.Commit(package, attempt.Session);
                bool replacedGlamourer = package.GlamourerData.Length > 0;
                bool replacedBody = bodyJson != null;
                ownership.Mutate(actor, current with
                {
                    Baseline = attempt.Baseline,
                    Mcdf = new McdfOwnership(
                        attempt.FileName, attempt.TemporaryCollection,
                        attempt.OperationDirectory?.Path, attempt.GlamourerLocked,
                        attempt.TemporaryProfile, attempt.BodyJson,
                        ActorName: attempt.ActorName,
                        SourcePath: attempt.SourcePath,
                        DrawResourcesLoaded: attempt.RedrawPending),
                    DesignOwned = !replacedGlamourer && current.DesignOwned,
                    DesignName = replacedGlamourer ? null : current.DesignName,
                    TemporaryBodyProfile = replacedBody ? null : current.TemporaryBodyProfile,
                    BodyProfileName = replacedBody ? null : current.BodyProfileName,
                    BodyProfileJson = replacedBody ? null : current.BodyProfileJson,
                });
                if (ReferenceEquals(_inFlight, attempt))
                    _inFlight = null;
                // Publish success in the same framework callback as the commit, before
                // a later Reset callback can change the recorded state.
                if (!recovering)
                {
                    var cleanup = teardown.EndReplacement();
                    Finish($"Imported {attempt.FileName}. {cleanup}".TrimEnd(), success: true);
                }
                return null;
            });
        }
    }

    private (IntegrationBaseline? Baseline, string? Detail) PrepareImport(
        McdfOperation operation, McdfPackage package, ref McdfOwnership? previous)
    {
        var actor = operation.Target;
        var current = ownership.OverridesFor(actor);
        if (!actors.IsResolvable(actor))
            return (null, "The actor is no longer available.");

        // Capture the character name while the actor exists. Glamourer can use it
        // for cleanup after the game object disappears. A missing name does not
        // block import, but removes that cleanup fallback.
        var named = actors.GetActorName(actor);
        if (named.Success && named.Value is { Length: > 0 } actorName)
            operation.ActorName = actorName;

        // Reject unrecognized temporary collections. Assignment checks again
        // later because the provider state can change between phases.
        if (package.HasResources)
        {
            var assignment = penumbra.GetCollectionAssignment(actor);
            if (!assignment.Success || assignment.Value is not { } collectionState)
                return (null, assignment.Detail ?? "The Penumbra assignment could not be read.");
            if (ownership.ForeignTemporaryCollectionDetail(actor, current, collectionState) is { } foreign)
                return (null, foreign);
        }

        if (current.Mcdf is { } mcdf)
        {
            if (mcdf.RedrawPending || mcdf.SourcePath == null || mcdf.OperationDirectory is not { } path || !teardown.BeginReplacement(path))
                return (null, "Reset MCDF to finish cleaning up the previous character file.");
            previous = mcdf;
            var failures = new List<string>();
            current = teardown.TearDown(actor, current, mcdf, true, failures);
            ownership.Mutate(actor, current);
            if (failures.Count > 0)
                return (null, "Tearing down the active MCDF failed: " + string.Join("; ", failures));
        }

        var baseline = current.Baseline;
        if (package.GlamourerData.Length > 0)
        {
            // Save the current appearance for rollback. If no earlier baseline exists,
            // use the same capture for the eventual Reset too.
            var incoming = glamourer.CaptureGlamourerState(actor);
            if (!incoming.Success || incoming.Value is not { } state)
                return (null, incoming.Detail ?? "The incoming Glamourer state could not be captured.");
            operation.WorkingGlamourerState = state;
            if (baseline.GlamourerState == null)
                baseline = baseline with { GlamourerState = state };
        }
        if (package.CustomizePlusData.Length > 0)
        {
            // The MCDF profile replaces Poser's current temporary profile. Keep its
            // JSON so a failed import can recreate it.
            if (current.TemporaryBodyProfile != null
                && current.BodyProfileJson is { } workingJson)
            {
                operation.ReplacedWorkingBodyProfile = true;
                operation.WorkingBodyProfileJson = workingJson;
            }
        }
        return (baseline, null);
    }

    /// <summary>
    /// Attempts to undo the resources and appearance changes recorded by this import.
    /// Clears each item after successful cleanup. Failed restores and directories
    /// awaiting redraw remain recorded so Reset MCDF can retry. Framework thread only.
    /// </summary>
    private string? Rollback(McdfOperation operation)
    {
        var actor = operation.Target;
        bool resolvable = actors.IsResolvable(actor);
        // Glamourer can retain appearance state after the actor leaves the scene.
        // Use its captured character name when the live actor is no longer available.
        string? byName = resolvable ? null : McdfTeardown.NonEmpty(operation.ActorName);
        // Only Penumbra changes need this redraw. Glamourer and Customize+
        // update the actor themselves; resource-free MCDFs do not need Penumbra.
        bool removedPenumbra = operation.RedrawPending;
        var failures = new List<string>();

        // Restore the pre-import profile only if this import replaced it.
        // Keep its JSON until Customize+ has accepted the replacement.
        if (operation.ReplacedWorkingBodyProfile)
        {
            if (operation.TemporaryProfile != null)
                operation.PendingBodyRecoveryJson = operation.WorkingBodyProfileJson;
            operation.ReplacedWorkingBodyProfile = false;
        }

        var owned = ownership.OverridesFor(actor);
        var body = teardown.ReleaseBodyProfile(actor, owned, operation.TemporaryProfile,
            operation.PendingBodyRecoveryJson, resolvable, failures);
        operation.TemporaryProfile = body.Profile;
        operation.PendingBodyRecoveryJson = body.RestoreJson;
        if (body.Overrides != owned)
            ownership.Mutate(actor, body.Overrides);

        if (operation.GlamourerLocked)
        {
            operation.GlamourerLocked = teardown.ReleaseGlamourerLock(
                actor, resolvable, byName, operation.GlamourerLocked, failures);
            if (!operation.GlamourerLocked)
                operation.PendingGlamourerRecovery = operation.WorkingGlamourerState;
        }

        if (!operation.GlamourerLocked
            && operation.PendingGlamourerRecovery is { } recovery)
            operation.PendingGlamourerRecovery = teardown.RestorePreImportAppearance(
                actor, resolvable, byName, recovery, failures);

        if (teardown.ReleaseTemporaryCollection(
                ref operation.TemporaryCollection, ref removedPenumbra) is { } collectionError)
            failures.Add(collectionError);

        // A live actor must redraw before extracted files can be released.
        if (removedPenumbra && resolvable)
            operation.RedrawPending = true;

        if (operation.TemporaryCollection == null
            && !operation.RedrawPending
            && operation.OperationDirectory is { } directory)
        {
            var deletedDirectory = teardown.DeleteOperationDirectory(directory.Path);
            if (deletedDirectory.Success)
                operation.OperationDirectory = null;
            else
                failures.Add(deletedDirectory.Detail!);
        }

        // If unlocking failed, carry the pre-import appearance into later cleanup
        // so Reset can retry restoration after releasing that lock.
        if (operation.GlamourerLocked && operation.PendingGlamourerRecovery == null)
            operation.PendingGlamourerRecovery = operation.WorkingGlamourerState;

        if (ReferenceEquals(_inFlight, operation))
            _inFlight = null;

        bool nativeOutstanding = operation.TemporaryCollection != null
            || operation.GlamourerLocked
            || operation.TemporaryProfile != null
            || operation.RedrawPending
            || operation.PendingGlamourerRecovery != null
            || operation.PendingBodyRecoveryJson != null;
        if (!nativeOutstanding && operation.OperationDirectory == null && failures.Count == 0)
            return null;

        var current = ownership.OverridesFor(actor);
        if (!nativeOutstanding)
        {
            // No native cleanup remains. Keep an undeletable extraction directory
            // separately without replacing any existing appearance restore state.
            if (operation.OperationDirectory is { } orphan)
            {
                // Move the directory to the actor's pending cleanup list, then
                // clear it here so another rollback does not transfer it again.
                operation.OperationDirectory = null;
                if (!current.PendingDirectories.Contains(orphan.Path))
                    ownership.Mutate(actor, current with
                    {
                        PendingDirectories =
                            current.PendingDirectories.Append(orphan.Path).ToList(),
                    });
            }
            return failures.Count == 0 ? null : string.Join("; ", failures);
        }

        // Store remaining native cleanup and restore values for Reset MCDF.
        // Only replace the baseline if preparation captured one.
        ownership.Mutate(actor, current with
        {
            Baseline = operation.Prepared ? operation.Baseline : current.Baseline,
            Mcdf = new McdfOwnership(
                operation.FileName,
                operation.TemporaryCollection,
                operation.OperationDirectory?.Path,
                operation.GlamourerLocked,
                operation.TemporaryProfile,
                operation.BodyJson,
                operation.RedrawPending,
                operation.PendingGlamourerRecovery,
                operation.PendingBodyRecoveryJson,
                operation.ActorName),
        });
        return failures.Count == 0 ? null : string.Join("; ", failures);
    }
}
