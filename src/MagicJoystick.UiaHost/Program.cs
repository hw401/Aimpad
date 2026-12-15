using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using MagicJoystick.Core;
using MagicJoystick.Scanning;

internal static class Program
{
    private const int MaxIndexedNodesPerWindow = 4000;
    private static readonly object outputLock = new();
    private static readonly BinaryWriter output = new(new BufferedStream(Console.OpenStandardOutput(), 16384));
    private static void Write(UiaMessage message)
    {
        lock (outputLock) HostFrames.Write(output, message);
    }

    [MTAThread]
    private static void Main(string[] args)
    {
        var parentIndex = Array.IndexOf(args, "--parent");
        if (parentIndex < 0 || parentIndex + 1 >= args.Length || !int.TryParse(args[parentIndex + 1], out var parentId)) return;
        // Even if UIA blocks the main thread forever, parent exit ends this host.
        _ = Task.Run(() =>
        {
            try { using var parent = Process.GetProcessById(parentId); parent.WaitForExit(); }
            catch (ArgumentException) { }
            Environment.Exit(0);
        });
        var fixture = Array.IndexOf(args, "--fixture") >= 0;
        NativeAutomationEvents? api = null;
        AutomationEventSink? focus = null;
        var sessions = new Dictionary<long, IScanSession>();
        var subscriptions = new Dictionary<long, ScanSubscriptions>();
        var nodeIndex = new Dictionary<long, Dictionary<string, AutomationElement>>();
        UiaRequest? activeRequest = null;
        void Progress(string phase) => Write(new("progress", activeRequest!.Id, Handle: activeRequest.Handle, Phase: phase));
        void NodeChanged(NodeProgress node) => Write(new("progress", activeRequest!.Id, Handle: activeRequest.Handle, Phase: node.Phase, Node: node, Cycle: activeRequest.Cycle));
        void IndexNode(long handle, string id, AutomationElement element)
        {
            if (!nodeIndex.TryGetValue(handle, out var map)) { map = new(StringComparer.Ordinal); nodeIndex[handle] = map; }
            if (map.Count < MaxIndexedNodesPerWindow || map.ContainsKey(id)) map[id] = element;
        }
        bool Watch(UiaRequest request)
        {
            if (fixture) return true;
            if (!subscriptions.TryGetValue(request.Handle, out var existing) || !existing.Registered)
            {
                Progress("RemoveEvents"); existing?.Dispose(); api ??= new();
                var handle = request.Handle;
                var taskbar = request.Scope == ScanScope.Taskbar;
                subscriptions[handle] = new(api, (nint)handle, change => Write(taskbar
                    ? new("event", Handle: handle, Reason: ScanRefreshReason.TaskbarLayout)
                    : new("event", Handle: handle, Reason: change.Reason, Change: change)), request.OwnerProcessId, Progress, taskbar);
            }
            return subscriptions[request.Handle].Registered;
        }
        while (Console.ReadLine() is { } line)
        {
            UiaRequest? request = null;
            try
            {
                request = JsonSerializer.Deserialize<UiaRequest>(line) ?? throw new InvalidOperationException("Invalid request");
                activeRequest = request;
                var response = new UiaMessage("reply", request.Id);
                switch (request.Operation)
                {
                    case "initialize":
                        if (!fixture && !request.ShellOnly)
                        {
                            Progress("CreateAutomationClient");
                            api = new();
                            focus = new(_ => Write(new("event", Reason: ScanRefreshReason.Focus)));
                            var focusPointer = Marshal.GetComInterfaceForObject<AutomationEventSink, IFocusEventSink>(focus);
                            try
                            {
                                Progress("AddFocusEvent"); api.AddFocus(focusPointer);
                            }
                            finally { Marshal.Release(focusPointer); }
                        }
                        response = response with { FocusSubscribed = !request.ShellOnly };
                        break;
                    case "focus":
                        Progress("FocusedElement");
                        if (fixture && request.TestBehavior == "slow-focus") Thread.Sleep(1800);
                        response = response with { Attention = fixture ? request.Handle : ScanRoots.FindFocusedAttentionWindow((nint)request.Foreground) };
                        break;
                    case "watch":
                        response = response with { EventsSubscribed = Watch(request) };
                        break;
                    case "begin":
                        var root = new ScanRoot((nint)request.Handle, (nint)request.HitWindow, request.Scope);
                        Progress("CreateScanSession");
                        if (fixture)
                        {
                            if (FixtureProvider.TryCreate(root, request.TestBehavior ?? "success", request.Recovery, NodeChanged,
                                request.SubtreeRuntimeId, request.SubtreeAncestors, out var fixtureSession))
                                sessions[request.Handle] = fixtureSession!;
                            else
                                response = response with { SubtreeResolved = false };
                        }
                        else if (!string.IsNullOrWhiteSpace(request.SubtreeRuntimeId))
                        {
                            if (nodeIndex.TryGetValue(request.Handle, out var map) && map.TryGetValue(request.SubtreeRuntimeId, out var subtreeElement))
                                sessions[request.Handle] = new ScanSession(root, request.VerifyOcclusion, recovery: request.Recovery, nodeProgress: NodeChanged,
                                    startElement: subtreeElement, baseAncestors: request.SubtreeAncestors,
                                    onNodeResolved: (id, element) => IndexNode(request.Handle, id, element));
                            else
                                response = response with { SubtreeResolved = false };
                        }
                        else
                        {
                            // Desktop and taskbar only receive full refreshes. They never resolve subtrees.
                            var indexSubtrees = !ScanPolicy.IsShellScope(root.Scope);
                            if (indexSubtrees) nodeIndex[request.Handle] = new(StringComparer.Ordinal);
                            else nodeIndex.Remove(request.Handle);
                            sessions[request.Handle] = new ScanSession(root, request.VerifyOcclusion, recovery: request.Recovery, nodeProgress: NodeChanged,
                                onNodeResolved: indexSubtrees ? (id, element) => IndexNode(request.Handle, id, element) : null);
                        }
                        break;
                    case "advance":
                        var session = sessions[request.Handle]; session.Advance(40);
                        var scan = WireScan.Capture(session, (nint)request.Foreground);
                        if (session.Complete) sessions.Remove(request.Handle);
                        response = response with { Scan = scan };
                        break;
                    case "remove":
                        Progress("RemoveEvents");
                        sessions.Remove(request.Handle);
                        nodeIndex.Remove(request.Handle);
                        if (subscriptions.Remove(request.Handle, out var removed)) removed.Dispose();
                        break;
                    default: throw new ArgumentException("Unknown operation");
                }
                Write(response);
            }
            catch (Exception ex) { Write(new("reply", request?.Id ?? 0, Error: ex.GetType().Name + ": " + ex.Message)); }
        }
        // Avoid unbounded provider unregistration on exit. The coordinator owns
        // host lifetime; COM and event references are reclaimed with the process.
        GC.KeepAlive(focus); GC.KeepAlive(api);
    }
}
