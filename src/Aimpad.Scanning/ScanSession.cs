using System.Windows.Automation;
using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed record RootScanSnapshot(ScanRoot Root, Target[] Targets, long Updated, nint Foreground,
    bool Complete, int Visited, int PendingDepth, int RejectedType, int RejectedVisibility, int RejectedHit, int Errors, long ElapsedMs)
{
    public bool EventsSubscribed { get; init; }
    public int NodeRetries { get; init; }
    public int SkippedNodes { get; init; }
    public int SkippedBranches { get; init; }
    public int UndefinedTargets { get; init; }
    public string? Failure { get; init; }
    public string? FailureKind { get; init; }
    public string? FailureOperation { get; init; }
    public string? FailurePhase { get; init; }
    public CachedTarget[] Entries { get; init; } = Array.Empty<CachedTarget>();
    public string? RootRuntimeId { get; init; }
    public bool IsUsable(nint foreground, bool desktopHasFocus) =>
        ScanPolicy.IsUsable(Root.Scope, Foreground, foreground, desktopHasFocus);
}

public sealed class ScanSession : IScanSession
{
    private static readonly AutomationProperty[] CachedProperties =
    [
        AutomationElement.BoundingRectangleProperty, AutomationElement.NameProperty, AutomationElement.IsOffscreenProperty,
        AutomationElement.IsEnabledProperty, AutomationElement.IsKeyboardFocusableProperty, AutomationElement.ControlTypeProperty,
        AutomationElement.IsInvokePatternAvailableProperty, AutomationElement.IsSelectionItemPatternAvailableProperty,
        AutomationElement.IsTogglePatternAvailableProperty, AutomationElement.IsExpandCollapsePatternAvailableProperty,
        AutomationElement.IsValuePatternAvailableProperty, AutomationElement.IsRangeValuePatternAvailableProperty,
        AutomationElement.IsTextPatternAvailableProperty
    ];

    private readonly ScanRoot root;
    private readonly CacheRequest cache;
    private readonly bool verifyOcclusion;
    private readonly NodeScanSession<AutomationElement> session;

    public bool Complete => session.Complete;
    internal string? ActiveTabRuntimeId { get; private set; }

    public ScanSession(ScanRoot root, bool verifyOcclusion = true, NodeRecovery? recovery = null, Action<NodeProgress>? nodeProgress = null,
        AutomationElement? startElement = null, string[]? baseAncestors = null, Action<string, AutomationElement>? onNodeResolved = null,
        nint? explorerTab = null)
    {
        this.root = root; this.verifyOcclusion = verifyOcclusion;
        cache = CreateElementCacheRequest();
        var active = explorerTab ?? (ExplorerTabs.AppliesTo(root) ? ExplorerTabs.Active(root.Handle) : 0);
        // Win11 文件资源管理器专用：只检查顶层窗口的直接子节点。
        // 在读取、索引和枚举子项前剪掉后台 ShellTabWindowClass，保留公共标签栏。
        bool SkipBackgroundTab(AutomationElement node, string? id)
        {
            var hwnd = (nint)node.Current.NativeWindowHandle;
            if (hwnd == active) ActiveTabRuntimeId = id;
            return ExplorerTabs.IsBackground(root.Handle, active, hwnd);
        }
        session = new(root, recovery, nodeProgress,
            startElement is not null ? () => startElement : () => AutomationElement.FromHandle(root.Handle), Read,
            element => TreeWalker.ControlViewWalker.GetFirstChild(element),
            element => TreeWalker.ControlViewWalker.GetNextSibling(element),
            element => string.Join(".", element.GetRuntimeId()),
            baseAncestors, onNodeResolved, active != 0 && startElement is null ? SkipBackgroundTab : null);
    }

    public static CacheRequest CreateElementCacheRequest()
    {
        var request = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        foreach (var property in CachedProperties) request.Add(property);
        return request;
    }

    public static (bool StrongAction, bool HasValue) ReadPatterns(AutomationElement cached, bool focusable)
    {
        bool Has(AutomationProperty property) => cached.GetCachedPropertyValue(property) is true;
        var strongAction = Has(AutomationElement.IsInvokePatternAvailableProperty) ||
            Has(AutomationElement.IsSelectionItemPatternAvailableProperty) ||
            Has(AutomationElement.IsTogglePatternAvailableProperty) ||
            Has(AutomationElement.IsExpandCollapsePatternAvailableProperty);
        var hasValue = Has(AutomationElement.IsValuePatternAvailableProperty) ||
            Has(AutomationElement.IsRangeValuePatternAvailableProperty) ||
            (Has(AutomationElement.IsTextPatternAvailableProperty) && focusable);
        return (strongAction, hasValue);
    }

    public void Advance(int milliseconds, int maxSteps = 180) => session.Advance(milliseconds, maxSteps);

    private NodeReadResult Read(AutomationElement element)
    {
        var cached = element.GetUpdatedCache(cache);
        var info = cached.Cached; var type = info.ControlType;
        var (strongAction, hasValue) = ReadPatterns(cached, info.IsKeyboardFocusable);
        var container = type == ControlType.Pane || type == ControlType.Group || type == ControlType.Document;
        var typical = type == ControlType.Button || type == ControlType.Hyperlink || type == ControlType.Edit || type == ControlType.ComboBox ||
            type == ControlType.MenuItem || type == ControlType.Slider || type == ControlType.TabItem || type == ControlType.CheckBox ||
            type == ControlType.RadioButton || type == ControlType.ListItem || type == ControlType.TreeItem || type == ControlType.Spinner ||
            type == ControlType.SplitButton || type == ControlType.HeaderItem;
        if (!ScanPolicy.IsActionable(type == ControlType.Window, container, strongAction, hasValue, info.IsKeyboardFocusable, typical, type is null))
            return new(Rejection: NodeRejection.Type);
        var rect = info.BoundingRectangle;
        if (!info.IsEnabled) return new(Rejection: NodeRejection.Disabled);
        var box = new Box(rect.X, rect.Y, rect.Width, rect.Height);
        if (info.IsOffscreen || !ScanPolicy.IsValidBounds(box)) return new(Rejection: NodeRejection.Visibility);
        if (verifyOcclusion && NativeWindows.RootAt(box.Center) != root.HitWindow) return new(Rejection: NodeRejection.Hit);
        var headerHeight = 0;
        if (type == ControlType.Slider && element.Current.FrameworkId == "XAML" &&
            TreeWalker.ControlViewWalker.GetFirstChild(element) is { } label && label.Current.ControlType == ControlType.Text)
        {
            var header = label.Current.BoundingRectangle;
            if (!header.IsEmpty && header.Top >= rect.Top - 1 && header.Bottom < rect.Bottom - 4)
                headerHeight = (int)Math.Ceiling(header.Bottom - rect.Top);
        }
        return new(new(root.Handle + ":" + box, NodeRetryPolicy.Label(info.Name, type?.ProgrammaticName),
            box.X, box.Y, box.Width, box.Height, root.HitWindow, headerHeight), UnknownType: type is null, IsContainer: container);
    }

    public RootScanSnapshot Capture(nint foreground, bool includeTargets = true) => session.Capture(foreground, includeTargets);
}
