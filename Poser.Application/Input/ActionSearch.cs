using Poser.Documents.Config;

namespace Poser.Application.Input;

public static class ActionSearch
{
    public static IEnumerable<KeybindAction> Find(string query, UIConfiguration ui, List<string> recent, ActionContext context)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return KeybindRegistry.Commands
            .Where(context.Allows)
            .Select(action => (action, score: Score(action)))
            .Where(item => item.score >= 0)
            .OrderBy(item => item.score)
            .ThenBy(item => recent.IndexOf(item.action.Id) is >= 0 and var i ? i : recent.Count)
            .Select(item => item.action);

        int Score(KeybindAction action)
        {
            if (words.Length == 0) return 0;
            var keys = KeybindRegistry.Slots(ui, action.Id);
            var score = 0;
            foreach (var word in words)
            {
                if (action.Id.StartsWith(word, StringComparison.OrdinalIgnoreCase)) continue;
                if (action.Id.Contains(word, StringComparison.OrdinalIgnoreCase)) score++;
                else if (keys.Primary.Contains(word, StringComparison.OrdinalIgnoreCase)
                    || keys.Secondary.Contains(word, StringComparison.OrdinalIgnoreCase)
                    || action.Group.Contains(word, StringComparison.OrdinalIgnoreCase)
                    || action.Help.Contains(word, StringComparison.OrdinalIgnoreCase)) score += 2;
                else if (Subsequence(action.Id, word)) score += 3;
                else return -1;
            }
            return score;
        }
    }

    private static bool Subsequence(string name, string word)
    {
        int next = 0;
        foreach (char c in name)
            if (char.ToUpperInvariant(c) == char.ToUpperInvariant(word[next]) && ++next == word.Length)
                return true;
        return false;
    }
}
