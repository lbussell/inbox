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

- **Inbox** contains unread issues and pull requests, newest first. Selecting a row previews the conversation without marking it read. Hover over a row and select **Mark as read** to move it to **Read**.
- **New** beside the issue or pull request icon means GitHub has no previous read time for this conversation or it was opened after that time. A dot marks each new event. On returning threads a dotted rule separates **Previously seen** events from **New activity**, even within a day. Changing the sort order moves the label to the section that follows the rule. Previewing an item leaves these markers intact.
- Review summaries include the reviewer’s decision and the number of inline comments, such as *alex approved with 2 comments*. Comment previews start with the author’s name, as in *alex: This looks good*. Commit previews include the message. A failed check or a count of new comments appears on a separate line.
- **Read** offers **Move all to Done** for the selected dates. **Move matches to Done** respects search and filters. The button waits for the range and any required filter data to finish loading. The app rechecks each item and skips ones with new activity. **Stop** leaves completed moves in place.
- **Done** contains notifications marked done on GitHub. A new unread notification returns the same issue or pull request to Inbox. A row can show new comments, review decisions, or failed checks. A plus sign on a comment count indicates a lower bound.
- Right-click an issue or pull request or press **Shift+F10** to open it on GitHub, copy its number, link, or title, or change its read or done status. Copying the number gives just the digits. Date headings have no item menu.
- In the detail pane, select the repository, issue or PR number, or checks to open the corresponding GitHub page. The destination branch is on the left and the source is on the right. Hover to see the full branch name. Select a branch to browse it or the addition and deletion counts to view the diff.
- In the timeline, names link to profiles and review file paths to the discussion. For commits, select the subject or short SHA to open the commit, or use **Copy full SHA** beside it. Hover over a timestamp to see the full date. Use the **Open on GitHub** button at the top right of other events to follow their permalinks when available. Right-click an event to copy its link or message. References such as `#42`, `owner/project#42`, and `@alex` in comment text are also links.
- Combine repository, type, state, and notification reason filters. Search by title, repository, `#number`, or `@author`.

Read and Done actions update [GitHub notifications](https://docs.github.com/en/rest/activity/notifications) and sync across clients. Only issue and pull request notifications are listed. The app fetches changes at GitHub’s polling interval, at least a minute apart. **F5** refreshes the dates already loaded. **Ctrl+F** focuses search and **F6** cycles between panes.

## Dates and loading

The sidebar opens to **Last 30 days**, including today. Dates use the notification’s last update in local time. **Filters → Date updated** also offers **Today**, **Yesterday**, **Last 7 days**, **Last 90 days**, and **Custom dates**. Both endpoints of a custom range are included.

- **Today**, **Yesterday**, **Earlier this week**, **Earlier this month**, and **Older** are fixed headings. The week starts on your system’s first day of the week. **Older** stays inside the chosen dates. Headings appear immediately. A **+** after a count means more items may follow. Empty headings disappear once their dates have been checked.
- The app starts with one page each of active and done notifications for the newest group, up to 50 per page. It skips completed empty groups and requests more as you scroll near the end. If the list is too short to scroll, choose **Load earlier notifications**. Each issue or PR appears once.
- **Inbox** and **Read** share GitHub’s active feed. **Done** loads independently. Search, filters, opening the repository picker and visiting **Read** request the remaining summaries for the current feed and selected dates. Leaving these views stops the extra requests and keeps pages already received. Choosing dates already covered reuses the same data.
- WinUI virtualizes the sidebar. The app preloads up to 12 issue or PR previews and fetches additional previews for visible and nearby rows. A state filter or `@author` search also looks up details for potential matches in batches.
- The detail pane requests the issue or PR directly from GitHub. It includes the opening post, current state, and up to 50 recent timeline entries per page, including comments, reviews, commits, and state changes. Inline review comments are paged separately. **Load earlier activity** reaches further back in the conversation, even before the sidebar’s date range.
- The app keeps up to 32 recently opened conversation pages in memory. Selecting an unchanged item again reuses its pages or joins a request already in progress. Switching between the last two loaded timelines in the same section also keeps your scroll position. New notification activity triggers a fresh lookup for that conversation. **F5**, changing the indexed range or account, and closing the app clear the cache.

[GitHub’s retention policy](https://docs.github.com/en/subscriptions-and-notifications/concepts/about-notifications#notification-retention-policy) keeps unsaved notifications for three months and saved ones indefinitely. The date picker can only return notifications GitHub still has.

## Tests

Run the service tests with an isolated HTTP transport. They do not require GitHub credentials.

```powershell
dotnet test Inbox.Core.Tests --filter "TestCategory!=Live&TestCategory!=Profile"
```

The optional live test reads notifications, issue and pull request details, and conversations for the active GitHub CLI account. It does not mark notifications read or done.

```powershell
$env:INBOX_LIVE_TESTS = "1"
dotnet test Inbox.Core.Tests --filter "TestCategory=Live"
Remove-Item Env:INBOX_LIVE_TESTS
```

To measure the service with the active account, run the read-only timing test. It reports elapsed times, row counts, and request counts for startup, the rest of the 30-day range, and revisiting two cached conversations. These timings exclude WinUI rendering.

```powershell
$env:INBOX_MEASURE = "1"
dotnet test Inbox.Core.Tests -c Release --filter "TestCategory=Profile" --logger "console;verbosity=detailed"
Remove-Item Env:INBOX_MEASURE
```

The app embeds [Primer Octicons 19.43.1](https://github.com/primer/octicons/tree/%40primer/octicons-react%4019.43.1) under their [MIT license](Inbox/Assets/Octicons/LICENSE).
