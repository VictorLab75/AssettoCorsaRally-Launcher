using AcrLauncher.Core;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AcrLauncher.App;

/// <summary>Feeds the actions log (<see cref="ActionLog"/>) from the window: every button and menu clicked, and when the
/// window stops answering (a launcher ended from the Task Manager leaves no crash record).</summary>
static class ActionWatch
{
    static System.Threading.Timer? _timer;
    static int _unanswered;

    public static void Start()
    {
        Button.ClickEvent.AddClassHandler<Button>((b, e) => { if (ReferenceEquals(e.Source, b)) Clicked(b, b.Content); }, handledEventsToo: true);
        MenuItem.ClickEvent.AddClassHandler<MenuItem>((m, e) => { if (ReferenceEquals(e.Source, m)) Clicked(m, m.Header); }, handledEventsToo: true);
        // counted in ticks, not in time: a PC that slept isn't a frozen window
        _timer = new(_ =>
        {
            var n = Interlocked.Increment(ref _unanswered);
            if (n == 3) ActionLog.Add("the window isn't answering");
            Dispatcher.UIThread.Post(() =>
            {
                if (Interlocked.Exchange(ref _unanswered, 0) is var missed and >= 3) ActionLog.Add($"the window answers again, after some {missed * 5} s");
            });
        }, null, 5000, 5000);
    }

    static void Clicked(Control c, object? content)
    {
        try
        {
            var text = content as string ?? c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            var what = string.Join(" ", new[] { c.Name, c.Tag as string, text is { Length: > 0 } ? $"\"{(text.Length > 60 ? text[..60] + "…" : text)}\"" : null, ToolTip.GetTip(c) as string is { } tip && text is null ? $"({tip})" : null }
                .Where(s => !string.IsNullOrEmpty(s)));
            ActionLog.Add($"click: {(what.Length > 0 ? what : c.GetType().Name)}{(c is ToggleButton { IsChecked: { } on } ? on ? " → on" : " → off" : "")}");
        }
        catch (Exception e) when (e is InvalidOperationException) { } // the log never gets in the way of a click
    }
}
