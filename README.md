# GitHub Inbox

A Windows inbox for issue and pull request notifications on GitHub.com. The app uses WinUI 3 and Microsoft.UI.Reactor. `Inbox.Core` handles authentication, synchronization, and GitHub API calls through Octokit.

## Run

Install the .NET 11 SDK and [GitHub CLI](https://cli.github.com/) on Windows. Sign in once if the GitHub CLI does not already have an active GitHub.com account. Run these commands from the repository root.

```powershell
gh auth status --hostname github.com
if ($LASTEXITCODE -ne 0) { gh auth login --hostname github.com }
dotnet build
dotnet run --project Inbox
```

On each sync, the app calls [`gh auth token --hostname github.com`](https://cli.github.com/manual/gh_auth_token) with redirected output and passes the token to Octokit in memory. The app never prints or saves the token. If access is denied, check the active account, notification permissions, and access to the relevant repositories.

To build an unpackaged executable for local use, run the following from the same directory. Keep the published files together.

```powershell
dotnet publish Inbox -c Release -p:WindowsPackageType=None -o artifacts/publish
.\artifacts\publish\Inbox.exe
```

## Triage

- **Inbox** contains unread issues and pull requests, newest first. Selecting a row previews the conversation without marking it read. Hover over a row and select the checkmark to move it to **Read**.
- **Read** offers **Move all to Done**. With filters or search active, **Move matches to Done** applies only to the matching rows. The app rechecks items during a batch and skips ones with new activity. **Stop** leaves completed moves in place.
- **Done** contains notifications marked done on GitHub. A new unread notification returns the same issue or pull request to Inbox. A row can show new comments, review decisions, or failed checks. A plus sign on a comment count indicates a lower bound.
- Right-click a row or press **Shift+F10** to open it on GitHub, copy its number, link, or title, or change its read or done status. Copying the number gives just the digits.
- Combine repository, type, state, and notification reason filters. Search by title, repository, author, or number. The conversation loads recent activity first and offers earlier pages when available.

Read and Done actions update [GitHub notifications](https://docs.github.com/en/rest/activity/notifications) and sync across clients. Only issue and pull request notifications are listed. The app fetches changes at GitHub’s polling interval, at least a minute apart. **F5** performs a full refresh. **Ctrl+F** focuses search and **F6** cycles between panes.

## Tests

Run the service tests with an isolated HTTP transport. They do not require GitHub credentials.

```powershell
dotnet test Inbox.Core.Tests --filter "TestCategory!=Live"
```

The optional live test reads notifications, issue and pull request details, and conversations for the active GitHub CLI account. It does not mark notifications read or done.

```powershell
$env:INBOX_LIVE_TESTS = "1"
dotnet test Inbox.Core.Tests --filter "TestCategory=Live"
Remove-Item Env:INBOX_LIVE_TESTS
```

The app embeds [Primer Octicons 19.43.1](https://github.com/primer/octicons/tree/%40primer/octicons-react%4019.43.1) under their [MIT license](Inbox/Assets/Octicons/LICENSE).
