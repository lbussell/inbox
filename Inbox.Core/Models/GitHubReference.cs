using System.Text.RegularExpressions;

namespace Inbox.Models;

/// <summary>GitHub references in prose. Markdown handles links, code and images separately.</summary>
public readonly partial record struct GitHubReference(int Index, string Text, Uri Url)
{
    // Match standalone references, excluding email addresses, paths and URL fragments.
    private const string Login = @"[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?";
    private const string Issue = @"(?<repo>" + Login + @"/[A-Za-z0-9._-]{1,100})?#(?<number>[1-9][0-9]{0,9})";
    private const string Mention = @"@(?<login>" + Login + ")";

    [GeneratedRegex(@"(?<![\w@/#.+-])(?:" + Issue + "|" + Mention + @")(?![\w/-])")]
    private static partial Regex ReferencePattern();

    public static IEnumerable<GitHubReference> Find(string text, string repository)
    {
        foreach (Match match in ReferencePattern().Matches(text))
        {
            if (match.Groups["login"] is { Success: true } login)
            {
                yield return new(match.Index, match.Value, new Uri($"https://github.com/{login.Value}"));
                continue;
            }
            var repo = match.Groups["repo"] is { Success: true } qualified ? qualified.Value : repository;
            if (repo.EndsWith("/.") || repo.EndsWith("/..")) continue;
            // GitHub resolves /issues/N to the pull request when N is a PR.
            yield return new(match.Index, match.Value, new Uri($"https://github.com/{repo}/issues/{match.Groups["number"].Value}"));
        }
    }
}
