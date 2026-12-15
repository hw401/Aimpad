using System.Runtime.InteropServices;
using Aimpad.Core;

namespace Aimpad.Scanning;

// ABI and IIDs follow Windows SDK UIAutomationClient.h. Use native callbacks because
// .NET UIAutomationClient throws before dispatch when WinUI emits a null runtimeId.
[ComVisible(true), Guid("e81d1b4e-11c5-42f8-9754-e7036c79f054"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IStructureEventSink
{
    [PreserveSig] int HandleStructureChangedEvent(nint sender, int changeType, nint runtimeId);
}

[ComVisible(true), Guid("40cd37d4-c756-4b0c-8c6f-bddfeeb13b50"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPropertyEventSink
{
    [PreserveSig] int HandlePropertyChangedEvent(nint sender, int propertyId, [MarshalAs(UnmanagedType.Struct)] object? value);
}

[ComVisible(true), Guid("c270f6b5-5c69-4290-9745-7a7f97169468"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IFocusEventSink
{
    [PreserveSig] int HandleFocusChangedEvent(nint sender);
}

[ComVisible(true), Guid("146c3c17-f12e-4e22-8c27-f894b9b79c69"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAutomationEventSink
{
    [PreserveSig] int HandleAutomationEvent(nint sender, int eventId);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class AutomationEventSink : IStructureEventSink, IPropertyEventSink, IFocusEventSink, IAutomationEventSink
{
    public const int RuntimeIdPropertyId = 30000;
    public const int BoundingRectanglePropertyId = 30001;
    public const int NamePropertyId = 30005;
    public const int IsKeyboardFocusablePropertyId = 30009;
    public const int IsEnabledPropertyId = 30010;
    public const int IsOffscreenPropertyId = 30022;
    public const int HorizontalScrollPercentPropertyId = 30053;
    public const int VerticalScrollPercentPropertyId = 30055;
    public const int ExpandCollapseStatePropertyId = 30070;

    private static readonly string[] OwnStatusPrefixes = BuildOwnStatusPrefixes();

    private static string[] BuildOwnStatusPrefixes()
    {
        var prefixes = new HashSet<string>(StringComparer.Ordinal) { "App ·" };
        foreach (var lang in L.SupportedLanguages)
        {
            var table = L.TableOf(lang);
            prefixes.Add(table["ScanShellLabel"] + " ·");
            prefixes.Add(table["ScanGenericWaiting"]);
            prefixes.Add(table["ScanWaiting"]);
            var errorTemplate = table["ScanSchedulerError"];
            var placeholder = errorTemplate.IndexOf('{');
            prefixes.Add(placeholder > 0 ? errorTemplate[..placeholder] : errorTemplate);
        }
        return [.. prefixes];
    }

    private readonly Action<UiChangeEvent> signal;
    private readonly bool ownWindow;

    public AutomationEventSink(Action<UiChangeEvent> signal, bool ownWindow = false)
    {
        this.signal = signal;
        this.ownWindow = ownWindow;
    }

    private int Notify(UiChangeEvent change)
    {
        try { signal(change); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return 0;
    }

    public int HandleStructureChangedEvent(nint sender, int changeType, nint runtimeId)
    {
        // Only read pre-cached properties from sender (pure in-process memory read).
        var senderId = NativeAutomationEvents.TryReadCachedRuntimeId(sender);
        var removedId = changeType == 1 ? NativeAutomationEvents.TryReadSafeArrayRuntimeId(runtimeId) : null;
        return Notify(new(ScanRefreshReason.Structure, RuntimeId: senderId, RemovedRuntimeId: removedId, StructureChangeType: changeType));
    }

    public int HandleFocusChangedEvent(nint sender) => Notify(new(ScanRefreshReason.Focus));

    public int HandleAutomationEvent(nint sender, int eventId)
    {
        var senderId = NativeAutomationEvents.TryReadCachedRuntimeId(sender);
        return Notify(new(ScanRefreshReason.Invocation, RuntimeId: senderId, EventId: eventId));
    }

    public int HandlePropertyChangedEvent(nint sender, int propertyId, object? value)
    {
        // Ignore only our scanner-status text, to avoid a scan/status/event feedback loop.
        // No cross-process property calls occur in any event callback; only pre-cached values are read.
        if (ownWindow && propertyId == NamePropertyId && value is string text)
        {
            foreach (var prefix in OwnStatusPrefixes)
                if (text.StartsWith(prefix, StringComparison.Ordinal)) return 0;
        }
        var senderId = NativeAutomationEvents.TryReadCachedRuntimeId(sender);
        var (cachedName, cachedEnabled, cachedOffscreen, cachedRect) = NativeAutomationEvents.TryReadCachedState(sender);
        var name = propertyId == NamePropertyId && value is string newName ? newName : cachedName;
        var isEnabled = propertyId == IsEnabledPropertyId && value is bool newEnabled ? newEnabled : cachedEnabled;
        var isOffscreen = propertyId == IsOffscreenPropertyId && value is bool newOffscreen ? newOffscreen : cachedOffscreen;
        double? x = cachedRect?.X, y = cachedRect?.Y, width = cachedRect?.Width, height = cachedRect?.Height;
        if (propertyId == BoundingRectanglePropertyId && value is double[] rect && rect.Length == 4)
        {
            x = rect[0]; y = rect[1]; width = rect[2]; height = rect[3];
        }
        return Notify(new(ScanRefreshReason.Property, RuntimeId: senderId, PropertyId: propertyId,
            Name: name, IsEnabled: isEnabled, IsOffscreen: isOffscreen, X: x, Y: y, Width: width, Height: height));
    }
}

public sealed class NativeAutomationEvents : IDisposable
{
    private nint client;
    private readonly bool comInitialized;

    public NativeAutomationEvents()
    {
        var initialized = CoInitializeEx(0, 0);
        if (initialized < 0) Marshal.ThrowExceptionForHR(initialized);
        comInitialized = true;
        var clsid = new Guid("ff48dba4-60ef-4201-aa87-54103eef594e");
        var iid = new Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee");
        var result = CoCreateInstance(ref clsid, 0, 1, ref iid, out client);
        if (result < 0) { CoUninitialize(); Marshal.ThrowExceptionForHR(result); }
    }

    private static T Method<T>(nint comObject, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(comObject), slot * IntPtr.Size));

    private T Method<T>(int slot) where T : Delegate => Method<T>(client, slot);
    private static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }

    public nint ElementFromHandle(nint window)
    {
        Check(Method<ElementFromHandleCall>(6)(client, window, out var element));
        if (element == 0) throw new InvalidOperationException("UIA returned no element for the window.");
        return element;
    }

    public nint CreateEventCacheRequest(params int[] properties)
    {
        Check(Method<CreateCacheRequestCall>(20)(client, out var request));
        if (request == 0) throw new InvalidOperationException("UIA returned no cache request.");
        try
        {
            var addProperty = Method<CacheAddPropertyCall>(request, 3);
            foreach (var property in properties) Check(addProperty(request, property));
            return request;
        }
        catch
        {
            Marshal.Release(request);
            throw;
        }
    }

    public void AddStructure(nint element, nint sink, nint cacheRequest = 0) => Check(Method<AddRootCall>(37)(client, element, 7, cacheRequest, sink));
    public void RemoveStructure(nint element, nint sink) => Check(Method<RemoveRootCall>(38)(client, element, sink));
    public void AddProperty(nint element, nint sink, int[] properties, nint cacheRequest = 0) => Check(Method<AddPropertyCall>(34)(client, element, 7, cacheRequest, sink, properties, properties.Length));
    public void RemoveProperty(nint element, nint sink) => Check(Method<RemoveRootCall>(36)(client, element, sink));
    public void AddFocus(nint sink) => Check(Method<AddFocusCall>(39)(client, 0, sink));
    public void RemoveFocus(nint sink) => Check(Method<RemoveFocusCall>(40)(client, sink));
    public void AddEvent(nint element, nint sink, int id, nint cacheRequest = 0) => Check(Method<AddEventCall>(32)(client, id, element, 7, cacheRequest, sink));
    public void RemoveEvent(nint element, nint sink, int id) => Check(Method<RemoveEventCall>(33)(client, id, element, sink));

    public static string? TryReadCachedRuntimeId(nint element)
    {
        if (element == 0) return null;
        try
        {
            if (Method<GetCachedPropertyCall>(element, 12)(element, AutomationEventSink.RuntimeIdPropertyId, out var value) >= 0 &&
                value is int[] ids && ids.Length > 0)
                return string.Join(".", ids);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return null;
    }

    public static (string? Name, bool? IsEnabled, bool? IsOffscreen, Box? Rect) TryReadCachedState(nint element)
    {
        if (element == 0) return default;
        string? name = null;
        bool? enabled = null, offscreen = null;
        Box? rect = null;
        try
        {
            if (Method<GetCachedNameCall>(element, 55)(element, out var bstr) >= 0 && bstr != 0)
            {
                try { name = Marshal.PtrToStringBSTR(bstr); }
                finally { Marshal.FreeBSTR(bstr); }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        try
        {
            if (Method<GetCachedBoolCall>(element, 60)(element, out var value) >= 0) enabled = value != 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        try
        {
            if (Method<GetCachedBoolCall>(element, 70)(element, out var value) >= 0) offscreen = value != 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        try
        {
            if (Method<GetCachedRectCall>(element, 75)(element, out var r) >= 0)
                rect = new Box(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return (name, enabled, offscreen, rect);
    }

    public static string? TryReadSafeArrayRuntimeId(nint safeArray)
    {
        if (safeArray == 0) return null;
        try
        {
            if (SafeArrayGetDim(safeArray) != 1) return null;
            if (SafeArrayGetLBound(safeArray, 1, out var lower) < 0 || SafeArrayGetUBound(safeArray, 1, out var upper) < 0) return null;
            var count = upper - lower + 1;
            if (count <= 0 || count > 64) return null;
            if (SafeArrayAccessData(safeArray, out var data) < 0 || data == 0) return null;
            try
            {
                var ids = new int[count];
                Marshal.Copy(data, ids, 0, count);
                return string.Join(".", ids);
            }
            finally { SafeArrayUnaccessData(safeArray); }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public void Dispose()
    {
        if (client == 0) return;
        Marshal.Release(client); client = 0;
        if (comInitialized) CoUninitialize();
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ElementFromHandleCall(nint self, nint hwnd, out nint element);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateCacheRequestCall(nint self, out nint request);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CacheAddPropertyCall(nint self, int propertyId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddRootCall(nint self, nint element, int scope, nint cache, nint sink);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RemoveRootCall(nint self, nint element, nint sink);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddPropertyCall(nint self, nint element, int scope, nint cache, nint sink, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 6)] int[] properties, int count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddFocusCall(nint self, nint cache, nint sink);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RemoveFocusCall(nint self, nint sink);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AddEventCall(nint self, int id, nint element, int scope, nint cache, nint sink);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RemoveEventCall(nint self, int id, nint element, nint sink);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetCachedPropertyCall(nint self, int propertyId, [MarshalAs(UnmanagedType.Struct)] out object? value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetCachedNameCall(nint self, out nint bstr);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetCachedBoolCall(nint self, out int value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetCachedRectCall(nint self, out NativeRect rect);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint model);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, out nint instance);
    [DllImport("oleaut32.dll")] private static extern uint SafeArrayGetDim(nint safeArray);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayGetLBound(nint safeArray, uint dim, out int bound);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayGetUBound(nint safeArray, uint dim, out int bound);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayAccessData(nint safeArray, out nint data);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayUnaccessData(nint safeArray);
}
