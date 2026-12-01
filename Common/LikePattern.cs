namespace ticketing_platform.Common;

/// <summary>
/// Builds patterns for <c>EF.Functions.ILike</c> from user input.
/// </summary>
public static class LikePattern
{
    /// <summary>Wraps the term in <c>%</c> so it matches anywhere. The term itself matches literally.</summary>
    public static string Contains(string term) => $"%{Escape(term.Trim())}%";

    /// <summary>Makes <c>%</c>, <c>_</c> and <c>\</c> in the term match literally.</summary>
    public static string Escape(string value) =>
        value.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}
