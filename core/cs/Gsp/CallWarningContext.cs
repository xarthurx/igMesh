#nullable enable
// GeoSharPlus core: routes the warnings of native calls to the component call that made them.
using System;
using System.Collections.Generic;
using System.Threading;

namespace Gsp;

// GspComponent opens a scope for each Solve call. Native.Call reports each returned warning
// to the scope of its caller. The scope flows to the tasks that Solve starts (AsyncLocal), so
// a Solve call can call native functions from many threads. Close returns the warnings in
// the sequence in which they arrived. The component then shows them on its own thread,
// because Grasshopper components are not safe for concurrent changes. A report after Close
// is dropped: the component call has ended.
internal static class CallWarningContext {
  private static readonly AsyncLocal<Scope?> Current = new AsyncLocal<Scope?>();

  // Opens a scope on this thread. Call Close on the same thread.
  public static Scope Open() {
    var scope = new Scope(Current.Value);
    Current.Value = scope;
    return scope;
  }

  // Adds warnings to the scope of the caller. Without a scope, this method does nothing.
  public static void Report(IReadOnlyList<string> warnings) {
    ArgumentNullException.ThrowIfNull(warnings);
    if (warnings.Count == 0) {
      return;
    }
    Current.Value?.Add(warnings);
  }

  internal sealed class Scope {
    private readonly Scope? _earlier;
    private readonly object _gate = new object();
    private List<string>? _warnings = new List<string>();

    internal Scope(Scope? earlier) {
      _earlier = earlier;
    }

    internal void Add(IReadOnlyList<string> warnings) {
      lock (_gate) {
        _warnings?.AddRange(warnings);
      }
    }

    // Ends the scope, restores the scope that was open before it, and returns the warnings.
    // A second call returns no warnings.
    public IReadOnlyList<string> Close() {
      if (ReferenceEquals(Current.Value, this)) {
        Current.Value = _earlier;
      }
      lock (_gate) {
        IReadOnlyList<string> result = (IReadOnlyList<string>?)_warnings ?? Array.Empty<string>();
        _warnings = null;
        return result;
      }
    }
  }
}
