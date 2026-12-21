#nullable enable
// GeoSharPlus core: the comparison of two bundles. core/SPEC.md section 5 has the rule.
using System;
using System.Collections.Generic;
using System.Globalization;
using static System.FormattableString;

namespace Gsp;

internal static class BundleComparer {
  private const double SmallInputRtol = 1e-7;
  private const double SmallInputAtolScale = 1e-9;

  // Returns one line for each difference between the two bundles. An empty list means that
  // the bundles are equal. The entry order does not matter.
  public static IReadOnlyList<string> Compare(Bundle expected, Bundle actual, double rtol, double atol,
                                              IReadOnlyList<string>? loose = null) {
    ArgumentNullException.ThrowIfNull(expected);
    ArgumentNullException.ThrowIfNull(actual);

    HashSet<string>? looseNames = loose is { Count: > 0 }
        ? new HashSet<string>(loose, StringComparer.Ordinal)
        : null;

    var actualByName = new Dictionary<string, BundleEntry>(StringComparer.Ordinal);
    foreach (BundleEntry entry in actual.Entries) {
      actualByName[entry.Name] = entry;
    }

    var lines = new List<string>();
    int commonWarnings = Math.Min(expected.Warnings.Count, actual.Warnings.Count);
    for (int i = 0; i < commonWarnings; i++) {
      if (!string.Equals(expected.Warnings[i], actual.Warnings[i], StringComparison.Ordinal)) {
        lines.Add($"warning {i + 1} differs: expected {CaseText.Quote(expected.Warnings[i])}, " +
                  $"actual {CaseText.Quote(actual.Warnings[i])}");
      }
    }
    if (expected.Warnings.Count != actual.Warnings.Count) {
      lines.Add($"warning count differs: expected {expected.Warnings.Count}, " +
                $"actual {actual.Warnings.Count}");
    }
    var expectedNames = new HashSet<string>(StringComparer.Ordinal);
    foreach (BundleEntry e in expected.Entries) {
      expectedNames.Add(e.Name);
      string label = "array " + CaseText.Quote(e.Name);
      if (!actualByName.TryGetValue(e.Name, out BundleEntry a)) {
        lines.Add($"{label} is missing: expected {CaseText.TypeAndShape(e)}, " +
                  "but the actual bundle has no array with this name");
        continue;
      }
      bool isLoose = looseNames?.Contains(e.Name) == true;
      bool sameType = a.DType == e.DType;
      bool sameColumns = a.Cols == e.Cols;
      bool sameShape = a.Rows == e.Rows && sameColumns;
      if (!sameType) {
        lines.Add($"{label}: expected the type {Bundle.DTypeName(e.DType)}, " +
                  $"but the actual type is {Bundle.DTypeName(a.DType)}");
      }
      if (isLoose && !sameColumns) {
        lines.Add($"{label}: expected {e.Cols} columns, but the actual array has {a.Cols} columns");
      } else if (!isLoose && !sameShape) {
        lines.Add($"{label}: expected the shape {CaseText.Shape(e.Rows, e.Cols)}, " +
                  $"but the actual shape is {CaseText.Shape(a.Rows, a.Cols)}");
      }
      if (!isLoose && sameType && sameShape && CompareValues(label, e, a, rtol, atol) is { } line) {
        lines.Add(line);
      }
    }
    foreach (BundleEntry a in actual.Entries) {
      if (!expectedNames.Contains(a.Name)) {
        lines.Add($"array {CaseText.Quote(a.Name)} is not expected: the actual bundle has it " +
                  $"({CaseText.TypeAndShape(a)}), but the expected bundle does not");
      }
    }
    return lines;
  }

  // Compares a changed-input result with its recorded output. Loose arrays are not checked.
  public static IReadOnlyList<string> CompareSmallInputChange(
      Bundle expected, Bundle actual, IReadOnlyList<string>? loose = null) {
    ArgumentNullException.ThrowIfNull(expected);
    ArgumentNullException.ThrowIfNull(actual);

    HashSet<string>? looseNames = loose is { Count: > 0 }
        ? new HashSet<string>(loose, StringComparer.Ordinal)
        : null;
    var actualByName = new Dictionary<string, BundleEntry>(StringComparer.Ordinal);
    foreach (BundleEntry entry in actual.Entries) {
      actualByName[entry.Name] = entry;
    }

    var lines = new List<string>();
    CompareSmallInputWarnings(expected.Warnings, actual.Warnings, lines);
    var expectedNames = new HashSet<string>(StringComparer.Ordinal);
    foreach (BundleEntry recorded in expected.Entries) {
      expectedNames.Add(recorded.Name);
      if (looseNames?.Contains(recorded.Name) == true) {
        continue;
      }

      string label = "array " + CaseText.Quote(recorded.Name);
      if (!actualByName.TryGetValue(recorded.Name, out BundleEntry changed)) {
        lines.Add($"{label}: the output is missing. The first difference is at row 0, " +
                  "column 0; the largest difference is undefined because no output exists.");
        continue;
      }
      if (recorded.DType != changed.DType) {
        lines.Add($"{label}: recorded type {Bundle.DTypeName(recorded.DType)}, " +
                  $"changed-input type {Bundle.DTypeName(changed.DType)}. The first " +
                  "difference is at row 0, column 0; the largest difference is undefined " +
                  "because the types differ.");
        continue;
      }
      if (recorded.Rows != changed.Rows || recorded.Cols != changed.Cols) {
        ulong row = recorded.Cols == changed.Cols
            ? Math.Min(recorded.Rows, changed.Rows)
            : 0;
        ulong column = recorded.Cols == changed.Cols
            ? 0
            : Math.Min(recorded.Cols, changed.Cols);
        lines.Add($"{label}: recorded shape {CaseText.Shape(recorded.Rows, recorded.Cols)}, " +
                  $"changed-input shape {CaseText.Shape(changed.Rows, changed.Cols)}. The " +
                  Invariant($"first structural difference is at row {row}, column {column}; ") +
                  "the largest value difference is undefined because the shapes differ.");
        continue;
      }
      if (CompareSmallInputValues(label, recorded, changed) is { } difference) {
        lines.Add(difference);
      }
    }
    foreach (BundleEntry changed in actual.Entries) {
      if (!expectedNames.Contains(changed.Name)) {
        string label = "array " + CaseText.Quote(changed.Name);
        lines.Add($"{label}: the output is not recorded. The first difference is at row 0, " +
                  "column 0; the largest difference is undefined because no recorded output exists.");
      }
    }
    return lines;
  }

  // The SPEC rule for one f64 or f32 value. The three clauses are the three clauses of the SPEC.
  // The tolerance applies only to two finite values: without that condition, the product
  // rtol * |infinity| would make an expected infinity equal to each finite value.
  public static bool ValuesAreEqual(double actual, double expected, double rtol, double atol) =>
      (double.IsFinite(actual) && double.IsFinite(expected)
       && Math.Abs(actual - expected) <= atol + rtol * Math.Abs(expected))
      || (double.IsNaN(actual) && double.IsNaN(expected))
      || (double.IsInfinity(actual) && actual == expected);

  // Compares the values of two arrays with the same type and the same shape. Returns the
  // difference line, or null if all values are equal.
  private static string? CompareValues(string label, BundleEntry expected, BundleEntry actual,
                                       double rtol, double atol) {
    int different = 0;
    int first = -1;
    void Check(int index, bool equal) {
      if (!equal && different++ == 0) {
        first = index;
      }
    }

    int count = expected.Data.Length;
    bool floating = false;
    switch (expected.DType) {
      case DType.F64: {
          var (e, a) = ((double[])expected.Data, (double[])actual.Data);
          for (int i = 0; i < count; i++) Check(i, ValuesAreEqual(a[i], e[i], rtol, atol));
          floating = true;
          break;
        }
      case DType.F32: {
          // The conversion from f32 to double is exact.
          var (e, a) = ((float[])expected.Data, (float[])actual.Data);
          for (int i = 0; i < count; i++) Check(i, ValuesAreEqual(a[i], e[i], rtol, atol));
          floating = true;
          break;
        }
      case DType.I32: {
          var (e, a) = ((int[])expected.Data, (int[])actual.Data);
          for (int i = 0; i < count; i++) Check(i, a[i] == e[i]);
          break;
        }
      case DType.U8: {
          var (e, a) = ((byte[])expected.Data, (byte[])actual.Data);
          for (int i = 0; i < count; i++) Check(i, a[i] == e[i]);
          break;
        }
      case DType.I64: {
          var (e, a) = ((long[])expected.Data, (long[])actual.Data);
          for (int i = 0; i < count; i++) Check(i, a[i] == e[i]);
          break;
        }
      default:
        throw new InvalidOperationException(
            Invariant($"{label} has the unknown dtype {(uint)expected.DType}"));
    }
    if (different == 0) {
      return null;
    }

    // The element order is row-major.
    ulong row = (ulong)first / expected.Cols;
    ulong column = (ulong)first % expected.Cols;
    string tolerances = floating
        ? $" (rtol {CaseText.Number(rtol)}, atol {CaseText.Number(atol)})"
        : "";
    return Invariant($"{label}: {different} of {count} values differ. ") +
           Invariant($"The first difference is at index {first} (row {row}, column {column}): ") +
           $"expected {FormatValue(expected, first)}, actual {FormatValue(actual, first)}{tolerances}";
  }

  private static void CompareSmallInputWarnings(
      IReadOnlyList<string> recorded, IReadOnlyList<string> changed, List<string> lines) {
    int common = Math.Min(recorded.Count, changed.Count);
    for (int i = 0; i < common; i++) {
      if (!string.Equals(recorded[i], changed[i], StringComparison.Ordinal)) {
        lines.Add(Invariant($"array \"__warnings\": the first difference is at row {i}, column 0 ") +
                  $"(warning {i + 1}): recorded {CaseText.Quote(recorded[i])}, " +
                  $"changed input {CaseText.Quote(changed[i])}; the largest difference is " +
                  "not numeric because warning text is compared exactly.");
        return;
      }
    }
    if (recorded.Count != changed.Count) {
      lines.Add(Invariant($"array \"__warnings\": the first difference is at row {common}, column 0 ") +
                $"(warning count): recorded {recorded.Count}, changed input {changed.Count}; " +
                "the largest difference is not numeric because warning text is compared exactly.");
    }
  }

  private static string? CompareSmallInputValues(
      string label, BundleEntry recorded, BundleEntry changed) {
    int different = 0;
    int first = -1;
    double largestFloatingDifference = 0;
    decimal largestIntegerDifference = 0;
    double atol = recorded.DType is DType.F64 or DType.F32
        ? SmallInputAtolScale * FloatingScale(recorded)
        : 0;

    void CheckFloat(int index, double recordedValue, double changedValue) {
      double difference = FloatingDifference(recordedValue, changedValue);
      largestFloatingDifference = Math.Max(largestFloatingDifference, difference);
      if (!SmallInputValuesAreEqual(recordedValue, changedValue, atol) && different++ == 0) {
        first = index;
      }
    }

    void CheckInteger(int index, decimal recordedValue, decimal changedValue) {
      decimal difference = Math.Abs(recordedValue - changedValue);
      largestIntegerDifference = Math.Max(largestIntegerDifference, difference);
      if (recordedValue != changedValue && different++ == 0) {
        first = index;
      }
    }

    switch (recorded.DType) {
      case DType.F64: {
          var (e, a) = ((double[])recorded.Data, (double[])changed.Data);
          for (int i = 0; i < e.Length; i++) CheckFloat(i, e[i], a[i]);
          break;
        }
      case DType.F32: {
          var (e, a) = ((float[])recorded.Data, (float[])changed.Data);
          for (int i = 0; i < e.Length; i++) CheckFloat(i, e[i], a[i]);
          break;
        }
      case DType.I32: {
          var (e, a) = ((int[])recorded.Data, (int[])changed.Data);
          for (int i = 0; i < e.Length; i++) CheckInteger(i, e[i], a[i]);
          break;
        }
      case DType.I64: {
          var (e, a) = ((long[])recorded.Data, (long[])changed.Data);
          for (int i = 0; i < e.Length; i++) CheckInteger(i, e[i], a[i]);
          break;
        }
      case DType.U8: {
          var (e, a) = ((byte[])recorded.Data, (byte[])changed.Data);
          for (int i = 0; i < e.Length; i++) CheckInteger(i, e[i], a[i]);
          break;
        }
      default:
        throw new InvalidOperationException(
            Invariant($"{label} has the unknown dtype {(uint)recorded.DType}"));
    }

    if (different == 0) {
      return null;
    }
    ulong row = (ulong)first / recorded.Cols;
    ulong column = (ulong)first % recorded.Cols;
    bool floating = recorded.DType is DType.F64 or DType.F32;
    string largestDifference = floating
        ? CaseText.Number(largestFloatingDifference)
        : largestIntegerDifference.ToString(CultureInfo.InvariantCulture);
    string tolerances = floating
        ? $" (rtol {CaseText.Number(SmallInputRtol)}, atol {CaseText.Number(atol)})"
        : "";
    return Invariant($"{label}: {different} of {recorded.Data.Length} values differ. ") +
           Invariant($"The first difference is at index {first} (row {row}, column {column}): ") +
           $"recorded {FormatValue(recorded, first)}, changed input " +
           $"{FormatValue(changed, first)}; largest difference {largestDifference}{tolerances}";
  }

  private static double FloatingScale(BundleEntry recorded) {
    bool hasFiniteValue = false;
    double largest = 0;
    if (recorded.DType == DType.F64) {
      foreach (double value in (double[])recorded.Data) {
        if (!double.IsFinite(value)) {
          continue;
        }
        hasFiniteValue = true;
        largest = Math.Max(largest, Math.Abs(value));
      }
    } else {
      foreach (float value in (float[])recorded.Data) {
        if (!float.IsFinite(value)) {
          continue;
        }
        hasFiniteValue = true;
        largest = Math.Max(largest, Math.Abs((double)value));
      }
    }
    // An array of zeros has no scale. The scale 1 then gives an atol of 1e-9: a value that
    // moves from 0 to a denormal number is not a large change.
    return hasFiniteValue && largest > 0 ? largest : 1;
  }

  private static bool SmallInputValuesAreEqual(double recorded, double changed, double atol) =>
      (double.IsFinite(recorded) && double.IsFinite(changed) &&
       Math.Abs(changed - recorded) <= atol + SmallInputRtol * Math.Max(Math.Abs(recorded), Math.Abs(changed)))
      || (double.IsNaN(recorded) && double.IsNaN(changed))
      || (double.IsInfinity(recorded) && recorded == changed);

  private static double FloatingDifference(double recorded, double changed) {
    if ((double.IsNaN(recorded) && double.IsNaN(changed)) ||
        (double.IsInfinity(recorded) && recorded == changed)) {
      return 0;
    }
    if (!double.IsFinite(recorded) || !double.IsFinite(changed)) {
      return double.PositiveInfinity;
    }
    return Math.Abs(changed - recorded);
  }

  private static string FormatValue(BundleEntry entry, int index) => entry.DType switch {
    DType.F64 => CaseText.Number(((double[])entry.Data)[index]),
    DType.F32 => ((float[])entry.Data)[index].ToString("R", CultureInfo.InvariantCulture),
    DType.I32 => ((int[])entry.Data)[index].ToString(CultureInfo.InvariantCulture),
    DType.U8 => ((byte[])entry.Data)[index].ToString(CultureInfo.InvariantCulture),
    DType.I64 => ((long[])entry.Data)[index].ToString(CultureInfo.InvariantCulture),
    _ => "?",
  };
}
