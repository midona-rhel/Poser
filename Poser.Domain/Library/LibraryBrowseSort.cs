using System;

namespace Poser.Domain.Library;

/// <summary>The shared ordering choices for file-backed browser surfaces.</summary>
public enum LibraryBrowseSort : byte
{
    NameAscending,
    NameDescending,
    ModifiedNewest,
    ModifiedOldest,
}

public static class LibraryBrowseOrdering
{
    public static int Compare(
        string leftName, DateTime left,
        string rightName, DateTime right,
        LibraryBrowseSort sort)
    {
        int date = sort switch
        {
            LibraryBrowseSort.ModifiedNewest => right.CompareTo(left),
            LibraryBrowseSort.ModifiedOldest => left.CompareTo(right),
            _ => 0,
        };
        if (date != 0)
            return date;
        return sort == LibraryBrowseSort.NameDescending
            ? StringComparer.OrdinalIgnoreCase.Compare(rightName, leftName)
            : StringComparer.OrdinalIgnoreCase.Compare(leftName, rightName);
    }
}
