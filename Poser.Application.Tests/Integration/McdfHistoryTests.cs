using System.Reflection;
using Poser.Application.Integration;
using Poser.Application.Lifecycle;
using Poser.Application.Transforms;
using Poser.Documents.Mcdf;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.Domain.Operations;

namespace Poser.Application.Tests.Integration;

public sealed class McdfHistoryTests
{
    [Fact]
    public async Task Reset_and_restore_use_retained_resources_without_rereading_the_original_file()
    {
        var sessions = new Sessions();
        var files = new Files { Body = true };
        var port = DispatchProxy.Create<IIntegrationRuntimeFake, Runtime>();
        var runtime = (Runtime)(object)port;
        var poses = new Poses(runtime);
        using var integration = new IntegrationGraph(port, files, sessions, poses);
        var actor = ActorId.New();
        var additions = new List<AppliedCharacterFile>();
        Assert.True(integration.Mcdf.BeginImport(actor, "original.mcdf", onApplied: additions.Add).Success);
        await integration.Mcdf.CurrentCompletion;
        Assert.True(integration.Mcdf.Progress!.Outcome!.Success, integration.Mcdf.Progress.Outcome.Detail);
        Assert.Equal(actor.LogicalId, poses.Restored!.Lineage);
        Assert.Equal(0, poses.ProfilesAtCapture);
        Assert.Equal(1, poses.ProfilesAtRestore);
        var captured = integration.Selectors.TryCaptureHistory(actor);
        Assert.True(captured.Success, captured.Detail);
        Assert.NotNull(captured.Value!.McdfResources);

        Assert.True(integration.Selectors.ResetActor(actor).Success);
        await integration.Mcdf.CurrentCompletion;
        Assert.Empty(files.Deleted);
        Assert.Single(runtime.AppliedProfiles);
        Assert.Equal(runtime.AppliedProfiles, runtime.DeletedProfiles);
        files.OriginalAvailable = false;
        var restored = await integration.Selectors.RestoreHistoryAndWait(actor, captured.Value, () => true, TestContext.Current.CancellationToken);
        Assert.True(restored.Success, restored.Detail);
        Assert.Equal(1, files.Reads);
        Assert.Equal(new AppliedCharacterFile("original.mcdf", "original digest"), Assert.Single(additions));
        Assert.Equal(1, files.Copies);

        Assert.True(integration.Selectors.ResetAll().Success);
        Assert.Equal(2, files.Deleted.Count);
        Assert.Equal(2, runtime.AppliedProfiles.Count);
        Assert.Equal(runtime.AppliedProfiles, runtime.DeletedProfiles);
        Assert.False((await integration.Selectors.RestoreHistoryAndWait(actor, captured.Value, () => true, TestContext.Current.CancellationToken)).Success);
    }

    [Fact]
    public async Task Copy_failure_keeps_retained_resources_and_does_not_apply_a_partial_package()
    {
        var files = new Files { Body = true };
        var port = DispatchProxy.Create<IIntegrationRuntimeFake, Runtime>();
        var runtime = (Runtime)(object)port;
        using var integration = new IntegrationGraph(port, files, new Sessions());
        var actor = ActorId.New();
        Assert.True(integration.Mcdf.BeginImport(actor, "original.mcdf").Success);
        await integration.Mcdf.CurrentCompletion;

        runtime.Resources = files.Resources = true;
        Assert.True(integration.Mcdf.BeginImport(actor, "other.mcdf").Success);
        await integration.Mcdf.CurrentCompletion;
        Assert.Equal(OperationReceiptState.Failed, integration.Mcdf.Receipt!.State);
        Assert.Empty(runtime.DeletedProfiles);

        files.Resources = false;
        runtime.OnProfileDeleted = integration.Mcdf.Cancel;
        Assert.True(integration.Mcdf.BeginImport(actor, "other.mcdf").Success);
        await integration.Mcdf.CurrentCompletion;
        Assert.Equal(OperationReceiptState.Cancelled, integration.Mcdf.Receipt!.State);
        Assert.Equal("original.mcdf", integration.Ownership.OverridesFor(actor).Mcdf?.FileName);
        Assert.Equal(2, runtime.AppliedProfiles.Count);
        runtime.OnProfileDeleted = null;
        var captured = integration.Selectors.TryCaptureHistory(actor).Value!;
        Assert.True(integration.Selectors.ResetActor(actor).Success);
        files.FailCopy = true;
        var failed = await integration.Selectors.RestoreHistoryAndWait(actor, captured, () => true, TestContext.Current.CancellationToken);
        Assert.False(failed.Success);
        Assert.Null(integration.Ownership.OverridesFor(actor).Mcdf);
        Assert.DoesNotContain("directory-1", files.Deleted);
        files.FailCopy = false;
        var retried = await integration.Selectors.RestoreHistoryAndWait(actor, captured, () => true, TestContext.Current.CancellationToken);
        Assert.True(retried.Success, retried.Detail);
    }

    [Fact]
    public async Task Import_held_past_its_deadline_is_cancelled_and_its_late_completion_changes_nothing()
    {
        var staged = Path.Combine(Path.GetTempPath(), $"poser-test-{Guid.NewGuid():N}.mcdf");
        File.WriteAllText(staged, "package");
        try
        {
            var files = new Files { Hold = new(), InputExists = File.Exists };
            using var integration = new IntegrationGraph(
                DispatchProxy.Create<IIntegrationRuntimeFake, Runtime>(), files, new Sessions());
            var actor = ActorId.New();
            var additions = new List<AppliedCharacterFile>();
            Assert.True(integration.Mcdf.BeginImport(actor, staged, onApplied: additions.Add).Success);
            var id = integration.Mcdf.Receipt!.OperationId;

            var waited = await integration.Mcdf.AwaitOperation(
                id, TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken, TimeSpan.FromMilliseconds(100));

            // Still reading: the parent stopped, the child is cancelled but not
            // terminal, so the scene adapter must keep the staged input.
            Assert.Equal(McdfWaitEnd.DeadlinePassed, waited.End);
            Assert.False(waited.Terminal);
            Assert.False(waited.Applied);
            Assert.True(File.Exists(staged));

            files.Hold.SetResult();
            await integration.Mcdf.CurrentCompletion;
            Assert.Empty(additions);
            Assert.True(Assert.Single(files.InputPresentAtRead));
            Assert.Equal(OperationReceiptState.Cancelled, integration.Mcdf.Receipt!.State);
            Assert.Null(integration.Ownership.OverridesFor(actor).Mcdf);
        }
        finally
        {
            File.Delete(staged);
        }
    }

    [Fact]
    public async Task Cancel_publishes_disabled_request_and_late_worker_progress_cannot_resurrect_it()
    {
        var files = new Files { Hold = new() };
        using var integration = new IntegrationGraph(
            DispatchProxy.Create<IIntegrationRuntimeFake, Runtime>(), files, new Sessions());
        var actor = ActorId.New();
        Assert.True(integration.Mcdf.BeginImport(actor, "held.mcdf").Success);
        await files.ReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        integration.Mcdf.Cancel();

        Assert.Equal(McdfPhase.Cancelling, integration.Mcdf.Progress!.Phase);
        Assert.False(integration.Mcdf.Progress.Cancellable);
        Assert.True(integration.Mcdf.Busy);
        files.PublishLateCancellableProgress();
        Assert.Equal(McdfPhase.Cancelling, integration.Mcdf.Progress.Phase);
        Assert.False(integration.Mcdf.Progress.Cancellable);

        files.Hold.SetResult();
        await integration.Mcdf.CurrentCompletion;
        Assert.Equal(OperationReceiptState.Cancelled, integration.Mcdf.Receipt!.State);
        Assert.Equal(McdfPhase.Cancelled, integration.Mcdf.Progress.Phase);
        Assert.True(integration.Mcdf.Progress.Outcome!.Cancelled);
    }

    [Fact]
    public async Task Late_cancel_of_a_finished_operation_never_cancels_the_newer_one()
    {
        var files = new Files();
        using var integration = new IntegrationGraph(
            DispatchProxy.Create<IIntegrationRuntimeFake, Runtime>(), files, new Sessions());
        var first = ActorId.New();
        Assert.True(integration.Mcdf.BeginImport(first, "first.mcdf").Success);
        var old = integration.Mcdf.Receipt!.OperationId;
        await integration.Mcdf.CurrentCompletion;

        files.Hold = new();
        var second = ActorId.New();
        Assert.True(integration.Mcdf.BeginImport(second, "second.mcdf").Success);
        var late = await integration.Mcdf.CancelAndDrain(old, TimeSpan.FromMilliseconds(50));
        Assert.True(late.Terminal);
        Assert.Null(late.Receipt);

        files.Hold.SetResult();
        await integration.Mcdf.CurrentCompletion;
        Assert.Equal(OperationReceiptState.Applied, integration.Mcdf.Receipt!.State);
        Assert.NotNull(integration.Ownership.OverridesFor(second).Mcdf);
    }

    [Fact]
    public async Task Unload_returns_a_cancelled_parent_without_waiting_on_the_blocked_framework_thread()
    {
        var files = new Files { Hold = new() };
        var port = DispatchProxy.Create<IIntegrationRuntimeFake, Runtime>();
        var runtime = (Runtime)(object)port;
        using var integration = new IntegrationGraph(port, files, new Sessions());
        var actor = ActorId.New();
        Assert.True(integration.Mcdf.BeginImport(actor, "held.mcdf").Success);
        var id = integration.Mcdf.Receipt!.OperationId;
        await files.ReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Dispose holds the framework thread: no hop queued from here runs.
        runtime.FrameworkBlocked = true;
        using var parent = new CancellationTokenSource();
        var wait = integration.Mcdf.AwaitOperation(id, TimeSpan.FromMinutes(1), parent.Token);
        parent.Cancel();
        integration.Mcdf.AbandonWaits();

        var waited = await wait.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(McdfWaitEnd.ParentCancelled, waited.End);
        Assert.False(waited.Terminal);
        var settled = integration.Mcdf.Settled(id);
        Assert.False(settled.IsCompleted);

        // The child was cancelled directly, so once it can run it stops.
        runtime.FrameworkBlocked = false;
        files.Hold.SetResult();
        await settled.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(OperationReceiptState.Cancelled, integration.Mcdf.Receipt!.State);
        Assert.Null(integration.Ownership.OverridesFor(actor).Mcdf);
    }

    private sealed class Sessions : ISessionGenerationSource
    {
        public SessionGeneration? ActiveSessionGeneration { get; } = SessionGeneration.New();
    }

    private sealed class Poses(Runtime runtime) : IPoseSnapshotPort
    {
        public int ProfilesAtCapture;
        public int ProfilesAtRestore;
        public ActorSnapshot? Restored;

        public ActorSnapshot? Capture(Guid lineage)
        {
            ProfilesAtCapture = runtime.AppliedProfiles.Count;
            return new ActorSnapshot(lineage, new object(), []);
        }

        public bool Restore(ActorSnapshot snapshot, Action<bool> finished)
        {
            ProfilesAtRestore = runtime.AppliedProfiles.Count;
            Restored = snapshot;
            finished(true);
            return true;
        }
    }

    public class Runtime : DispatchProxy
    {
        public bool Resources, OwnedDuplicate;
        public Action? OnProfileDeleted;
        /// <summary>A framework thread blocked in Dispose: hops never run.</summary>
        public volatile bool FrameworkBlocked;
        public int Assignments;
        public List<Guid> AppliedProfiles { get; } = [];
        public List<Guid> DeletedProfiles { get; } = [];
        private readonly Guid _collection = Guid.NewGuid();
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IIntegrationRuntimeFake.OnFrameworkThread))
            {
                if (FrameworkBlocked)
                {
                    var never = Activator.CreateInstance(typeof(TaskCompletionSource<>)
                        .MakeGenericType(method.GetGenericArguments()[0]))!;
                    return never.GetType().GetProperty(nameof(TaskCompletionSource<int>.Task))!
                        .GetValue(never);
                }
                var value = ((Delegate)args![0]!).DynamicInvoke();
                return typeof(Task).GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(method.GetGenericArguments()[0]).Invoke(null, [value]);
            }
            if (method.Name == nameof(IIntegrationRuntimeFake.AssignTemporaryCollection))
            {
                Assignments++;
                return IntegrationResult.Ok();
            }
            if (method.Name == nameof(IIntegrationRuntimeFake.RedrawAndWait))
                return Task.FromResult(IntegrationResult.Ok());
            if (method.Name == nameof(IIntegrationRuntimeFake.ApplyTemporaryBodyProfile))
            {
                var id = Guid.NewGuid();
                AppliedProfiles.Add(id);
                return IntegrationValue<Guid>.Ok(id);
            }
            if (method.Name == nameof(IIntegrationRuntimeFake.DeleteTemporaryBodyProfileById))
            {
                DeletedProfiles.Add((Guid)args![0]!);
                OnProfileDeleted?.Invoke();
                return IntegrationResult.Ok();
            }
            return method.Name switch
            {
                "get_Penumbra" => new IntegrationAvailability(Resources, "Unavailable"),
                "get_Glamourer" => new IntegrationAvailability(false, "Unavailable"),
                "get_CustomizePlus" => new IntegrationAvailability(true, ""),
                nameof(IIntegrationRuntimeFake.GetActiveSavedBodyProfile) =>
                    IntegrationValue<Guid?>.Ok(null),
                nameof(IIntegrationRuntimeFake.GetCollectionAssignment) =>
                    IntegrationValue<CollectionAssignment>.Ok(new(_collection, "Temporary", false)),
                nameof(IIntegrationRuntimeFake.GetCollections) =>
                    IntegrationValue<IReadOnlyList<ExternalItem>>.Ok([]),
                nameof(IIntegrationRuntimeFake.FollowsAnotherDuplicate) => false,
                nameof(IIntegrationRuntimeFake.CaptureInheritedCollection) =>
                    IntegrationValue<SpawnCollectionSnapshot?>.Ok(OwnedDuplicate
                        ? new(new Dictionary<string, string> { ["model"] = "mod/model" }, "") : null),
                nameof(IIntegrationRuntimeFake.CreateTemporaryCollection) => IntegrationValue<Guid>.Ok(Guid.NewGuid()),
                nameof(IIntegrationRuntimeFake.AddTemporaryMods) =>
                    IntegrationResult.Ok(),
                nameof(IIntegrationRuntimeFake.DeleteTemporaryCollection) => IntegrationResult.Ok(),
                nameof(IIntegrationRuntimeFake.IsResolvable) => true,
                nameof(IIntegrationRuntimeFake.GetActorName) => IntegrationValue<string>.Ok("Test actor"),
                _ => throw new NotSupportedException(method.Name),
            };
        }
    }

    private sealed class Files : IMcdfFileBoundary
    {
        public int Reads, Copies;
        public bool OriginalAvailable = true, FailCopy, Body, Resources;
        private int _directories;
        public HashSet<string> Deleted { get; } = [];
        public string GetFileName(string path) => path;
        public IntegrationValue<McdfOperationDirectory> CreateOperationDirectory() =>
            IntegrationValue<McdfOperationDirectory>.Ok(new($"directory-{++_directories}", "owner", null, null));
        /// <summary>Holds the read until released, ignoring cancellation, as a
        /// slow package read does; records whether the staged input existed.</summary>
        public TaskCompletionSource? Hold;
        public Func<string, bool>? InputExists;
        public List<bool> InputPresentAtRead { get; } = [];
        public TaskCompletionSource ReadEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action<McdfProgressStep>? _progress;
        public void PublishLateCancellableProgress() =>
            _progress!(new(McdfPhase.Extracting, 0, 1, 0, 1));
        public async Task<IntegrationValue<McdfPackage>> ReadPackage(string path, McdfLimits limits,
            McdfOperationDirectory directory, Action<McdfProgressStep> progress, CancellationToken cancellation,
            Action<string>? captureDigest = null)
        {
            Reads++;
            captureDigest?.Invoke("original digest");
            _progress = progress;
            ReadEntered.TrySetResult();
            if (Hold is { } hold)
                await hold.Task;
            if (InputExists is { } exists)
                InputPresentAtRead.Add(exists(path));
            return OriginalAvailable
                ? IntegrationValue<McdfPackage>.Ok(new(path, "", "", Body ? Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{}")) : "", Resources ? "mods" : "", new Dictionary<string, string>(),
                    new Dictionary<string,string>(), directory.Path, 0, 0))
                : IntegrationValue<McdfPackage>.Fail("Original file removed");
        }
        public Task<IntegrationValue<McdfPackage>> CopyPackage(McdfPackage package, McdfOperationDirectory source,
            McdfOperationDirectory destination, CancellationToken cancellation)
        {
            Copies++;
            Assert.DoesNotContain(source.Path, Deleted);
            return Task.FromResult(FailCopy ? IntegrationValue<McdfPackage>.Fail("Copy refused")
                : IntegrationValue<McdfPackage>.Ok(package with { OperationDirectory = destination.Path }));
        }
        public IntegrationResult DeleteOperationDirectory(McdfOperationDirectory directory)
        { Deleted.Add(directory.Path); return IntegrationResult.Ok(); }
        public IntegrationValue<McdfExportInspection> InspectExportCandidates(string root,
            IReadOnlyDictionary<string, IReadOnlyList<string>> resources, CancellationToken cancellation) =>
            throw new NotSupportedException();
        public Task<IntegrationValue<McdfWriteStats>> WritePackage(string destination, McdfExportContent content, McdfLimits limits, bool createOnly,
            Action<McdfProgressStep> progress, CancellationToken cancellation) => throw new NotSupportedException();
    }
}
