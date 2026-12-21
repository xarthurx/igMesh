#nullable enable
// GeoSharPlus core: JSONL records for native calls in a generic check.
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Gsp;

// Each start record names one native call. If native code stops the process, it has no end
// record. A reader can then list each call that was active at the stop.
internal sealed class CallTrace : IDisposable {
  private readonly FileStream _stream;
  private readonly object _gate = new object();
  private readonly string _checkName;

  // Creates a new trace file for one check. Other processes can read it while it is open.
  public CallTrace(string path, string checkName) {
    ArgumentNullException.ThrowIfNull(path);
    ArgumentNullException.ThrowIfNull(checkName);
    string fullPath = Path.GetFullPath(path);
    if (Path.GetDirectoryName(fullPath) is { Length: > 0 } folder) {
      Directory.CreateDirectory(folder);
    }
    _stream = new FileStream(fullPath, FileMode.Create, FileAccess.Write,
                             FileShare.ReadWrite | FileShare.Delete);
    _checkName = checkName;
  }

  // Writes a start record and returns a scope. Call Complete only after the native call
  // returns. Dispose does not write an end record, so an exception leaves the call visible.
  public CallScope Start(string function, string caseFile, string pass, int thread = 0) {
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(caseFile);
    ArgumentNullException.ThrowIfNull(pass);
    string id = Guid.NewGuid().ToString("N");
    Write(new { @event = "start", id, test = _checkName, function,
                @case = caseFile, @pass = pass, thread });
    return new CallScope(this, id);
  }

  public void Dispose() => _stream.Dispose();

  private void End(string id) => Write(new { @event = "end", id });

  private void Write(object record) {
    byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record) + "\n");
    lock (_gate) {
      _stream.Write(bytes, 0, bytes.Length);
      _stream.Flush();
    }
  }

  // A scope marks one native call as complete only when Complete is called.
  internal sealed class CallScope : IDisposable {
    private readonly CallTrace _owner;
    private readonly string _id;
    private int _completed;

    internal CallScope(CallTrace owner, string id) {
      _owner = owner;
      _id = id;
    }

    public void Complete() {
      if (Interlocked.Exchange(ref _completed, 1) == 0) {
        _owner.End(_id);
      }
    }

    public void Dispose() { }
  }
}
