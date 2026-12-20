using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aimpad.Core;

namespace Aimpad.Scanning;

// Registration and removal remain on the scanner MTA thread. All COM references have
// matching releases; native structure callbacks accept a null SAFEARRAY runtimeId.
public sealed class ScanSubscriptions : IDisposable
{
    // Only subscribe to properties that affect geometry, visibility, actionability, or subtree layout.
    // High-frequency non-layout properties (Value, RangeValue, HasKeyboardFocus, ToggleState, IsSelected)
    // are intentionally excluded to avoid triggering needless scans on keystrokes or selection highlights.
    private static readonly int[] WatchedProperties =
    [
        AutomationElement.BoundingRectangleProperty.Id,
        AutomationElement.NameProperty.Id,
        AutomationElement.IsEnabledProperty.Id,
        ValuePattern.IsReadOnlyProperty.Id,
        AutomationElement.IsOffscreenProperty.Id,
        AutomationElement.IsKeyboardFocusableProperty.Id,
        ExpandCollapsePattern.ExpandCollapseStateProperty.Id,
        ScrollPattern.HorizontalScrollPercentProperty.Id,
        ScrollPattern.VerticalScrollPercentProperty.Id
    ];

    private static readonly int[] EventCachedProperties =
    [
        AutomationEventSink.RuntimeIdPropertyId,
        AutomationEventSink.BoundingRectanglePropertyId,
        AutomationEventSink.NamePropertyId,
        AutomationEventSink.IsEnabledPropertyId,
        AutomationEventSink.IsOffscreenPropertyId
    ];
    private static readonly int[] LayoutProperties = [AutomationEventSink.BoundingRectanglePropertyId, AutomationEventSink.IsOffscreenPropertyId];

    private readonly NativeAutomationEvents api;
    private readonly AutomationEventSink sink;
    private nint element, cacheRequest, structure, property, invoked;
    private bool hasStructure, hasProperty, hasInvoke, hasMenu, hasWindow;
    public bool Registered => hasStructure && hasProperty;

    public ScanSubscriptions(NativeAutomationEvents api, nint handle, Action<UiChangeEvent> signal, int? ownerProcessId = null,
        Action<string>? progress = null, bool layoutOnly = false)
    {
        this.api = api;
        NativeWindows.GetWindowThreadProcessId(handle, out var pid);
        sink = new(signal, pid == (ownerProcessId ?? Environment.ProcessId));
        try
        {
            progress?.Invoke("EventElementFromHandle");
            element = api.ElementFromHandle(handle);
            cacheRequest = api.CreateEventCacheRequest(EventCachedProperties);
            structure = Marshal.GetComInterfaceForObject<AutomationEventSink, IStructureEventSink>(sink);
            property = Marshal.GetComInterfaceForObject<AutomationEventSink, IPropertyEventSink>(sink);
            progress?.Invoke("AddStructureEvent");
            hasStructure = Attempt(() => api.AddStructure(element, structure, cacheRequest));
            progress?.Invoke("AddPropertyEvent");
            hasProperty = Attempt(() => api.AddProperty(element, property, layoutOnly ? LayoutProperties : WatchedProperties, cacheRequest));
            if (layoutOnly) return;
            invoked = Marshal.GetComInterfaceForObject<AutomationEventSink, IAutomationEventSink>(sink);
            progress?.Invoke("AddInvokeEvent");
            hasInvoke = Attempt(() => api.AddEvent(element, invoked, InvokePattern.InvokedEvent.Id, cacheRequest));
            progress?.Invoke("AddMenuEvent");
            hasMenu = Attempt(() => api.AddEvent(element, invoked, AutomationElement.MenuOpenedEvent.Id, cacheRequest));
            progress?.Invoke("AddWindowEvent");
            hasWindow = Attempt(() => api.AddEvent(element, invoked, WindowPattern.WindowOpenedEvent.Id, cacheRequest));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static bool Attempt(Action action)
    {
        try { action(); return true; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { return false; }
    }

    public void Dispose()
    {
        if (element != 0)
        {
            if (hasStructure) Attempt(() => api.RemoveStructure(element, structure));
            if (hasProperty) Attempt(() => api.RemoveProperty(element, property));
            if (hasInvoke) Attempt(() => api.RemoveEvent(element, invoked, InvokePattern.InvokedEvent.Id));
            if (hasMenu) Attempt(() => api.RemoveEvent(element, invoked, AutomationElement.MenuOpenedEvent.Id));
            if (hasWindow) Attempt(() => api.RemoveEvent(element, invoked, WindowPattern.WindowOpenedEvent.Id));
        }
        hasStructure = hasProperty = hasInvoke = hasMenu = hasWindow = false;
        Release(ref structure);
        Release(ref property);
        Release(ref invoked);
        Release(ref cacheRequest);
        Release(ref element);
        GC.KeepAlive(sink);
    }

    private static void Release(ref nint pointer)
    {
        if (pointer == 0) return;
        Marshal.Release(pointer);
        pointer = 0;
    }
}
