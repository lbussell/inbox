using System.Globalization;
using System.Text.Json;
using Inbox.Models;
using Octokit;
using Octokit.Internal;

namespace Inbox.Services;

internal sealed record NotificationPage(
    IReadOnlyList<NotificationThread> Threads, bool HasNextPage, TimeSpan PollInterval);

/// <summary>
/// GitHub's REST notifications API supplies inbox membership, while GraphQL can
/// resolve issue/PR states and check results for a whole page in one request.
/// </summary>
internal sealed partial class GitHubApi
{
    private const string Accept = "application/vnd.github+json";
    internal const int PageSize = 50;
    private readonly GitHubClient _client;

    public GitHubApi(string token, IHttpClient http)
    {
        _client = new GitHubClient(new Connection(new ProductHeaderValue("Inbox"), http))
        {
            Credentials = new Credentials(token),
        };
    }

    public bool UsesToken(string token) => _client.Credentials.Password == token;

    public async Task<NotificationPage> GetPageAsync(
        bool done, int page, NotificationBounds bounds, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, string>
        {
            ["all"] = "true",
            ["is_done"] = done ? "true" : "false",
            ["per_page"] = PageSize.ToString(CultureInfo.InvariantCulture),
            ["page"] = page.ToString(CultureInfo.InvariantCulture),
            // GitHub's "since" is exclusive, with second precision. Include midnight.
            ["since"] = bounds.Start.AddSeconds(-1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["before"] = bounds.End.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        };

        var response = await _client.Connection.Get<Notification[]>(
            new Uri("notifications", UriKind.Relative), parameters, Accept, cancellationToken).ConfigureAwait(false);

        var headers = response.HttpResponse.Headers;
        var interval = int.TryParse(headers.GetValueOrDefault("X-Poll-Interval"), out var seconds)
            ? TimeSpan.FromSeconds(Math.Max(60, seconds)) : TimeSpan.FromMinutes(1);
        // GitHub can return fewer than per_page even when there are more results.
        var hasNext = response.HttpResponse.ApiInfo.Links.ContainsKey("next");
        // GitHub sometimes returns an updated_at later than "before" on older
        // pages. The service checks against the user's full selected interval.
        var threads = response.Body.Select(n => Parse(n, done)).OfType<NotificationThread>()
            .Where(t => t.LastActivityAt >= bounds.Start).ToArray();
        return new NotificationPage(threads, hasNext, interval);
    }

    internal static NotificationThread? Parse(Notification notification, bool done)
    {
        var subject = notification.Subject;
        var repository = notification.Repository?.FullName;
        if (subject?.Type is not ("Issue" or "PullRequest") ||
            !long.TryParse(notification.Id, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !Uri.TryCreate(subject.Url, UriKind.Absolute, out var url) ||
            !int.TryParse(url.Segments[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number <= 0 || repository?.Split('/') is not [var owner, var repo] ||
            !ValidName(owner) || !ValidName(repo) ||
            !DateTimeOffset.TryParse(notification.UpdatedAt, CultureInfo.InvariantCulture, out var updated))
            return null;

        var lastRead = DateTimeOffset.TryParse(notification.LastReadAt, CultureInfo.InvariantCulture, out var read)
            ? read : (DateTimeOffset?)null;
        var kind = subject.Type == "Issue" ? ThreadKind.Issue : ThreadKind.PullRequest;
        var section = done ? InboxSection.Done : notification.Unread ? InboxSection.Inbox : InboxSection.Read;
        return new NotificationThread(notification.Id, repository, number, kind, subject.Title ?? $"#{number}",
            updated, lastRead, section, notification.Reason ?? "");

        static bool ValidName(string name) => name is not ("" or "." or "..") &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    }

    public async Task<NotificationThread?> GetThreadAsync(string threadId, CancellationToken cancellationToken)
    {
        var response = await _client.Connection.Get<Notification>(
            new Uri($"notifications/threads/{threadId}", UriKind.Relative), null, Accept, cancellationToken)
            .ConfigureAwait(false);
        return Parse(response.Body, done: false);
    }

    public async Task MoveAsync(string threadId, InboxSection destination)
    {
        // The high-level Octokit MarkAsRead overload only accepts 32-bit IDs.
        // GitHub thread IDs are wider and its Done endpoint has no typed overload.
        var uri = new Uri($"notifications/threads/{threadId}", UriKind.Relative);
        if (destination == InboxSection.Read)
            await _client.Connection.Patch(uri).ConfigureAwait(false);
        else if (destination == InboxSection.Done)
            await _client.Connection.Delete(uri).ConfigureAwait(false);
        else
            throw new ArgumentOutOfRangeException(nameof(destination));
    }

    private async Task<JsonDocument> QueryAsync(string query, CancellationToken cancellationToken)
    {
        var response = await _client.Connection.Post<string>(
            new Uri("graphql", UriKind.Relative), new Dictionary<string, string> { ["query"] = query }, Accept,
            "application/json", new Dictionary<string, string>(), cancellationToken).ConfigureAwait(false);
        // The GraphQL response is an object with dynamic aliases. Octokit's
        // string deserializer expects a JSON string, so use the raw response.
        if (response.HttpResponse.Body is not string json)
            throw new JsonException();
        var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            return document;

        document.Dispose();
        throw new InvalidOperationException("GitHub couldn’t return issue details. Check repository access and retry.");
    }

    internal static Exception Translate(Exception error) => error switch
    {
        AuthorizationException => new InvalidOperationException(
            "GitHub rejected the sign-in. Run gh auth login --hostname github.com and retry."),
        RateLimitExceededException e => new InvalidOperationException(
            $"GitHub’s rate limit was reached. Retry after {e.Reset.ToLocalTime():t}."),
        ForbiddenException => new InvalidOperationException(
            "GitHub denied access. Check the repo and notifications scopes with gh auth status."),
        NotFoundException => new InvalidOperationException("GitHub couldn’t find this item. Refresh the inbox to try again."),
        ApiException e => new InvalidOperationException($"GitHub returned HTTP {(int)e.StatusCode}. Retry in a moment."),
        HttpRequestException or TaskCanceledException => new InvalidOperationException(
            "Couldn’t reach GitHub. Check your connection and retry."),
        JsonException => new InvalidOperationException("GitHub returned an unexpected response. Refresh to try again."),
        _ => error,
    };
}
