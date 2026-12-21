#nullable enable
// GeoSharPlus core: a background thread that makes native calls with a time limit.
using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Gsp;

// One background thread that makes the calls of a check. The check waits for each call with a
// time limit. If a call does not return, the thread is lost in native code. A background
// thread does not keep the process alive.
internal sealed class CallWorker : IDisposable {
  private readonly NativeAccess _native;
  private readonly BlockingCollection<Job> _jobs = new();
  private readonly Thread _thread;

  public CallWorker(NativeAccess native) {
    ArgumentNullException.ThrowIfNull(native);
    _native = native;
    _thread = new Thread(Run) { IsBackground = true, Name = "gsp-call-worker" };
    _thread.Start();
  }

  // Makes one call on the worker thread. Returns false if the call does not return in time.
  // Do not use the worker after that. An exception from the call is thrown again here.
  public bool TryCall(string function, byte[] input, TimeSpan timeout, out NativeResult result) {
    var job = new Job(function, input);
    _jobs.Add(job);
    if (!job.Done.Wait(timeout)) {
      result = default;
      return false;
    }
    job.Error?.Throw();
    result = job.Result;
    return true;
  }

  // Stops the worker thread after its current call.
  public void Dispose() {
    _jobs.CompleteAdding();
    // A thread that is lost in native code still uses the collection. Then the collection
    // stays as it is.
    if (_thread.Join(TimeSpan.FromSeconds(1))) {
      _jobs.Dispose();
    }
  }

  private void Run() {
    foreach (Job job in _jobs.GetConsumingEnumerable()) {
      try {
        job.Result = _native.Call(job.Function, job.Input);
      } catch (Exception e) {
        // An exception that leaves a thread stops the process. The check thread gets it.
        job.Error = ExceptionDispatchInfo.Capture(e);
      }
      job.Done.Set();
    }
  }

  private sealed class Job {
    public Job(string function, byte[] input) {
      Function = function;
      Input = input;
    }

    public string Function { get; }

    public byte[] Input { get; }

    public ManualResetEventSlim Done { get; } = new(false);

    public NativeResult Result { get; set; }

    public ExceptionDispatchInfo? Error { get; set; }
  }
}
