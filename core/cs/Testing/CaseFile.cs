#nullable enable
// GeoSharPlus core: the case file. core/SPEC.md section 5 is the contract for this file.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using static System.FormattableString;

namespace Gsp;

// A case file records one call: the function name, the input bundle, and the expected output
// bundle or the expected error text.
internal sealed class CaseFile {
  public const double DefaultRtol = 1e-9;
  public const double DefaultAtol = 1e-12;
  public const string Extension = ".gspb";

  private const string FunctionEntry = "__fn";
  private const string ErrorEntry = "__error";
  private const string RtolEntry = "__rtol";
  private const string AtolEntry = "__atol";
  private const string LooseEntry = "__loose";
  private const string UnstableEntry = "__unstable";
  private const string InputPrefix = "in/";
  private const string OutputPrefix = "out/";
  private const int MaxNameBytes = 255;
  private const string FunctionNameRule = "A function name matches [a-z0-9_]+(\\.[a-z0-9_]+)+";

  // This decoder throws for bytes that are not UTF-8.
  private static readonly UTF8Encoding StrictUtf8 = new(false, true);

  private CaseFile(string function, Bundle input, Bundle? output, string? error,
                   double? rtol, double? atol, string[]? loose, bool stable) {
    Function = function;
    Input = input;
    Output = output;
    Error = error;
    Rtol = rtol ?? DefaultRtol;
    Atol = atol ?? DefaultAtol;
    HasExplicitRtol = rtol.HasValue;
    HasExplicitAtol = atol.HasValue;
    Loose = loose is null ? null : Array.AsReadOnly(loose);
    IsStable = stable;
  }

  public string Function { get; }

  public Bundle Input { get; }

  // The expected output. It is null for an error case.
  public Bundle? Output { get; }

  // The text that the error message must contain. It is null for a success case.
  public string? Error { get; }

  // The tolerances of the comparison. They are the defaults if the case does not give them.
  public double Rtol { get; }

  public double Atol { get; }

  // True if the case gives the tolerance. Only then ToBundle writes it.
  public bool HasExplicitRtol { get; }

  public bool HasExplicitAtol { get; }

  public IReadOnlyList<string>? Loose { get; }

  // False when this successful case opts out of the small-input-change check.
  public bool IsStable { get; }

  public bool IsErrorCase => Error is not null;

  // Creates a case that expects an output bundle. A null tolerance means the default.
  public static CaseFile ForSuccess(string function, Bundle input, Bundle output,
                                    double? rtol = null, double? atol = null,
                                    IReadOnlyList<string>? loose = null,
                                    bool stable = true) {
    CheckFunctionAndInput(function, input);
    ArgumentNullException.ThrowIfNull(output);
    CheckNames(output, OutputPrefix, nameof(output));
    CheckTolerance(rtol, nameof(rtol));
    CheckTolerance(atol, nameof(atol));
    string[]? copiedLoose = loose is null ? null : CopyLoose(loose);
    if (LooseProblem(output, copiedLoose) is { } problem) {
      throw new ArgumentException(problem, nameof(loose));
    }
    return new CaseFile(function, input, output, null, rtol, atol, copiedLoose, stable);
  }

  // Creates a case that expects an error. The error message must contain the text `error`.
  public static CaseFile ForError(string function, Bundle input, string error) {
    CheckFunctionAndInput(function, input);
    ArgumentNullException.ThrowIfNull(error);
    if (error.Length == 0) {
      throw new ArgumentException(
          "The error text is empty. Give a part of the error message that the case expects.",
          nameof(error));
    }
    return new CaseFile(function, input, null, error, null, null, null, true);
  }

  // Returns true if the name matches [a-z0-9_]+(\.[a-z0-9_]+)+ (SPEC section 2).
  public static bool IsFunctionName(string? name) {
    if (name is null) {
      return false;
    }
    int dots = 0;
    int length = 0;  // the length of the current part
    foreach (char c in name) {
      if (c == '.') {
        if (length == 0) {
          return false;
        }
        dots++;
        length = 0;
      } else if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_') {
        length++;
      } else {
        return false;
      }
    }
    return length > 0 && dots > 0;
  }

  // Returns the case as one bundle. The entry order is fixed, so the same case gives the
  // same bytes each time.
  public Bundle ToBundle() {
    var bundle = new Bundle();
    bundle.Add(FunctionEntry, Function);
    foreach (BundleEntry entry in Input.Entries) {
      bundle.AddEntry(InputPrefix + entry.Name, entry.DType, entry.Data, entry.Rows, entry.Cols);
    }
    if (Error is not null) {
      bundle.Add(ErrorEntry, Error);
    } else if (Output is not null) {
      foreach (BundleEntry entry in Output.Entries) {
        bundle.AddEntry(OutputPrefix + entry.Name, entry.DType, entry.Data, entry.Rows, entry.Cols);
      }
      bundle.SetWarnings(Output.Warnings);
    }
    if (HasExplicitRtol) {
      bundle.Add(RtolEntry, Rtol);
    }
    if (HasExplicitAtol) {
      bundle.Add(AtolEntry, Atol);
    }
    if (Loose is { } loose) {
      bundle.Add(LooseEntry, string.Join("\n", loose));
    }
    if (!IsStable) {
      bundle.Add(UnstableEntry, true);
    }
    return bundle;
  }

  public byte[] ToBytes() => ToBundle().ToBytesWithWarnings();

  // Reads a case from a bundle. Throws GspException (BadInput) if the bundle is not a valid case.
  public static CaseFile FromBundle(Bundle bundle) {
    ArgumentNullException.ThrowIfNull(bundle);
    if (!bundle.Has(FunctionEntry)) {
      throw Malformed("the entry \"__fn\" is missing. It names the function of the case");
    }

    string function = "";
    string? error = null;
    double? rtol = null;
    double? atol = null;
    string[]? loose = null;
    bool hasLoose = false;
    bool stable = true;
    var input = new Bundle();
    var output = new Bundle();
    foreach (BundleEntry entry in bundle.Entries) {
      switch (entry.Name) {
        case FunctionEntry:
          function = ReadString(entry);
          if (!IsFunctionName(function)) {
            throw Malformed($"the entry \"__fn\" is {CaseText.Quote(function)}, " +
                            $"which is not a function name. {FunctionNameRule}");
          }
          break;
        case ErrorEntry:
          error = ReadString(entry);
          if (error.Length == 0) {
            throw Malformed("the entry \"__error\" is an empty string. " +
                            "It must have the text that the error message contains");
          }
          break;
        case RtolEntry:
          rtol = ReadTolerance(entry);
          break;
        case AtolEntry:
          atol = ReadTolerance(entry);
          break;
        case LooseEntry: {
            string text = ReadString(entry);
            loose = text.Length == 0 ? Array.Empty<string>() : text.Split('\n');
            hasLoose = true;
            break;
          }
        case UnstableEntry:
          if (entry.DType != DType.U8 || entry.Rows != 1 || entry.Cols != 1 ||
              ((byte[])entry.Data)[0] != 1) {
            throw Malformed("the entry \"__unstable\" must be the true boolean value " +
                            "(a u8 scalar with value 1)");
          }
          stable = false;
          break;
        default:
          if (!TryCopy(entry, InputPrefix, input) && !TryCopy(entry, OutputPrefix, output)) {
            throw Malformed(
                $"the entry {CaseText.Quote(entry.Name)} is not an entry of a case file. " +
                "A case file has only the entries \"__fn\", \"in/<name>\", \"out/<name>\", " +
                "\"__error\", \"__rtol\", \"__atol\", \"__loose\" and \"__unstable\"");
          }
          break;
      }
    }
    if (error is not null && hasLoose) {
      throw Malformed("the case has the entry \"__error\" and the entry \"__loose\". " +
                      "A case that expects an error has no \"__loose\" entry");
    }
    if (error is not null && !stable) {
      throw Malformed("the case has the entry \"__error\" and the entry \"__unstable\". " +
                      "A case that expects an error cannot opt out of the stability check");
    }
    if (error is not null && output.Count > 0) {
      throw Malformed(Invariant($"the case has the entry \"__error\" and {output.Count} ") +
                      "\"out/\" entries. A case that expects an error has no \"out/\" entries");
    }
    if (error is not null && bundle.Warnings.Count > 0) {
      throw Malformed("the case has the entry \"__error\" and warnings. A case that expects an error has no warnings");
    }
    if (loose is not null) {
      if (LooseProblem(output, loose) is { } problem) {
        throw Malformed(problem);
      }
    }
    output.SetWarnings(bundle.Warnings);
    return new CaseFile(function, input, error is null ? output : null, error,
                        rtol, atol, loose, stable);
  }

  // Reads a case file. Throws GspException (BadInput) if the file is not a valid case.
  public static CaseFile Read(string path) {
    ArgumentNullException.ThrowIfNull(path);
    byte[] bytes = File.ReadAllBytes(path);
    try {
      return FromBundle(Bundle.Parse(bytes));
    } catch (GspException e) when (e.Status == GspStatus.BadInput) {
      throw new GspException(GspStatus.BadInput,
                             $"case file {CaseText.Quote(path)}: {e.Message}", e.Function, e);
    }
  }

  // Writes the case file. Creates the folders of the path if they do not exist.
  public void Write(string path) => WriteBytes(path, ToBytes());

  // Writes a file in one step: a reader sees the old content or the new content, never a part.
  public static void WriteBytes(string path, byte[] bytes) {
    ArgumentNullException.ThrowIfNull(path);
    ArgumentNullException.ThrowIfNull(bytes);
    string fullPath = Path.GetFullPath(path);
    string folder = Path.GetDirectoryName(fullPath)
        ?? throw new ArgumentException($"The path {CaseText.Quote(path)} has no folder.", nameof(path));
    Directory.CreateDirectory(folder);

    // The temporary file is in the same folder, so the move does not cross a volume.
    string temporary = Path.Combine(
        folder, Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
    try {
      File.WriteAllBytes(temporary, bytes);
      File.Move(temporary, fullPath, overwrite: true);
    } catch {
      try {
        File.Delete(temporary);
      } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
        // The first exception is the one that the caller must see.
      }
      throw;
    }
  }

  private static GspException Malformed(string problem) =>
      new(GspStatus.BadInput, "the case is malformed: " + problem);

  // Returns the text of a string entry: a u8 array with 1 column (SPEC section 4).
  private static string ReadString(BundleEntry entry) {
    if (entry.DType != DType.U8 || entry.Cols != 1) {
      throw Malformed($"the entry {CaseText.Quote(entry.Name)} must be a string " +
                      "(a u8 array with 1 column), but it has the type " +
                      $"{Bundle.DTypeName(entry.DType)} and the shape " +
                      CaseText.Shape(entry.Rows, entry.Cols));
    }
    try {
      return StrictUtf8.GetString((byte[])entry.Data);
    } catch (DecoderFallbackException) {
      throw Malformed($"the entry {CaseText.Quote(entry.Name)} is not valid UTF-8");
    }
  }

  private static double ReadTolerance(BundleEntry entry) {
    if (entry.DType != DType.F64 || entry.Rows != 1 || entry.Cols != 1) {
      throw Malformed($"the entry {CaseText.Quote(entry.Name)} must be an f64 scalar " +
                      "(a 1 x 1 array), but it has the type " +
                      $"{Bundle.DTypeName(entry.DType)} and the shape " +
                      CaseText.Shape(entry.Rows, entry.Cols));
    }
    double value = ((double[])entry.Data)[0];
    if (double.IsNaN(value) || value < 0.0) {
      throw Malformed($"the entry {CaseText.Quote(entry.Name)} is {CaseText.Number(value)}, " +
                      "but a tolerance must be 0 or larger");
    }
    return value;
  }

  // Copies an "in/<name>" or "out/<name>" entry to the target bundle as "<name>". Returns
  // false if the entry name does not start with the prefix.
  private static bool TryCopy(BundleEntry entry, string prefix, Bundle target) {
    if (!entry.Name.StartsWith(prefix, StringComparison.Ordinal)) {
      return false;
    }
    if (entry.Name.Length == prefix.Length) {
      throw Malformed($"the entry {CaseText.Quote(entry.Name)} has no array name after " +
                      CaseText.Quote(prefix));
    }
    target.AddEntry(entry.Name[prefix.Length..], entry.DType, entry.Data, entry.Rows, entry.Cols);
    return true;
  }

  private static string[] CopyLoose(IReadOnlyList<string> loose) {
    var copy = new string[loose.Count];
    for (int i = 0; i < loose.Count; i++) {
      copy[i] = loose[i];
    }
    return copy;
  }

  private static string? LooseProblem(Bundle output, IReadOnlyList<string>? loose) {
    if (loose is null) {
      return null;
    }
    for (int i = 0; i < loose.Count; i++) {
      string? name = loose[i];
      if (name is null || !output.Has(name)) {
        return $"the loose name {CaseText.Quote(name ?? "")} is not an \"out/\" entry";
      }
      if (name.IndexOf('\n') >= 0) {
        return $"the loose name {CaseText.Quote(name)} has a line break, so it cannot be " +
               "one name in the \"__loose\" entry";
      }
    }
    return null;
  }

  private static void CheckFunctionAndInput(string function, Bundle input) {
    ArgumentNullException.ThrowIfNull(function);
    ArgumentNullException.ThrowIfNull(input);
    if (!IsFunctionName(function)) {
      throw new ArgumentException(
          $"The function name {CaseText.Quote(function)} is not valid. {FunctionNameRule}, " +
          "for example \"example.mesh_centroid\".", nameof(function));
    }
    CheckNames(input, InputPrefix, nameof(input));
  }

  // A case file stores each array with a prefix. The name with the prefix must fit in a bundle.
  private static void CheckNames(Bundle bundle, string prefix, string parameter) {
    foreach (BundleEntry entry in bundle.Entries) {
      int bytes = Encoding.UTF8.GetByteCount(prefix + entry.Name);
      if (bytes > MaxNameBytes) {
        throw new ArgumentException(
            Invariant($"The array {CaseText.Quote(entry.Name)} cannot be in a case file: ") +
            Invariant($"the name {CaseText.Quote(prefix + entry.Name)} has {bytes} bytes, ") +
            Invariant($"but a name has {MaxNameBytes} bytes or fewer."), parameter);
      }
    }
  }

  // Throws if the tolerance is negative or NaN. A null tolerance means the default.
  public static void CheckTolerance(double? value, string parameter) {
    if (value is { } tolerance && (double.IsNaN(tolerance) || tolerance < 0.0)) {
      throw new ArgumentOutOfRangeException(
          parameter, $"The tolerance is {CaseText.Number(tolerance)}, but it must be 0 or larger.");
    }
  }
}
