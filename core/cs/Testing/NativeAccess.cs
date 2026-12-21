#nullable enable
// GeoSharPlus core: the seam between the generic checks and the native library.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using static System.FormattableString;

namespace Gsp;

// The generic checks make each native call through this class. A test of the checks can give
// its own functions in place of the native library.
internal sealed class NativeAccess {
  private readonly Func<string, byte[], (int Status, byte[] Output)> _callRaw;
  private readonly Func<IReadOnlyList<string>> _functions;
  private readonly Action _clearCaches;

  // callRaw gets the function name and the bytes of the input bundle. It returns the status
  // and the output: the bytes of a bundle for the status 0, the bytes of a UTF-8 message for
  // each other status. functions returns all registered function names. clearCaches removes
  // each value that an earlier call left for a later call. A null clearCaches does nothing:
  // it is correct for functions that keep no value.
  public NativeAccess(Func<string, byte[], (int Status, byte[] Output)> callRaw,
                      Func<IReadOnlyList<string>> functions,
                      Action? clearCaches = null) {
    ArgumentNullException.ThrowIfNull(callRaw);
    ArgumentNullException.ThrowIfNull(functions);
    _callRaw = callRaw;
    _functions = functions;
    _clearCaches = clearCaches ?? (static () => { });
  }

  // The native library of the plugin: Native.CallRaw, Native.Functions and the built-in
  // function "gsp.clear_caches".
  public static NativeAccess Real { get; } = new(
      static (function, input) => {
        int status = Native.CallRaw(function, input, out byte[] output);
        return (status, output);
      },
      static () => Native.Functions(),
      static () => Native.Call("gsp.clear_caches"));

  // Removes each value from each gsp::Cache of the native library. The next call of each
  // function then computes its result only from its input.
  public void ClearCaches() => _clearCaches();

  public (int Status, byte[] Output) CallRaw(string function, byte[] input) =>
      _callRaw(function, input);

  public IReadOnlyList<string> Functions() => _functions();

  // Makes one call and decodes the output. An exception from the call becomes a fault of the
  // result. Only a GspException with the status LibraryError passes through: no call can
  // work without the native library.
  public NativeResult Call(string function, byte[] input) {
    int status;
    byte[] output;
    try {
      (status, output) = _callRaw(function, input);
    } catch (GspException e) when (e.Status == GspStatus.LibraryError) {
      throw;
    } catch (Exception e) when (!IsFatalException(e)) {
      return NativeResult.Broken(
          NativeResult.NoStatus, $"the call threw {e.GetType().Name}: {e.Message}");
    }
    output ??= Array.Empty<byte>();

    if (status == 0) {
      try {
        return NativeResult.Ok(Bundle.Parse(output));
      } catch (GspException e) when (e.Status == GspStatus.BadInput) {
        return NativeResult.Broken(
            status, "the call returned the status 0, but its output is not a valid bundle: " +
                    e.Message);
      }
    }
    if (status is < 0 or > 4) {
      return NativeResult.Broken(
          status, Invariant($"the call returned the status {status}, which is not a status ") +
                  "from 0 to 4");
    }
    return NativeResult.Failed(status, Encoding.UTF8.GetString(output));
  }

  // These exceptions can mean that native code or the process has failed. Do not turn them
  // into an ordinary test result; the call trace must keep its unmatched start record.
  internal static bool IsFatalException(Exception error) =>
      error is AccessViolationException or OutOfMemoryException or StackOverflowException or
          ThreadAbortException;
}

// The result of one call through NativeAccess. Exactly one of these is true:
// - Output is not null: the call returned the status 0 and a valid bundle.
// - Status is from 1 to 4: the call returned an error. Message is the error message.
// - Fault is not null: the call broke the contract of gsp_call. Fault says how.
internal readonly struct NativeResult {
  // The value of Status if the call threw an exception.
  public const int NoStatus = int.MinValue;

  private NativeResult(int status, Bundle? output, string? message, string? fault) {
    Status = status;
    Output = output;
    Message = message;
    Fault = fault;
  }

  public int Status { get; }

  public Bundle? Output { get; }

  public string? Message { get; }

  public string? Fault { get; }

  public static NativeResult Ok(Bundle output) => new(0, output, null, null);

  public static NativeResult Failed(int status, string message) => new(status, null, message, null);

  public static NativeResult Broken(int status, string fault) => new(status, null, null, fault);

  // Returns one sentence part that says how the call ended, for a failure line.
  public string Describe() {
    if (Fault is not null) {
      return Fault;
    }
    if (Output is not null) {
      return "the call returned a result";
    }
    return $"the call failed with the status {CaseText.Status(Status)} and the message " +
           CaseText.Quote(Message ?? "");
  }
}
