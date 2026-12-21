#nullable enable

using System;

namespace Gsp;

// The result of a call. The values 0 to 4 are the status codes of core/SPEC.md section 2.
internal enum GspStatus {
  Ok = 0,
  FunctionError = 1,
  UnknownFunction = 2,
  BadInput = 3,
  InternalError = 4,
  // The C# side cannot load the native library. The native library never returns this value.
  LibraryError = -1
}

// The error of a native call, of the library load, or of a bundle that is not valid.
internal sealed class GspException : Exception {
  public GspException(GspStatus status,
                      string message,
                      string function = "",
                      Exception? innerException = null)
      : base(message, innerException) {
    Status = status;
    Function = function ?? "";
  }

  public GspStatus Status { get; }

  // The name of the native function. It is empty if the error does not come from a native call.
  public string Function { get; }
}
