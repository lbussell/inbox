namespace Inbox.UI.Shared;

/// <summary>
/// Segoe Fluent Icons glyph codepoints and custom vector icon paths.
/// </summary>
internal static class Glyphs
{
    public const string Email = "\uE715";       // Mail
    public const string GitHub = "\uE943";      // Code
    public const string Teams = "\uE8BD";       // Message
    public const string Calendar = "\uE787";    // Calendar
    public const string SharePoint = "\uE8A5";  // Document

    public const string Archive = "\uE7B8";     // Package / Archive
    public const string Restore = "\uE7A7";     // Undo / Restore to Inbox
    public const string Mute = "\uE7ED";        // RingerSilent
    public const string Unmute = "\uEA8F";      // Ringer
    public const string Refresh = "\uE72C";
    public const string Settings = "\uE713";
    public const string Copy = "\uE8C8";
    public const string Dismiss = "\uE711";     // ChromeClose
    public const string Inbox = "\uE715";
    public const string Search = "\uE721";

    // Native 16x16 Git Pull Request path strictly within [1, 15] x [1, 15].
    public const string GitHubPullRequestPath =
        "M3.25 1A2.25 2.25 0 0 0 2.5 5.37v5.26a2.25 2.25 0 1 0 1.5 0V5.37A2.25 2.25 0 0 0 3.25 1Zm0 1.5a.75.75 0 1 1 0 1.5.75.75 0 0 1 0-1.5Zm0 9.5a.75.75 0 1 1 0 1.5.75.75 0 0 1 0-1.5ZM7.97 1.22a.75.75 0 0 1 1.06 1.06L8.31 3h2.19a3 3 0 0 1 3 3v4.63a2.25 2.25 0 1 1-1.5 0V6a1.5 1.5 0 0 0-1.5-1.5H8.31l.72.72a.75.75 0 1 1-1.06 1.06l-2-2a.75.75 0 0 1 0-1.06l2-2ZM12.75 12a.75.75 0 1 0 0 1.5.75.75 0 0 0 0-1.5Z";
}
