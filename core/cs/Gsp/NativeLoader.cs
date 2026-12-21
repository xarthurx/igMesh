#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using static System.FormattableString;

namespace Gsp;

// Finds and loads the native library of one assembly, one time, and calls its functions.
// core/SPEC.md section 2 is the contract for the three exported functions.
//
// Plugin code uses the class Native, which owns one loader for its assembly. A test can
// make more loaders with other names and folders.
internal sealed unsafe class NativeLoader {
  // The ABI version that this core needs. gsp_abi_version must return it.
  private const int AbiVersion = 2;
  private const string NativeNameKey = "GspNativeName";

  private readonly string? _nativeName;
  private readonly string _ownerName;
  private readonly string _assemblyLocation;

  // The lock guards _directory and the load. The load sets _library or _failure, one time.
  // After that the two fields do not change, so a call needs no lock.
  private readonly object _gate = new object();
  private string? _directory;
  private volatile Library? _library;
  private volatile string? _failure;

  // Makes the loader of an assembly that imports core/cs/Gsp.targets. The targets file
  // writes the name of the native library into the assembly as the metadata "GspNativeName".
  internal NativeLoader(Assembly assembly)
      : this(NativeNameOf(assembly), assembly.GetName().Name ?? "", LocationOf(assembly)) {
  }

  // Makes a loader from its three values. `nativeName` is the library name without "lib"
  // and without an extension. `ownerName` is the assembly name for the messages.
  // `assemblyLocation` is the path of the assembly file, or an empty string.
  internal NativeLoader(string? nativeName, string ownerName, string assemblyLocation) {
    _nativeName = nativeName;
    _ownerName = ownerName ?? "";
    _assemblyLocation = assemblyLocation ?? "";
  }

  // The full path of the loaded file. The first use loads the library.
  internal string LibraryPath => GetLibrary().FilePath;

  // Sets a folder that the search examines first. Call it before the first native call:
  // after a load attempt, the result does not change.
  internal void SetDirectory(string directory) {
    if (directory == null) {
      throw new ArgumentNullException(nameof(directory));
    }
    string fullPath = Path.GetFullPath(directory);
    lock (_gate) {
      if (_library != null || _failure != null) {
        throw new InvalidOperationException(
            $"The assembly \"{_ownerName}\" already tried to load its native library. Set the directory before the first native call.");
      }
      _directory = fullPath;
    }
  }

  // Calls a native function and returns its status and a copy of its output: the output
  // bundle for status 0, and a UTF-8 message for the status values 1 to 4. The output is
  // empty if the native library gives no output. This method does not throw for a status.
  internal int CallRaw(string function, ReadOnlySpan<byte> input, out byte[] output) {
    byte[] name = EncodeFunctionName(function);
    Library library = GetLibrary();
    int status = Invoke(library, name, input, out byte* buffer, out ulong length);
    try {
      output = buffer == null ? Array.Empty<byte>() : View(function, buffer, length).ToArray();
      return status;
    } finally {
      // The native library owns the buffer. Each buffer goes back to it exactly one time.
      if (buffer != null) {
        library.Free(buffer);
      }
    }
  }

  // Calls a native function and returns its output bundle. Throws GspException if the
  // status is not 0. A null input sends no input bundle.
  internal Bundle Call(string function, Bundle? input) {
    byte[] name = EncodeFunctionName(function);
    Library library = GetLibrary();
    // An empty span becomes a NULL pointer with the length 0, which means "no input bundle".
    ReadOnlySpan<byte> bytes = input == null ? default : input.ToBytes();
    int status = Invoke(library, name, bytes, out byte* buffer, out ulong length);
    try {
      return Interpret(function, status, buffer, length);
    } finally {
      // The native library owns the buffer. Each buffer goes back to it exactly one time.
      if (buffer != null) {
        library.Free(buffer);
      }
    }
  }

  // Returns the file name of the native library on a supported platform. Returns null and
  // the reason in `error` on each other platform.
  internal static string? FileName(string nativeName,
                                   bool isWindows,
                                   bool isMacOS,
                                   Architecture architecture,
                                   out string error) {
    if (nativeName == null) {
      throw new ArgumentNullException(nameof(nativeName));
    }
    error = "";
    if (isWindows && architecture == Architecture.X64) {
      return nativeName + ".dll";
    }
    if (isMacOS && architecture == Architecture.Arm64) {
      return "lib" + nativeName + ".dylib";
    }
    error = "GeoSharPlus supports Windows x64 and macOS arm64. This process runs on " +
            $"{RuntimeInformation.OSDescription} with the architecture {architecture}.";
    if (isMacOS && architecture == Architecture.X64) {
      error += " On a Mac with Apple silicon, run Rhino as an Apple Silicon application and" +
               " not with Rosetta. A Mac with an Intel processor is not supported.";
    }
    return null;
  }

  private static string? NativeNameOf(Assembly assembly) {
    if (assembly == null) {
      throw new ArgumentNullException(nameof(assembly));
    }
    foreach (AssemblyMetadataAttribute attribute in
             assembly.GetCustomAttributes<AssemblyMetadataAttribute>()) {
      if (attribute.Key == NativeNameKey) {
        return attribute.Value;
      }
    }
    return null;
  }

  // In a single-file application the location is empty. The search then uses only
  // AppContext.BaseDirectory, and the analyzer warning IL3000 does not apply.
  private static string LocationOf(Assembly assembly) {
#pragma warning disable IL3000
    return assembly.Location;
#pragma warning restore IL3000
  }

  // Returns the library. The first call loads it. A load that fails stays failed: each
  // later call throws a new exception with the same message and does not try again.
  private Library GetLibrary() {
    if (_library == null && _failure == null) {
      lock (_gate) {
        if (_library == null && _failure == null) {
          Library? library;
          string failure;
          try {
            library = Load(out failure);
          } catch (Exception error) {
            library = null;
            failure = $"The load of the native library of the assembly \"{_ownerName}\" failed with {error.GetType().Name}: {error.Message}";
          }
          if (library != null) {
            _library = library;
          } else {
            _failure = failure;
          }
        }
      }
    }
    return _library ?? throw new GspException(GspStatus.LibraryError, _failure ?? "");
  }

  // Finds and loads the library. Returns null and the reason if that is not possible.
  private Library? Load(out string failure) {
    string? nativeName = _nativeName;
    if (string.IsNullOrEmpty(nativeName)) {
      failure = $"The assembly \"{_ownerName}\" has no {NativeNameKey} metadata, so the C# core does not know the name of the native library. Import core/cs/Gsp.targets in the project file and set {NativeNameKey} in Directory.Build.props.";
      return null;
    }
    string? fileName = FileName(nativeName,
                                RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
                                RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
                                RuntimeInformation.ProcessArchitecture,
                                out failure);
    if (fileName == null) {
      return null;
    }

    // The first file that loads is the library. The message lists each path that fails.
    StringBuilder tried = new StringBuilder();
    foreach (string directory in SearchDirectories()) {
      string path = Path.Combine(directory, fileName);
      if (!File.Exists(path)) {
        tried.Append("\n  ").Append(path).Append(": the file does not exist");
        continue;
      }
      IntPtr handle;
      try {
        handle = NativeLibrary.Load(path);
      } catch (Exception error) {
        // The message of the system loader can have more than one line.
        tried.Append("\n  ").Append(path).Append(": ").Append(error.Message.ReplaceLineEndings(" "));
        continue;
      }
      return Bind(handle, path, out failure);
    }
    failure = $"The native library \"{fileName}\" of the assembly \"{_ownerName}\" did not load. Paths tried:{tried}\n" +
              "Build the native library (cd native && cmake --preset macos && cmake --build --preset macos; on Windows, use the preset \"windows\"), then build the .NET project again. The build copies the library next to the assembly.";
    return null;
  }

  // The folders of the search, in sequence: the directory from SetDirectory, the folder of
  // the assembly, the base folder of the application. A folder occurs only one time.
  private List<string> SearchDirectories() {
    List<string> directories = new List<string>();
    AddDirectory(directories, _directory);
    if (_assemblyLocation.Length > 0) {
      AddDirectory(directories, Path.GetDirectoryName(Path.GetFullPath(_assemblyLocation)));
    }
    AddDirectory(directories, AppContext.BaseDirectory);
    return directories;
  }

  private static void AddDirectory(List<string> directories, string? directory) {
    if (string.IsNullOrEmpty(directory)) {
      return;
    }
    string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    StringComparison comparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
    foreach (string known in directories) {
      if (string.Equals(known, fullPath, comparison)) {
        return;
      }
    }
    directories.Add(fullPath);
  }

  // Gets the three exports and checks the ABI version. Releases the handle and returns
  // null if the file is not a correct library.
  private Library? Bind(IntPtr handle, string path, out string failure) {
    string[] names = { "gsp_abi_version", "gsp_call", "gsp_free" };
    IntPtr[] exports = new IntPtr[names.Length];
    for (int i = 0; i < names.Length; i++) {
      if (!NativeLibrary.TryGetExport(handle, names[i], out exports[i])) {
        NativeLibrary.Free(handle);
        failure = $"The file \"{path}\" does not export \"{names[i]}\". It is not a GeoSharPlus v2 native library.";
        return null;
      }
    }
    var abiVersion = (delegate* unmanaged[Cdecl]<int>)exports[0];
    var call = (delegate* unmanaged[Cdecl]<byte*, byte*, ulong, byte**, ulong*, int>)exports[1];
    var free = (delegate* unmanaged[Cdecl]<byte*, void>)exports[2];
    int abi = abiVersion();
    if (abi != AbiVersion) {
      NativeLibrary.Free(handle);
      failure = Invariant($"The native library \"{path}\" has the ABI version {abi}, but the C# core of the assembly \"{_ownerName}\" needs the ABI version {AbiVersion}. Build the native library and the .NET project from the same version of core/.");
      return null;
    }
    failure = "";
    return new Library(path, call, free);
  }

  // Returns the function name as UTF-8 bytes with a NUL terminator.
  private static byte[] EncodeFunctionName(string function) {
    if (function == null) {
      throw new ArgumentNullException(nameof(function));
    }
    if (function.Contains('\0')) {
      throw new ArgumentException(
          "The function name contains the char U+0000, which ends a name in the C ABI.",
          nameof(function));
    }
    // A new array contains only zeros, so the last byte is the terminator.
    byte[] bytes = new byte[Encoding.UTF8.GetByteCount(function) + 1];
    Encoding.UTF8.GetBytes(function, 0, function.Length, bytes, 0);
    return bytes;
  }

  // Calls gsp_call. The caller must give a buffer that is not NULL to gsp_free.
  private static int Invoke(Library library,
                            byte[] name,
                            ReadOnlySpan<byte> input,
                            out byte* buffer,
                            out ulong length) {
    byte* outBuffer = null;
    ulong outLength = 0;
    int status;
    // "fixed" gives a NULL pointer for an empty span.
    fixed (byte* namePointer = name)
    fixed (byte* inputPointer = input) {
      status = library.Call(namePointer, inputPointer, (ulong)input.Length, &outBuffer, &outLength);
    }
    buffer = outBuffer;
    length = outLength;
    return status;
  }

  // Returns the native output as a span. Throws if the output is too long for a span or
  // for a .NET array.
  private static ReadOnlySpan<byte> View(string function, byte* buffer, ulong length) {
    if (length > (ulong)Array.MaxLength) {
      throw new GspException(
          GspStatus.InternalError,
          Invariant($"{function}: the native library returned {length} bytes, but the C# side reads at most 2 GB ({Array.MaxLength} bytes)"),
          function);
    }
    return new ReadOnlySpan<byte>(buffer, (int)length);
  }

  // Converts the result of gsp_call to a bundle or to an exception.
  private static Bundle Interpret(string function, int status, byte* buffer, ulong length) {
    ReadOnlySpan<byte> output = buffer == null ? default : View(function, buffer, length);
    if (status == 0) {
      if (buffer == null) {
        throw new GspException(
            GspStatus.InternalError,
            $"{function}: the native library returned status 0 and no output bundle",
            function);
      }
      try {
        // Parse copies the arrays out of the native buffer. The caller then releases it.
        return Bundle.Parse(output);
      } catch (GspException error) {
        throw new GspException(
            GspStatus.InternalError,
            $"{function}: the native library returned an output that is not a valid bundle: {error.Message}",
            function,
            error);
      }
    }
    if (status >= 1 && status <= 4) {
      // The native message already starts with the function name for the status values 1, 3 and 4.
      string message = buffer == null
          ? Invariant($"{function}: the native library returned status {status} and no message. It possibly has no memory left.")
          : Encoding.UTF8.GetString(output);
      throw new GspException((GspStatus)status, message, function);
    }
    throw new GspException(
        GspStatus.InternalError,
        Invariant($"{function}: the native library returned the unknown status {status}"),
        function);
  }

  // The loaded library. An instance does not change, so threads share it without a lock.
  private sealed class Library {
    internal readonly string FilePath;
    internal readonly delegate* unmanaged[Cdecl]<byte*, byte*, ulong, byte**, ulong*, int> Call;
    internal readonly delegate* unmanaged[Cdecl]<byte*, void> Free;

    internal Library(string filePath,
                     delegate* unmanaged[Cdecl]<byte*, byte*, ulong, byte**, ulong*, int> call,
                     delegate* unmanaged[Cdecl]<byte*, void> free) {
      FilePath = filePath;
      Call = call;
      Free = free;
    }
  }
}
