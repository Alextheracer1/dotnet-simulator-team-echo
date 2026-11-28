using Spectre.Console;
using Spectre.Console.Rendering;
using TeamConsoleShared.Components;

namespace TeamConsoleShared.Layout;

/// <summary>
/// Fluent builder for composing full-screen simulator dashboards.
/// </summary>
public sealed class SimulationDashboard
{
    private SimulationHeader? _header;
    private readonly List<IRenderable> _sections = new();
    private string? _alertMessage;
    private string _alertStyle = "bold white on red";
    private string? _noticeMessage;
    private string _noticeStyle = "bold black on gold1";
    private readonly List<(string Key, string Description)> _keyBindings = new();

    public SimulationDashboard WithHeader(Action<SimulationHeader> configure)
    {
        _header = new SimulationHeader();
        configure(_header);
        return this;
    }

    public SimulationDashboard WithHeader(SimulationHeader header)
    {
        _header = header;
        return this;
    }

    public SimulationDashboard AddSection(string title, IRenderable content, Color? borderColor = null)
    {
        var panel = new Panel(content)
            .Header($"[bold white]{Markup.Escape(title)}[/]")
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(foreground: borderColor ?? Color.Grey42))
            .Expand();

        _sections.Add(panel);
        return this;
    }

    public SimulationDashboard AddMetricsSection(
        string title,
        IEnumerable<MetricItem> metrics,
        int columns = 2,
        Color? borderColor = null)
    {
        var grid = MetricGrid.Create(metrics, columns);
        return AddSection(title, grid, borderColor);
    }

    /// <summary>
    /// Adds two sections side-by-side in a responsive 2-column layout.
    /// </summary>
    public SimulationDashboard AddTwoColumns(
        (string Title, IRenderable Content) left,
        (string Title, IRenderable Content) right,
        Color? borderColor = null)
    {
        var leftPanel = new Panel(left.Content)
            .Header($"[bold white]{Markup.Escape(left.Title)}[/]")
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(foreground: borderColor ?? Color.Grey42))
            .Expand();

        var rightPanel = new Panel(right.Content)
            .Header($"[bold white]{Markup.Escape(right.Title)}[/]")
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(foreground: borderColor ?? Color.Grey42))
            .Expand();

        int consoleWidth = 120;
        if (!Console.IsOutputRedirected)
        {
            try
            {
                consoleWidth = Console.WindowWidth;
            }
            catch
            {
                // Fallback to default
            }
        }

        var colWidth = Math.Max(20, (consoleWidth - 2) / 2);
        var table = new Table().NoBorder().HideHeaders().Expand();
        table.AddColumn(new TableColumn("Left") { Width = colWidth });
        table.AddColumn(new TableColumn("Right") { Width = colWidth });
        table.AddRow(leftPanel, rightPanel);

        _sections.Add(table);
        return this;
    }

    /// <summary>
    /// Adds a prominent banner when an alert or fault condition is active.
    /// </summary>
    public SimulationDashboard WithAlert(string? message, string style = "bold white on red")
    {
        _alertMessage = message;
        _alertStyle = style;
        return this;
    }

    /// <summary>
    /// Adds a non-critical transient status/info banner (e.g. keypress feedback).
    /// Rendered only when no critical alert banner is active.
    /// </summary>
    public SimulationDashboard WithNotice(string? message, string style = "bold black on gold1")
    {
        _noticeMessage = message;
        _noticeStyle = style;
        return this;
    }

    public SimulationDashboard WithKeyBindings(params (string Key, string Description)[] bindings)
    {
        _keyBindings.Clear();
        _keyBindings.AddRange(bindings);
        return this;
    }

    public SimulationDashboard WithKeyBindings(IEnumerable<(string Key, string Description)> bindings)
    {
        _keyBindings.Clear();
        _keyBindings.AddRange(bindings);
        return this;
    }

    /// <summary>
    /// Compiles all dashboard elements into a single composite Spectre renderable.
    /// </summary>
    public IRenderable Build()
    {
        var layoutGrid = new Grid().Expand();
        layoutGrid.AddColumn(new GridColumn());

        // 1. Header
        if (_header != null)
        {
            layoutGrid.AddRow(_header.Build());
        }

        // 2. Alert or notice banner if active
        if (!string.IsNullOrWhiteSpace(_alertMessage))
        {
            var alertPanel = new Panel(new Markup($"[{_alertStyle}]  ⚠️  {Markup.Escape(_alertMessage)}  [/]"))
                .Border(BoxBorder.Double)
                .BorderStyle(new Style(foreground: Color.Red))
                .Expand();
            layoutGrid.AddRow(alertPanel);
        }
        else if (!string.IsNullOrWhiteSpace(_noticeMessage))
        {
            var noticePanel = new Panel(new Markup($"[{_noticeStyle}]  ℹ️  {Markup.Escape(_noticeMessage)}  [/]"))
                .Border(BoxBorder.Rounded)
                .BorderStyle(new Style(foreground: Color.Gold1))
                .Expand();
            layoutGrid.AddRow(noticePanel);
        }

        // 3. Main Sections
        foreach (var section in _sections)
        {
            layoutGrid.AddRow(section);
        }

        // 4. Keybinding footer
        if (_keyBindings.Count > 0)
        {
            layoutGrid.AddRow(KeyBindingBar.Create(_keyBindings));
        }

        return layoutGrid;
    }

    /// <summary>
    /// Directly writes the dashboard to the console with frame lifecycle management,
    /// window size validation, and vertical clipping to prevent terminal scrolling.
    /// </summary>
    public void Render(bool clearConsole = false)
    {
        if (!Console.IsOutputRedirected)
        {
            try
            {
                int currentWidth = Console.WindowWidth;
                int currentHeight = Console.WindowHeight;

                // Minimum dimensions for readable dashboard layout
                const int minWidth = 70;
                const int minHeight = 14;

                if (currentWidth < minWidth || currentHeight < minHeight)
                {
                    RenderSmallTerminalWarning(currentWidth, currentHeight, minWidth, minHeight);
                    return;
                }
            }
            catch
            {
                // Fallback for redirected or constrained console environments
            }
        }

        SimulationTheme.PrepareFrame(clearConsole);

        var maxLines = !Console.IsOutputRedirected
            ? Math.Max(5, Console.WindowHeight - 1)
            : int.MaxValue;

        var renderable = new CroppedRenderable(Build(), maxLines);
        AnsiConsole.Write(renderable);

        SimulationTheme.EndFrame();
    }

    private static void RenderSmallTerminalWarning(int width, int height, int minWidth, int minHeight)
    {
        SimulationTheme.PrepareFrame();

        var warning = new Panel(new Markup(
            $"[bold yellow]⚠️  Terminal zu klein[/]\n\n" +
            $"[grey74]Aktuelle Größe:[/] [bold cyan]{width} x {height}[/]\n" +
            $"[grey74]Mindestgröße:[/]   [bold green]{minWidth} x {minHeight}[/]\n\n" +
            $"[grey62]Bitte vergrößern Sie das Konsolenfenster.[/]"))
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(foreground: Color.Yellow))
            .Header("[bold red] Energy Twin [/]")
            .Expand();

        var maxLines = Math.Max(3, height - 1);
        AnsiConsole.Write(new CroppedRenderable(warning, maxLines));

        SimulationTheme.EndFrame();
    }
}
