using Inbox.UI.Shared;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal sealed record CopyCommitShaProps(string Sha, double Size, Action<string?> OnError);

internal sealed class CopyCommitSha : Component<CopyCommitShaProps>
{
    public override Element Render()
    {
        var (sha, size, onError) = Props;
        var (copied, setCopied) = UseState(false);
        UseEffect(() =>
        {
            if (!copied) return () => { };
            var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => setCopied(false);
            timer.Start();
            return () => timer.Stop();
        }, copied);

        var label = copied ? "SHA copied" : "Copy full SHA";
        return Button(Icon(FontIcon(copied ? Glyphs.Check : Glyphs.Copy, fontSize: 16)),
                () => setCopied(ThreadActions.CopyText(sha, onError)))
            .SubtleButton().Size(size, size).Padding(6)
            .AutomationId($"CopySha_{sha}").AutomationName(label).ToolTip(label);
    }
}
