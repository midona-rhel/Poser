using Poser.Domain;

namespace Poser.Application.Diagnostics;

public interface IIssueReports
{
    void RecordException(Exception exception);
    Outcome Save(bool includeScene, out string path);
}
