using Poser.Application.Scene;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.Domain.Operations;

namespace Poser.Application.Integration;

public sealed record AppliedCharacterFile(string Path, string Digest);

/// <summary>Imports and exports character files for a specific actor and
/// records successful imports in application history.</summary>
public interface ICharacterFiles
{
    /// <summary>While Busy, null means the new actor is still loading. No file has been applied yet.</summary>
    McdfProgress? Progress { get; }
    OperationReceipt? Receipt { get; }
    /// <summary>The job the last Import, Export or spawn from a character file
    /// started. Scene loads, scene saves and undo start their own jobs and report
    /// them themselves.</summary>
    Guid? Started { get; }
    bool Busy { get; }
    /// <summary>Stops the import or export. A newly spawned actor stays in the scene.</summary>
    void Cancel();
    IntegrationResult Import(ActorId actor, string path, Action<AppliedCharacterFile>? onApplied = null);
    IntegrationResult Export(ActorId actor, string path, string description, bool createOnly);
    IntegrationResult Reset(ActorId actor);
    SceneCreationResult Spawn(string path, Action<AppliedCharacterFile>? onApplied = null);
}
