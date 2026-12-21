#nullable enable

using System;
using System.Collections.Generic;

namespace Gsp;

// The door to the native library of this assembly. Plugin code calls a native function by
// name with Native.Call. The first use loads the library.
internal static class Native {
  // Each plugin compiles its own copy of the C# core. The loader thus belongs to the
  // assembly of the plugin and loads the native library of that plugin.
  private static readonly NativeLoader Loader = new NativeLoader(typeof(Native).Assembly);

  // Calls a native function and returns its output bundle. A null input sends no input
  // bundle. Throws GspException if the status is not 0 or if the library does not load.
  // It is safe to call from many threads.
  public static Bundle Call(string function, Bundle? input = null) {
    Bundle output = Loader.Call(function, input);
    CallWarningContext.Report(output.Warnings);
    return output;
  }

  // Calls a native function with raw bytes and returns the native status. `output` gets a
  // copy of the native output: the output bundle for status 0, and a UTF-8 message for
  // the status values 1 to 4. This method does not throw for a status.
  public static int CallRaw(string function, ReadOnlySpan<byte> input, out byte[] output) {
    return Loader.CallRaw(function, input, out output);
  }

  // The full path of the loaded file. The first use loads the library.
  public static string LibraryPath => Loader.LibraryPath;

  // Sets a folder that the search for the library examines first. Call it before the
  // first native call.
  public static void SetLibraryDirectory(string directory) {
    Loader.SetDirectory(directory);
  }

  // The names of all native functions, sorted. The built-in functions are included.
  public static IReadOnlyList<string> Functions() {
    string names = Call("gsp.list").GetString("names");
    return names.Length == 0 ? Array.Empty<string>() : names.Split('\n');
  }

  // The version of the core that built the native library, for example "2.0.0".
  public static string CoreVersion() {
    return Call("gsp.info").GetString("core_version");
  }
}
