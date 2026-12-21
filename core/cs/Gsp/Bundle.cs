#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using static System.FormattableString;

namespace Gsp;

// One array of a bundle, as a value. Generic code uses it.
internal readonly struct BundleEntry {
  private readonly byte[] _nameBytes;

  internal BundleEntry(string name, byte[] nameBytes, DType dtype, ulong rows, ulong cols, Array data) {
    Name = name;
    _nameBytes = nameBytes;
    DType = dtype;
    Rows = rows;
    Cols = cols;
    Data = data;
  }

  public string Name { get; }
  public DType DType { get; }
  public ulong Rows { get; }
  public ulong Cols { get; }

  // The elements in row-major order: a double[], int[], byte[], long[] or float[].
  // This is the array of the bundle, not a copy.
  public Array Data { get; }

  // The element count.
  public int Length => Data.Length;

  // The name as the binary form contains it. For an entry that Parse reads, these are the
  // bytes of the input, also if they are not valid UTF-8.
  internal ReadOnlySpan<byte> NameBytes => _nameBytes;
}

// An ordered set of named arrays: the input or the output of one native call.
// core/SPEC.md sections 3 and 4 are the contract.
//
// A bundle keeps the arrays that it gets and returns the arrays that it keeps. It does not
// copy them. A bundle is not safe for concurrent changes. Threads can read one bundle at
// the same time if no thread changes it.
internal sealed class Bundle {
  private const string WarningsName = "__warnings";
  private const int MaxWarningCount = 16;
  private const int MaxWarningBytes = 1024;
  private const int MaxWarningsBytes = MaxWarningCount * MaxWarningBytes + MaxWarningCount - 1;
  private static readonly UTF8Encoding StrictUtf8 = new(false, true);

  private readonly List<BundleEntry> _entries = new List<BundleEntry>();
  private readonly List<string> _names = new List<string>();
  private readonly Dictionary<string, int> _indexOf =
      new Dictionary<string, int>(StringComparer.Ordinal);
  private readonly ReadOnlyCollection<BundleEntry> _entriesView;
  private readonly ReadOnlyCollection<string> _namesView;
  private IReadOnlyList<string> _warnings = Array.Empty<string>();

  public Bundle() {
    _entriesView = _entries.AsReadOnly();
    _namesView = _names.AsReadOnly();
  }

  // Add an array with `rows` rows and `cols` columns. The element order is row-major.
  // A name has 1 to 255 UTF-8 bytes and is unique in the bundle.
  public Bundle Add(string name, double[] data, long rows, long cols) => AddArray(name, DType.F64, data, rows, cols);
  public Bundle Add(string name, int[] data, long rows, long cols) => AddArray(name, DType.I32, data, rows, cols);
  public Bundle Add(string name, byte[] data, long rows, long cols) => AddArray(name, DType.U8, data, rows, cols);
  public Bundle Add(string name, long[] data, long rows, long cols) => AddArray(name, DType.I64, data, rows, cols);
  public Bundle Add(string name, float[] data, long rows, long cols) => AddArray(name, DType.F32, data, rows, cols);

  // Add an array with n rows and 1 column.
  public Bundle Add(string name, double[] data) => AddColumn(name, DType.F64, data);
  public Bundle Add(string name, int[] data) => AddColumn(name, DType.I32, data);
  public Bundle Add(string name, byte[] data) => AddColumn(name, DType.U8, data);
  public Bundle Add(string name, long[] data) => AddColumn(name, DType.I64, data);
  public Bundle Add(string name, float[] data) => AddColumn(name, DType.F32, data);

  // Add a scalar: an array with 1 row and 1 column. A bool is a u8 array with the value 0 or 1.
  public Bundle Add(string name, double value) => AddArray(name, DType.F64, new[] { value }, 1, 1);
  public Bundle Add(string name, float value) => AddArray(name, DType.F32, new[] { value }, 1, 1);
  public Bundle Add(string name, int value) => AddArray(name, DType.I32, new[] { value }, 1, 1);
  public Bundle Add(string name, long value) => AddArray(name, DType.I64, new[] { value }, 1, 1);
  public Bundle Add(string name, bool value) => AddArray(name, DType.U8, new[] { value ? (byte)1 : (byte)0 }, 1, 1);

  // Adds a string: a u8 array with n rows and 1 column that contains the UTF-8 bytes of the
  // text, with no terminator. A surrogate char without its partner becomes U+FFFD.
  public Bundle Add(string name, string text) {
    if (text == null) {
      throw new ArgumentNullException(nameof(text));
    }
    return AddColumn(name, DType.U8, Encoding.UTF8.GetBytes(text));
  }

  // Adds a list of integer lists as two arrays (SPEC section 4): "<name>.values" has all
  // values end to end, and "<name>.offsets" has the start of each list and the value count.
  public Bundle AddRagged(string name, IReadOnlyList<IReadOnlyList<int>> lists) {
    if (name == null) {
      throw new ArgumentNullException(nameof(name));
    }
    if (lists == null) {
      throw new ArgumentNullException(nameof(lists));
    }
    string valuesName = name + ".values";
    string offsetsName = name + ".offsets";
    // Check the two names before the first change. A failure then leaves the bundle as it is.
    byte[] valuesBytes = EncodeNewName(valuesName);
    byte[] offsetsBytes = EncodeNewName(offsetsName);

    // An offset is a 32-bit value, and the values go into one .NET array.
    int listCount = lists.Count;
    if (listCount >= Array.MaxLength) {
      throw new ArgumentException(Invariant($"array {Quote(name)} has {listCount} lists, but a list of integer lists has fewer than {Array.MaxLength} lists"), nameof(lists));
    }
    int[] offsets = new int[listCount + 1];
    long total = 0;
    for (int i = 0; i < listCount; i++) {
      IReadOnlyList<int> list = lists[i];
      if (list == null) {
        throw new ArgumentException(Invariant($"list {i} of {Quote(name)} is null"), nameof(lists));
      }
      total += list.Count;
      if (total > Array.MaxLength) {
        throw new ArgumentException(Invariant($"array {Quote(name)} has more than {Array.MaxLength} values, but a list of integer lists has {Array.MaxLength} values or fewer"), nameof(lists));
      }
      offsets[i + 1] = (int)total;
    }
    int[] values = new int[(int)total];
    for (int i = 0; i < listCount; i++) {
      CopyList(lists[i], values, offsets[i], offsets[i + 1] - offsets[i]);
    }
    Store(new BundleEntry(valuesName, valuesBytes, DType.I32, (ulong)values.Length, 1, values));
    Store(new BundleEntry(offsetsName, offsetsBytes, DType.I32, (ulong)offsets.Length, 1, offsets));
    return this;
  }

  // Adds an array with its type as a value. The array type must agree with the dtype.
  public Bundle AddEntry(string name, DType dtype, Array data, ulong rows, ulong cols) {
    if (name == null) {
      throw new ArgumentNullException(nameof(name));
    }
    if (data == null) {
      throw new ArgumentNullException(nameof(data));
    }
    // GetType compares the exact type. The "is" operator also accepts a uint[] as an int[].
    Type expected = CreateArray(dtype, 0).GetType();
    if (data.GetType() != expected) {
      throw new ArgumentException($"array {Quote(name)} has the type {DTypeName(dtype)} and thus needs data of the type {expected.Name}, but the data has the type {data.GetType().Name}", nameof(data));
    }
    return Append(name, dtype, data, rows, cols);
  }

  public bool Has(string name) {
    if (name == null) {
      throw new ArgumentNullException(nameof(name));
    }
    return _indexOf.ContainsKey(name);
  }

  // All names in entry order. The list is a read-only view of the bundle, not a copy.
  public IReadOnlyList<string> Names => _namesView;

  // All arrays in entry order. The list is a read-only view of the bundle, not a copy.
  public IReadOnlyList<BundleEntry> Entries => _entriesView;

  public int Count => _entries.Count;

  // Warnings returned by the native function. The reserved array is not in Entries or Names.
  public IReadOnlyList<string> Warnings => _warnings;

  public DType TypeOf(string name) => Find(name).DType;

  // The row count and the column count. The format stores them as 64-bit values without a
  // sign. An array with no elements can have a count that a long cannot contain: these
  // methods then throw. Entries gives each count without a limit.
  public long Rows(string name) => ToLong(Find(name).Rows, name, "rows");
  public long Cols(string name) => ToLong(Find(name).Cols, name, "columns");

  // Typed access to one array. If cols is 0, the array can have each column count. If not,
  // the array must have this column count. These methods return the array of the bundle,
  // not a copy. They throw GspException (BadInput) if the array is missing or has a
  // different type or column count.
  public double[] GetDoubles(string name, int cols = 0) => (double[])Require(name, DType.F64, cols).Data;
  public int[] GetInts(string name, int cols = 0) => (int[])Require(name, DType.I32, cols).Data;
  public byte[] GetBytes(string name, int cols = 0) => (byte[])Require(name, DType.U8, cols).Data;
  public long[] GetLongs(string name, int cols = 0) => (long[])Require(name, DType.I64, cols).Data;
  public float[] GetFloats(string name, int cols = 0) => (float[])Require(name, DType.F32, cols).Data;

  // Read a scalar: an array with 1 row and 1 column. The array must have the same type as
  // the result. A bool is a u8 array, and each value that is not 0 is true.
  public double GetDouble(string name) => ((double[])Scalar(name, DType.F64))[0];
  public float GetFloat(string name) => ((float[])Scalar(name, DType.F32))[0];
  public int GetInt(string name) => ((int[])Scalar(name, DType.I32))[0];
  public long GetLong(string name) => ((long[])Scalar(name, DType.I64))[0];
  public bool GetBool(string name) => ((byte[])Scalar(name, DType.U8))[0] != 0;

  // Reads a string: a u8 array with n rows and 1 column. U+FFFD replaces each sequence that
  // is not valid UTF-8.
  public string GetString(string name) {
    BundleEntry entry = Require(name, DType.U8, 0);
    if (entry.Cols != 1) {
      throw Bad($"array {Quote(name)} must be a string (an n x 1 array), but its shape is {Shape(entry)}");
    }
    return Encoding.UTF8.GetString((byte[])entry.Data);
  }

  // Reads a list of integer lists from "<name>.values" and "<name>.offsets". The checks and
  // the messages are those of Reader::ragged_i32 in core/cpp/src/gsp.cpp.
  public int[][] GetRaggedInts(string name) {
    if (name == null) {
      throw new ArgumentNullException(nameof(name));
    }
    string valuesName = name + ".values";
    string offsetsName = name + ".offsets";
    int[] values = GetInts(valuesName);
    int[] offsets = GetInts(offsetsName);
    string label = "array " + Quote(offsetsName);
    if (offsets.Length == 0) {
      throw Bad(label + " must have one value or more");
    }
    if (offsets[0] != 0) {
      throw Bad(Invariant($"{label} must start with 0, but it starts with {offsets[0]}"));
    }
    for (int i = 1; i < offsets.Length; i++) {
      if (offsets[i] < offsets[i - 1]) {
        throw Bad(Invariant($"{label} must not decrease, but value {i} is {offsets[i]} and the value before it is {offsets[i - 1]}"));
      }
    }
    int last = offsets[offsets.Length - 1];
    if (last != values.Length) {
      throw Bad(Invariant($"{label} must end with the value count of {Quote(valuesName)} ({values.Length}), but it ends with {last}"));
    }
    int[][] lists = new int[offsets.Length - 1][];
    for (int i = 0; i < lists.Length; i++) {
      lists[i] = values.AsSpan(offsets[i], offsets[i + 1] - offsets[i]).ToArray();
    }
    return lists;
  }

  // Serializes the arrays of this bundle. Warnings are output metadata and are never sent
  // back as inputs by Native.Call.
  public byte[] ToBytes() => BundleFormat.Write(_entries);

  // Serializes output warnings as the reserved array. Case files and test doubles use this
  // path. Native.Call uses ToBytes and therefore never echoes warnings into an input.
  internal byte[] ToBytesWithWarnings() {
    if (_warnings.Count == 0) {
      return BundleFormat.Write(_entries);
    }
    var entries = new List<BundleEntry>(_entries.Count + 1);
    entries.AddRange(_entries);
    byte[] nameBytes = Encoding.ASCII.GetBytes(WarningsName);
    byte[] data = StrictUtf8.GetBytes(string.Join("\n", _warnings));
    entries.Add(new BundleEntry(WarningsName, nameBytes, DType.U8,
                                (ulong)data.Length, 1, data));
    return BundleFormat.Write(entries);
  }

  // Reads the binary form. Applies each validation rule of SPEC section 3 and throws
  // GspException (BadInput) for a bundle that is not valid. Each array is a new copy, so
  // the bundle does not depend on `bytes` after the call.
  public static Bundle Parse(ReadOnlySpan<byte> bytes) {
    Bundle bundle = new Bundle();
    foreach (BundleEntry entry in BundleFormat.Parse(bytes)) {
      if (entry.Name == WarningsName) {
        bundle.SetWarnings(ParseWarnings(entry));
      } else {
        bundle.Store(entry);
      }
    }
    return bundle;
  }

  // Sets warnings on a bundle that represents a native result or a case-file result.
  internal void SetWarnings(IReadOnlyList<string> warnings) {
    ArgumentNullException.ThrowIfNull(warnings);
    if (warnings.Count > MaxWarningCount) {
      throw Bad(Invariant($"the reserved array {Quote(WarningsName)} has {warnings.Count} warnings, but the maximum is {MaxWarningCount}"));
    }
    var copied = new string[warnings.Count];
    for (int i = 0; i < warnings.Count; i++) {
      string warning = warnings[i] ?? throw Bad(Invariant($"warning {i + 1} in {Quote(WarningsName)} is null"));
      int byteCount = StrictUtf8.GetByteCount(warning);
      if (byteCount == 0 || byteCount > MaxWarningBytes || warning.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0) {
        throw Bad(Invariant($"warning {i + 1} in {Quote(WarningsName)} must have 1 to {MaxWarningBytes} UTF-8 bytes and no NUL or line break"));
      }
      copied[i] = warning;
    }
    _warnings = Array.AsReadOnly(copied);
  }

  private static IReadOnlyList<string> ParseWarnings(BundleEntry entry) {
    if (entry.DType != DType.U8 || entry.Cols != 1) {
      throw Bad(Invariant($"the reserved array {Quote(WarningsName)} must have type u8 and 1 column"));
    }
    byte[] data = (byte[])entry.Data;
    if (data.Length == 0) {
      throw Bad(Invariant($"the reserved array {Quote(WarningsName)} is empty, but each warning has 1 to {MaxWarningBytes} UTF-8 bytes"));
    }
    if (data.Length > MaxWarningsBytes) {
      throw Bad(Invariant($"the reserved array {Quote(WarningsName)} has {data.Length} bytes, but the maximum is {MaxWarningsBytes}"));
    }
    string text;
    try {
      text = StrictUtf8.GetString(data);
    } catch (DecoderFallbackException) {
      throw Bad(Invariant($"the reserved array {Quote(WarningsName)} is not valid UTF-8"));
    }
    string[] warnings = text.Split('\n');
    if (warnings.Length > MaxWarningCount) {
      throw Bad(Invariant($"the reserved array {Quote(WarningsName)} has {warnings.Length} warnings, but the maximum is {MaxWarningCount}"));
    }
    var result = new string[warnings.Length];
    for (int i = 0; i < warnings.Length; i++) {
      string warning = warnings[i];
      if (warning.Length == 0 || StrictUtf8.GetByteCount(warning) > MaxWarningBytes ||
          warning.IndexOfAny(new[] { '\0', '\r' }) >= 0) {
        throw Bad(Invariant($"warning {i + 1} in {Quote(WarningsName)} must have 1 to {MaxWarningBytes} UTF-8 bytes and no NUL or carriage return"));
      }
      result[i] = warning;
    }
    return Array.AsReadOnly(result);
  }

  // The element size of a dtype in bytes.
  public static int ElementSize(DType dtype) {
    switch (dtype) {
      case DType.F64:
      case DType.I64:
        return 8;
      case DType.I32:
      case DType.F32:
        return 4;
      case DType.U8:
        return 1;
      default:
        throw UnknownDType(dtype);
    }
  }

  // The name of a dtype in the SPEC table and in the messages.
  public static string DTypeName(DType dtype) {
    switch (dtype) {
      case DType.F64:
        return "f64";
      case DType.I32:
        return "i32";
      case DType.U8:
        return "u8";
      case DType.I64:
        return "i64";
      case DType.F32:
        return "f32";
      default:
        throw UnknownDType(dtype);
    }
  }

  // Returns a new array of the dtype that contains only zeros.
  public static Array CreateArray(DType dtype, int length) {
    if (length < 0) {
      throw new ArgumentOutOfRangeException(nameof(length), length, "the length must be 0 or more");
    }
    switch (dtype) {
      case DType.F64:
        return new double[length];
      case DType.I32:
        return new int[length];
      case DType.U8:
        return new byte[length];
      case DType.I64:
        return new long[length];
      case DType.F32:
        return new float[length];
      default:
        throw UnknownDType(dtype);
    }
  }

  private static ArgumentOutOfRangeException UnknownDType(DType dtype) {
    return new ArgumentOutOfRangeException(nameof(dtype), dtype, Invariant($"the dtype {(uint)dtype} is not in the table of core/SPEC.md section 3"));
  }

  private static string Quote(string name) => BundleFormat.Quote(name);

  private static string Shape(BundleEntry entry) => BundleFormat.Shape(entry.Rows, entry.Cols);

  private static GspException Bad(string message) => BundleFormat.Bad(message);

  private Bundle AddArray(string name, DType dtype, Array data, long rows, long cols) {
    if (name == null) {
      throw new ArgumentNullException(nameof(name));
    }
    if (data == null) {
      throw new ArgumentNullException(nameof(data));
    }
    if (rows < 0) {
      throw new ArgumentOutOfRangeException(nameof(rows), rows, Invariant($"array {Quote(name)} must have 0 rows or more, but the row count is {rows}"));
    }
    if (cols < 0) {
      throw new ArgumentOutOfRangeException(nameof(cols), cols, Invariant($"array {Quote(name)} must have 0 columns or more, but the column count is {cols}"));
    }
    return Append(name, dtype, data, (ulong)rows, (ulong)cols);
  }

  private Bundle AddColumn(string name, DType dtype, Array data) {
    if (name == null) {
      throw new ArgumentNullException(nameof(name));
    }
    if (data == null) {
      throw new ArgumentNullException(nameof(data));
    }
    return Append(name, dtype, data, (ulong)data.Length, 1);
  }

  // Checks the name and the shape, then adds the entry.
  private Bundle Append(string name, DType dtype, Array data, ulong rows, ulong cols) {
    byte[] nameBytes = EncodeNewName(name);
    // BigMul gives the product in 128 bits, so the comparison has no overflow.
    if (Math.BigMul(rows, cols, out ulong count) != 0 || count != (ulong)data.Length) {
      throw new ArgumentException(Invariant($"array {Quote(name)} has the shape {BundleFormat.Shape(rows, cols)}, but its data has {data.Length} values"), nameof(data));
    }
    Store(new BundleEntry(name, nameBytes, dtype, rows, cols, data));
    return this;
  }

  // Returns the UTF-8 bytes of the name of a new entry. Throws if the name is not valid or
  // if the bundle already has it.
  private byte[] EncodeNewName(string name) {
    byte[]? bytes = BundleFormat.EncodeName(name);
    if (bytes == null) {
      throw new ArgumentException($"the array name {Quote(name)} is not valid: it has a surrogate char without its partner, so it has no UTF-8 form", nameof(name));
    }
    if (bytes.Length == 0 || bytes.Length > BundleFormat.MaxNameLength) {
      throw new ArgumentException(Invariant($"array {Quote(name)} has a name of {bytes.Length} bytes, but a name has 1 to 255 bytes in UTF-8"), nameof(name));
    }
    if (_indexOf.ContainsKey(name)) {
      throw new ArgumentException($"array {Quote(name)} was added two times. A name is unique in a bundle.", nameof(name));
    }
    return bytes;
  }

  private void Store(BundleEntry entry) {
    _indexOf.Add(entry.Name, _entries.Count);
    _entries.Add(entry);
    _names.Add(entry.Name);
  }

  // Copies `count` values of one list to `target`. An array and a List<int> have a block copy.
  private static void CopyList(IReadOnlyList<int> list, int[] target, int start, int count) {
    if (list is int[] array) {
      Array.Copy(array, 0, target, start, count);
    } else if (list is List<int> typed) {
      typed.CopyTo(0, target, start, count);
    } else {
      for (int i = 0; i < count; i++) {
        target[start + i] = list[i];
      }
    }
  }

  // The checks of Find, Require and Scalar have the sequence and the messages of the C++
  // Reader: missing, then the type, then the column count, then the shape.
  private BundleEntry Find(string name) {
    if (name == null) {
      throw new ArgumentNullException(nameof(name));
    }
    if (!_indexOf.TryGetValue(name, out int index)) {
      throw Bad($"array {Quote(name)} is missing ({ListNames()})");
    }
    return _entries[index];
  }

  private BundleEntry Require(string name, DType dtype, int cols) {
    if (cols < 0) {
      throw new ArgumentOutOfRangeException(nameof(cols), cols, "the column count must be 0 or more");
    }
    BundleEntry entry = Find(name);
    if (entry.DType != dtype) {
      throw Bad($"array {Quote(name)} must have the type {DTypeName(dtype)}, but it has the type {DTypeName(entry.DType)}");
    }
    if (cols != 0 && entry.Cols != (ulong)cols) {
      string unit = cols == 1 ? "column" : "columns";
      throw Bad(Invariant($"array {Quote(name)} must have {cols} {unit}, but its shape is {Shape(entry)}"));
    }
    return entry;
  }

  private Array Scalar(string name, DType dtype) {
    BundleEntry entry = Require(name, dtype, 0);
    if (entry.Rows != 1 || entry.Cols != 1) {
      throw Bad($"array {Quote(name)} must be a scalar (a 1 x 1 array), but its shape is {Shape(entry)}");
    }
    return entry.Data;
  }

  private static long ToLong(ulong count, string name, string unit) {
    if (count > long.MaxValue) {
      throw Bad(Invariant($"array {Quote(name)} has {count} {unit}, but this method returns {long.MaxValue} or less. Read the count from Entries."));
    }
    return (long)count;
  }

  // Lists the names of the bundle for an error message.
  private string ListNames() {
    if (_names.Count == 0) {
      return "the bundle has no arrays";
    }
    int shown = Math.Min(_names.Count, 20);
    StringBuilder text = new StringBuilder("the bundle has ");
    for (int i = 0; i < shown; i++) {
      text.Append(i == 0 ? "" : ", ").Append(Quote(_names[i]));
    }
    if (shown < _names.Count) {
      text.Append(Invariant($" and {_names.Count - shown} more"));
    }
    return text.ToString();
  }
}
