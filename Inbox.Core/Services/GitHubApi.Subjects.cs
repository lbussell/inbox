using System.Text;
using System.Text.Json;
using Inbox.Models;

namespace Inbox.Services;

internal sealed partial class GitHubApi
{
    public async Task<IReadOnlyDictionary<string, SubjectDetails>> GetSubjectsAsync(
        IReadOnlyList<NotificationThread> threads, CancellationToken cancellationToken)
    {
        var query = new StringBuilder("query InboxSubjects {");
        // Repository names and numbers have been validated by Parse. Aliases
        // use only indexes so that names containing dots or hyphens are safe.
        var groups = threads.GroupBy(t => t.Repository, StringComparer.OrdinalIgnoreCase).ToArray();
        for (var i = 0; i < groups.Length; i++)
        {
            var (owner, name) = SplitRepository(groups[i].First());
            query.AppendLine($"r{i}: repository(owner: \"{owner}\", name: \"{name}\") {{");
            foreach (var thread in groups[i])
            {
                var field = thread.Kind == ThreadKind.PullRequest ? "pullRequest" : "issue";
                query.AppendLine($"s{thread.Number}: {field}(number: {thread.Number}) {{");
                query.AppendLine(SubjectFields(thread));
                query.AppendLine("}");
            }
            query.AppendLine("}");
        }
        query.Append('}');

        using var document = await QueryAsync(query.ToString(), cancellationToken).ConfigureAwait(false);
        var data = document.RootElement.GetProperty("data");
        var result = new Dictionary<string, SubjectDetails>();
        for (var i = 0; i < groups.Length; i++)
        {
            // GraphQL can return useful data and errors for inaccessible repositories in the same batch.
            var repository = Field(data, $"r{i}");
            foreach (var thread in groups[i])
            {
                if (Field(repository, $"s{thread.Number}") is { ValueKind: JsonValueKind.Object } subject)
                    result[thread.Id] = ReadSubject(subject, thread.Kind);
            }
        }
        return result;
    }

    private static string SubjectFields(NotificationThread thread, bool includeLatest = true)
    {
        var comments = thread is { Section: InboxSection.Inbox, LastReadAt: not null }
            ? "comments(last: 10) { totalCount nodes { createdAt } }"
            : "comments { totalCount }";
        var state = thread.Kind == ThreadKind.PullRequest
            ? "isDraft reviewDecision commits(last: 1) { nodes { commit { statusCheckRollup { state } } } }"
            : "stateReason";
        var latest = includeLatest && thread.Section == InboxSection.Inbox
            ? LatestActivityFields(thread.Kind == ThreadKind.PullRequest) : "";
        var author = includeLatest ? "author { login }" : "author { login url avatarUrl(size: 80) }";
        var branches = !includeLatest && thread.Kind == ThreadKind.PullRequest ? """
            additions deletions
            baseRefName baseRef { name } baseRepository { url }
            headRefName headRef { name } headRepository { url }
            """ : "";
        return $"title state createdAt locked {author} {comments} {state} {latest} {branches}";
    }

    // Fetch only the last event's preview in the existing batch. The review
    // count includes comments beyond the first page without loading their text.
    // The detail query already has these fields in its full timeline.
    private static string LatestActivityFields(bool isPr)
    {
        var prFields = isPr ? """
            ... on MergedEvent { createdAt actor { login } }
            ... on ConvertToDraftEvent { createdAt actor { login } }
            ... on ReadyForReviewEvent { createdAt actor { login } }
            ... on PullRequestCommit { commit { committedDate messageHeadline author { name user { login } } } }
            ... on PullRequestReview { author { login } state submittedAt body comments { totalCount } }
            """ : "";
        return $$"""
            timelineItems(last: 1, itemTypes: [{{TimelineTypes(isPr)}}]) {
              nodes {
                __typename
                ... on IssueComment { createdAt author { login } body }
                ... on ClosedEvent { createdAt actor { login } }
                ... on ReopenedEvent { createdAt actor { login } }
                {{prFields}}
              }
            }
            """;
    }

    private static ActivitySummary? ReadLatest(JsonElement subject)
    {
        var latest = Nodes(subject, "timelineItems").LastOrDefault();
        var kind = Text(latest, "__typename") switch
        {
            "PullRequestReview" => ActivityKind.Review,
            "PullRequestCommit" => ActivityKind.Commit,
            "IssueComment" => ActivityKind.Comment,
            "MergedEvent" => ActivityKind.Merged,
            "ClosedEvent" => ActivityKind.Closed,
            "ReopenedEvent" => ActivityKind.Reopened,
            "ReadyForReviewEvent" => ActivityKind.Ready,
            "ConvertToDraftEvent" => ActivityKind.Draft,
            _ => (ActivityKind?)null,
        };
        if (kind == null) return null;
        var when = kind switch
        {
            ActivityKind.Commit => Field(Field(latest, "commit"), "committedDate"),
            ActivityKind.Review => Field(latest, "submittedAt"),
            _ => Field(latest, "createdAt"),
        };
        if (when.ValueKind != JsonValueKind.String) return null;
        var author = Field(Field(latest, "commit"), "author");
        var actor = Text(Field(latest, "author"), "login") ?? Text(Field(latest, "actor"), "login")
            ?? Text(Field(author, "user"), "login") ?? Text(author, "name");
        var message = (kind == ActivityKind.Commit ? Text(Field(latest, "commit"), "messageHeadline")
            : Text(latest, "body"))?.Trim();
        // Retain only enough source for a two-line Markdown preview.
        if (message is { Length: > 1024 })
            message = message[..(char.IsHighSurrogate(message[1023]) ? 1023 : 1024)];
        var count = Number(Field(latest, "comments"), "totalCount") ?? 0;
        return new ActivitySummary(kind.Value, when.GetDateTimeOffset(), actor, Text(latest, "state"), count, message);
    }

    private static int? Number(JsonElement source, string field) =>
        Field(source, field) is { ValueKind: JsonValueKind.Number } number ? number.GetInt32() : null;

    private static BranchReference? Branch(JsonElement subject, string side)
    {
        if (Text(subject, side + "RefName") is not { Length: > 0 } name) return null;
        var repository = GitHubUrl(Field(subject, side + "Repository"));
        var owner = repository?.Segments.ElementAtOrDefault(1)?.TrimEnd('/');
        var label = string.IsNullOrEmpty(owner) ? name : $"{owner}:{name}";
        // GitHub retains the name of a deleted branch even after its ref disappears.
        if (repository == null || Field(subject, side + "Ref").ValueKind != JsonValueKind.Object)
            return new BranchReference(label, null);
        var path = string.Join("/", name.Split('/').Select(Uri.EscapeDataString));
        return new BranchReference(label, new Uri($"{repository}/tree/{path}"));
    }

    internal static SubjectDetails ReadSubject(JsonElement subject, ThreadKind kind, bool includeConversation = false)
    {
        var state = (kind, Text(subject, "state")) switch
        {
            (ThreadKind.PullRequest, "MERGED") => SubjectState.Merged,
            (ThreadKind.PullRequest, "CLOSED") => SubjectState.Closed,
            (ThreadKind.PullRequest, "OPEN") => Flag(subject, "isDraft") ? SubjectState.Draft : SubjectState.Open,
            (ThreadKind.Issue, "OPEN") => Text(subject, "stateReason") == "REOPENED"
                ? SubjectState.Reopened : SubjectState.Open,
            (ThreadKind.Issue, "CLOSED") => Text(subject, "stateReason") switch
            {
                "NOT_PLANNED" => SubjectState.NotPlanned,
                "DUPLICATE" => SubjectState.Duplicate,
                _ => SubjectState.Completed,
            },
            _ => SubjectState.Unknown,
        };
        var head = Field(Nodes(subject, "commits").LastOrDefault(), "commit");
        var checks = Text(Field(head, "statusCheckRollup"), "state") switch
        {
            "SUCCESS" => CheckStatus.Passed,
            "FAILURE" or "ERROR" => CheckStatus.Failed,
            "PENDING" or "EXPECTED" => CheckStatus.Pending,
            _ => CheckStatus.None,
        };
        var comments = Nodes(subject, "comments").Select(c => c.GetProperty("createdAt").GetDateTimeOffset()).ToArray();
        return new SubjectDetails(state, Text(Field(subject, "author"), "login"), Flag(subject, "locked"),
            checks, Field(Field(subject, "comments"), "totalCount") is { ValueKind: JsonValueKind.Number } count
                ? count.GetInt32() : comments.Length, comments, Text(subject, "reviewDecision"), Text(subject, "title"),
            Field(subject, "createdAt") is { ValueKind: JsonValueKind.String } opened ? opened.GetDateTimeOffset() : null,
            ReadLatest(subject), includeConversation ? ReadConversationInfo(subject) : null);
    }

    private static ConversationInfo ReadConversationInfo(JsonElement subject)
    {
        var author = Field(subject, "author");
        return new ConversationInfo(GitHubUrl(author), AvatarUrl(author), Branch(subject, "base"), Branch(subject, "head"),
            Number(subject, "additions"), Number(subject, "deletions"));
    }

    private static (string Owner, string Name) SplitRepository(NotificationThread thread)
    {
        var parts = thread.Repository.Split('/');
        return (parts[0], parts[1]);
    }

    private static JsonElement Field(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement parent, string name) =>
        Field(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool Flag(JsonElement parent, string name) => Field(parent, name).ValueKind == JsonValueKind.True;

    private static IEnumerable<JsonElement> Nodes(JsonElement parent, string name) =>
        Field(Field(parent, name), "nodes") is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Object)
            : [];
}
