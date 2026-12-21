using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using WinForge.KnowledgeBase;

namespace WinForge.UI;

/// <summary>Prepara cada ficha uma vez sem reter os inventários de imagens fechadas.</summary>
internal sealed class SearchIndex
{
    private static readonly ConditionalWeakTable<Help, SearchIndex> Index = new();
    private readonly string title;
    private readonly string text;
    private readonly string[] keywords;

    private SearchIndex(Help help)
    {
        title = Normalize(help.Title);
        text = Normalize(help.SearchText);
        keywords = Array.ConvertAll(help.SearchKeywords, Normalize);
    }

    internal static SearchIndex For(Help help) => Index.GetValue(help, static h => new SearchIndex(h));
    internal bool Contains(string query) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
    internal bool StartsWith(string query) => title.StartsWith(query, StringComparison.OrdinalIgnoreCase);
    internal bool MatchesNameOrKeyword(string query) =>
        title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        keywords.Any(word => word.Contains(query, StringComparison.OrdinalIgnoreCase));

    internal bool IsKeyword(string query)
    {
        foreach (var keyword in keywords)
            if (keyword.Equals(query, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static string Normalize(string value)
    {
        if (value.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127) < 0) return value;
        string decomposed;
        try { decomposed = value.Normalize(NormalizationForm.FormD); }
        catch (ArgumentException) { return value; } // Sequência Unicode incompleta durante a digitação.
        var result = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) result.Append(ch);
        return result.ToString();
    }
}
