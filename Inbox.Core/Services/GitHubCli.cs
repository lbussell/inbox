using System.ComponentModel;
using System.Diagnostics;

namespace Inbox.Services;

internal static class GitHubCli
{
    public static async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        // Pin the host so a GH_HOST override never sends an enterprise token to github.com.
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("gh")
            {
                ArgumentList = { "auth", "token", "--hostname", "github.com" },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };

        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            throw new InvalidOperationException("Install GitHub CLI (gh), then run gh auth login and retry.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await stderr.ConfigureAwait(false);
            var token = (await stdout.ConfigureAwait(false)).Trim();
            if (process.ExitCode != 0 || string.IsNullOrEmpty(token))
                throw new InvalidOperationException("Run gh auth login --hostname github.com, then retry.");

            return token;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("GitHub CLI timed out. Check gh auth status and retry.");
        }
    }
}
