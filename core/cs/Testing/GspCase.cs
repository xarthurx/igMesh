#nullable enable
// GeoSharPlus core: the calls that a plugin test makes. A call can record a case file.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Xunit;
using static System.FormattableString;

namespace Gsp;

// A plugin test calls each native function through this class. If the environment variable
// GSP_RECORD_DIR is set, each call also writes a case file. The generic tests replay the case
// files on each platform.
internal static class GspCase {
  public const string RecordDirVariable = "GSP_RECORD_DIR";

  // The size limit of a case file: 256 KB.
  public const int MaxCaseFileBytes = 262144;

  // The hash of each case file that this process wrote. The key is the full path.
  private static readonly Dictionary<string, string> Recorded = new(StringComparer.Ordinal);

  // The record folder from GSP_RECORD_DIR. It is null if the variable is not set or is empty.
  public static string? RecordDir {
    get {
      string? value = Environment.GetEnvironmentVariable(RecordDirVariable);
      if (string.IsNullOrEmpty(value)) {
        return null;
      }
      // The test process does not run in the folder of the shell, so a relative path
      // would put the case files in an unexpected folder.
      if (!Path.IsPathFullyQualified(value)) {
        throw new InvalidOperationException(
            $"{RecordDirVariable} is {CaseText.Quote(value)}, which is a relative path. " +
            $"Use an absolute path, for example {RecordDirVariable}=\"$PWD/tests/cases\".");
      }
      return value;
    }
  }

  // Calls the function and returns its output. In record mode, the call also writes the case
  // file "<GSP_RECORD_DIR>/<function>/<caseName>.gspb". The default tolerances are rtol 1e-9
  // and atol 1e-12. `loose` names outputs whose values and row counts can differ across platforms.
  // Set `stable` to false only when the case tests an exact degeneracy on purpose.
  public static Bundle Call(string function, string caseName, Bundle input,
                            double? rtol = null, double? atol = null,
                            IReadOnlyList<string>? loose = null, bool stable = true) =>
      Call(RecordDir, function, caseName, input, rtol, atol, loose, stable);

  // Calls the function and expects an error whose message contains messagePart. If status is
  // set, the call must also return that status. In record mode, the call records messagePart.
  public static GspException CallExpectError(string function, string caseName, Bundle input,
                                             string messagePart, GspStatus? status = null) =>
      CallExpectError(RecordDir, function, caseName, input, messagePart, status);

  // The same as Call, but the record folder is a parameter. A null or empty recordDir means
  // that the call does not record.
  internal static Bundle Call(string? recordDir, string function, string caseName, Bundle input,
                              double? rtol = null, double? atol = null,
                              IReadOnlyList<string>? loose = null, bool stable = true) {
    CheckArguments(function, caseName, input);
    CaseFile.CheckTolerance(rtol, nameof(rtol));
    CaseFile.CheckTolerance(atol, nameof(atol));
    Bundle output = Native.Call(function, input);
    if (!string.IsNullOrEmpty(recordDir)) {
      Record(recordDir, function, caseName,
             CaseFile.ForSuccess(function, input, output, rtol, atol, loose, stable));
    }
    return output;
  }

  // The same as CallExpectError, but the record folder is a parameter.
  internal static GspException CallExpectError(string? recordDir, string function, string caseName,
                                               Bundle input, string messagePart,
                                               GspStatus? status = null) {
    CheckArguments(function, caseName, input);
    ArgumentNullException.ThrowIfNull(messagePart);
    if (messagePart.Length == 0) {
      throw new ArgumentException(
          "messagePart is empty. Give a part of the error message that the test expects.",
          nameof(messagePart));
    }

    GspException? error = null;
    try {
      Native.Call(function, input);
    } catch (GspException e) when (e.Status != GspStatus.LibraryError) {
      // A LibraryError is not an error of the function. It passes through.
      error = e;
    }

    if (error is null) {
      Assert.Fail($"{function} returned a result, but the test expects an error whose " +
                  $"message contains {CaseText.Quote(messagePart)}.");
    }
    if (status is not null && error.Status != status.Value) {
      Assert.Fail($"{function} failed with the wrong status.\n" +
                  $"Expected status: {CaseText.Status((int)status.Value)}\n" +
                  $"Actual status:   {CaseText.Status((int)error.Status)}\n" +
                  $"Message: {CaseText.Quote(error.Message)}");
    }
    if (error.Status == GspStatus.UnknownFunction) {
      Assert.Fail($"The function {CaseText.Quote(function)} is not registered in the native " +
                  $"library, so the call cannot give the expected error. {error.Message}");
    }
    if (!error.Message.Contains(messagePart, StringComparison.Ordinal)) {
      Assert.Fail($"{function} failed, but its message does not contain the expected text.\n" +
                  $"Expected text: {CaseText.Quote(messagePart)}\n" +
                  $"Message:       {CaseText.Quote(error.Message)}");
    }

    if (!string.IsNullOrEmpty(recordDir)) {
      Record(recordDir, function, caseName, CaseFile.ForError(function, input, messagePart));
    }
    return error;
  }

  // Returns true if the name matches [a-z0-9_]+.
  public static bool IsCaseName(string? name) {
    if (string.IsNullOrEmpty(name)) {
      return false;
    }
    foreach (char c in name) {
      if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')) {
        return false;
      }
    }
    return true;
  }

  // Returns the path of a case file: "<casesDir>/<function>/<caseName>.gspb".
  public static string CasePath(string casesDir, string function, string caseName) =>
      Path.Combine(casesDir, function, caseName + CaseFile.Extension);

  private static void CheckArguments(string function, string caseName, Bundle input) {
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(caseName);
    ArgumentNullException.ThrowIfNull(input);
    if (!CaseFile.IsFunctionName(function)) {
      throw new ArgumentException(
          $"The function name {CaseText.Quote(function)} is not valid. A function name " +
          "matches [a-z0-9_]+(\\.[a-z0-9_]+)+, for example \"example.mesh_centroid\".",
          nameof(function));
    }
    if (!IsCaseName(caseName)) {
      throw new ArgumentException(
          $"The case name {CaseText.Quote(caseName)} is not valid. A case name matches " +
          "[a-z0-9_]+, for example \"unit_cube\". It is the file name of the case file.",
          nameof(caseName));
    }
  }

  private static void Record(string recordDir, string function, string caseName, CaseFile caseFile) {
    string path = Path.GetFullPath(CasePath(recordDir, function, caseName));
    byte[] bytes = caseFile.ToBytes();
    if (bytes.Length > MaxCaseFileBytes) {
      throw new InvalidOperationException(
          Invariant($"The case file {path} would have {bytes.Length} bytes, but the limit is ") +
          Invariant($"{MaxCaseFileBytes} bytes (256 KB). Use a smaller input: case files are ") +
          "stored in the repository.");
    }

    string hash = Convert.ToHexString(SHA256.HashData(bytes));
    lock (Recorded) {
      if (Recorded.TryGetValue(path, out string? earlier) && earlier != hash) {
        throw new InvalidOperationException(
            $"Two calls recorded different data for the case file {path}. Each call needs " +
            $"its own case name: {CaseText.Quote(caseName)} is used two times for {function}.");
      }
      Recorded[path] = hash;
    }
    CaseFile.WriteBytes(path, bytes);
  }
}
