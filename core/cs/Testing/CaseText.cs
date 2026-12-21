#nullable enable
// GeoSharPlus core: the text helpers of the testing library.
using System.Globalization;
using static System.FormattableString;

namespace Gsp;

internal static class CaseText {
  // Returns the text in double quotes.
  public static string Quote(string text) => "\"" + text + "\"";

  // Returns the shape of an array, for example "8 x 3".
  public static string Shape(ulong rows, ulong cols) => Invariant($"{rows} x {cols}");

  // Returns the number as text. A parse of the text gives the same number again.
  public static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

  // Returns the type and the shape of an entry, for example "f64 8 x 3".
  public static string TypeAndShape(BundleEntry entry) =>
      Bundle.DTypeName(entry.DType) + " " + Shape(entry.Rows, entry.Cols);

  // Returns the status with its name, for example "3 (BadInput)".
  public static string Status(int status) => status switch {
    0 => "0 (Ok)",
    1 => "1 (FunctionError)",
    2 => "2 (UnknownFunction)",
    3 => "3 (BadInput)",
    4 => "4 (InternalError)",
    _ => status.ToString(CultureInfo.InvariantCulture),
  };
}
