#nullable enable

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using static System.FormattableString;

namespace Gsp;

// The binary form of a bundle: the writer, the parser and the conversion of names.
// core/SPEC.md section 3 is the contract for this file.
internal static class BundleFormat {
  internal const int MaxNameLength = 255;

  private const int HeaderSize = 16;
  private const int EntrySize = 40;
  private const uint FormatVersion = 1;

  // This encoder throws for text that is not valid UTF-16.
  private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

  private static ReadOnlySpan<byte> Magic => "GSPB"u8;

  // Returns the binary form of the entries. The layout is the layout of Writer::write_to in
  // core/cpp/src/gsp.cpp, so the two sides give the same bytes for the same entries.
  internal static byte[] Write(IReadOnlyList<BundleEntry> entries) {
    RequireLittleEndian();
    ulong tableEnd = HeaderSize + (ulong)EntrySize * (ulong)entries.Count;
    ulong namesEnd = tableEnd;
    for (int i = 0; i < entries.Count; i++) {
      namesEnd += (ulong)entries[i].NameBytes.Length;
    }
    // Compute the size in 64 bits before the allocation. A .NET array has a smaller limit.
    ulong size = Align8(namesEnd);
    for (int i = 0; i < entries.Count; i++) {
      size = AddSizes(size, Align8(DataSize(entries[i])));
    }
    if (size > (ulong)Array.MaxLength) {
      throw Bad(Invariant($"the bundle needs {size} bytes, but the C# side supports bundles up to 2 GB ({Array.MaxLength} bytes)"));
    }

    // A new array contains only zeros. The reserved fields and the gaps thus need no write.
    byte[] bytes = new byte[(int)size];
    Span<byte> span = bytes;
    Magic.CopyTo(span);
    BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4), FormatVersion);
    BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(8), (uint)entries.Count);

    int slot = HeaderSize;
    int nameOffset = (int)tableEnd;
    int dataOffset = (int)Align8(namesEnd);
    for (int i = 0; i < entries.Count; i++) {
      BundleEntry entry = entries[i];
      ReadOnlySpan<byte> name = entry.NameBytes;
      int dataSize = (int)DataSize(entry);
      Span<byte> record = span.Slice(slot, EntrySize);
      BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)nameOffset);
      BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(4), (uint)name.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(8), (uint)entry.DType);
      BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(16), entry.Rows);
      BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(24), entry.Cols);
      BinaryPrimitives.WriteUInt64LittleEndian(record.Slice(32), (ulong)dataOffset);
      name.CopyTo(span.Slice(nameOffset));
      // An array with no elements has the current data offset and a block of 0 bytes.
      Buffer.BlockCopy(entry.Data, 0, bytes, dataOffset, dataSize);
      slot += EntrySize;
      nameOffset += name.Length;
      dataOffset += (int)Align8((ulong)dataSize);
    }
    return bytes;
  }

  // Reads the binary form. The checks have the sequence of Reader::Reader in
  // core/cpp/src/gsp.cpp, so the two sides report the same problem for the same bytes.
  //
  // A length of 0 is not special here: it is smaller than the header, so it is an error.
  // The C++ reader accepts a length of 0 as "no input bundle". That rule belongs to the
  // call ABI. NativeLoader applies it: a call with no bundle sends no bytes.
  internal static List<BundleEntry> Parse(ReadOnlySpan<byte> bytes) {
    RequireLittleEndian();
    ulong length = (ulong)bytes.Length;
    if (length < HeaderSize) {
      throw Bad(Invariant($"the bundle has {length} bytes, but a bundle has 16 bytes or more"));
    }
    if (!bytes.Slice(0, Magic.Length).SequenceEqual(Magic)) {
      throw Bad("the bundle does not start with the magic bytes \"GSPB\"");
    }
    uint version = ReadU32(bytes, 4);
    if (version != FormatVersion) {
      throw Bad(Invariant($"the bundle has the format version {version}, but this library reads version {FormatVersion}"));
    }
    ulong count = ReadU32(bytes, 8);
    ulong tableEnd = HeaderSize + EntrySize * count;
    if (tableEnd > length) {
      throw Bad(Invariant($"the bundle has {length} bytes, but its {count} entries need {tableEnd}"));
    }

    // Pass 1: validate each entry. This pass copies no array data, so a bundle that is not
    // valid costs no more memory than its entry table and its names.
    var pending = new List<(string Name, byte[] NameBytes, DType DType, ulong Rows, ulong Cols, int Offset, int Size)>((int)count);
    var names = new HashSet<string>(StringComparer.Ordinal);
    byte[]? duplicate = null;
    ulong total = 0;
    for (int i = 0; i < (int)count; i++) {
      ReadOnlySpan<byte> record = bytes.Slice(HeaderSize + EntrySize * i, EntrySize);
      ulong nameOffset = ReadU32(record, 0);
      ulong nameLength = ReadU32(record, 4);
      uint dtype = ReadU32(record, 8);
      ulong rows = ReadU64(record, 16);
      ulong cols = ReadU64(record, 24);
      ulong dataOffset = ReadU64(record, 32);
      ulong element = ElementSizeOrZero(dtype);

      if (nameLength == 0) {
        throw BadEntry(i, default, "has an empty name");
      }
      if (nameLength > MaxNameLength) {
        throw BadEntry(i, default, Invariant($"has a name of {nameLength} bytes; the maximum is 255"));
      }
      if (nameOffset > length || nameLength > length - nameOffset) {
        throw BadEntry(i, default, "has a name outside the bundle");
      }
      ReadOnlySpan<byte> nameBytes = bytes.Slice((int)nameOffset, (int)nameLength);
      if (element == 0) {
        throw BadEntry(i, nameBytes, Invariant($"has the unknown dtype {dtype}"));
      }
      if (!TryDataSize(rows, cols, element, out ulong size)) {
        throw BadEntry(i, nameBytes, "has the shape " + Shape(rows, cols) + ", which is too large");
      }
      if (dataOffset % 8 != 0) {
        throw BadEntry(i, nameBytes, Invariant($"has the data offset {dataOffset}, which is not a multiple of 8"));
      }
      if (dataOffset > length || size > length - dataOffset) {
        throw BadEntry(i, nameBytes, "has data outside the bundle");
      }

      // The strings are equal only if the bytes are equal, so this check is exact.
      string name = DecodeName(nameBytes);
      if (!names.Add(name) && (duplicate == null || nameBytes.SequenceCompareTo(duplicate) < 0)) {
        duplicate = nameBytes.ToArray();
      }
      // The sum has no overflow: each size is smaller than 2^31, and so is the entry count.
      total += size;
      pending.Add((name, nameBytes.ToArray(), (DType)dtype, rows, cols, (int)dataOffset, (int)size));
    }
    // The C++ reader sorts the names and reports the first equal pair. That is the smallest
    // name in byte order that two entries have.
    if (duplicate != null) {
      throw Bad("the bundle is malformed: two entries have the name " + Quote(DecodeName(duplicate)));
    }
    // Entries can share one data block, and each entry gets its own copy. The sum of the
    // copies can thus be much larger than the bundle. This limit also keeps each array
    // below the maximum length of a .NET array.
    if (total > (ulong)Array.MaxLength) {
      throw Bad(Invariant($"the arrays of the bundle have {total} bytes in total, but the C# side reads at most 2 GB of array data ({Array.MaxLength} bytes)"));
    }

    // Pass 2: copy each data block to a new typed array.
    var entries = new List<BundleEntry>(pending.Count);
    foreach (var item in pending) {
      Array data = ReadBlock(item.DType, bytes.Slice(item.Offset, item.Size));
      entries.Add(new BundleEntry(item.Name, item.NameBytes, item.DType, item.Rows, item.Cols, data));
    }
    return entries;
  }

  // Returns the UTF-8 bytes of a name. Returns null if the text is not valid UTF-16: such
  // a text has no UTF-8 form.
  internal static byte[]? EncodeName(string name) {
    try {
      return StrictUtf8.GetBytes(name);
    } catch (EncoderFallbackException) {
      return null;
    }
  }

  // Converts name bytes to a string without loss. The format does not require valid UTF-8
  // in a name. Each byte that does not start a valid UTF-8 sequence becomes the char
  // U+DC00 + byte, and the conversion continues with the next byte. No valid sequence gives
  // such a char, so two different names never give the same string. Python calls this
  // convention "surrogateescape".
  internal static string DecodeName(ReadOnlySpan<byte> bytes) {
    // A sequence of n bytes gives n chars or fewer.
    Span<char> chars =
        bytes.Length <= MaxNameLength ? stackalloc char[MaxNameLength] : new char[bytes.Length];
    int length = 0;
    while (!bytes.IsEmpty) {
      if (Rune.DecodeFromUtf8(bytes, out Rune rune, out int consumed) == OperationStatus.Done) {
        length += rune.EncodeToUtf16(chars.Slice(length));
        bytes = bytes.Slice(consumed);
      } else {
        chars[length++] = (char)(0xDC00 + bytes[0]);
        bytes = bytes.Slice(1);
      }
    }
    return new string(chars.Slice(0, length));
  }

  // Returns a name for an error message. '?' replaces each char that is one half of a
  // surrogate pair without the other half. In a name that Parse reads, such a char is a
  // byte that is not valid UTF-8. The C++ side shows the same byte as '?'.
  internal static string Display(string name) {
    StringBuilder? text = null;
    for (int i = 0; i < name.Length; i++) {
      if (char.IsHighSurrogate(name[i]) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1])) {
        // The two chars are a complete pair.
        i++;
      } else if (char.IsSurrogate(name[i])) {
        text ??= new StringBuilder(name);
        text[i] = '?';
      }
    }
    return text == null ? name : text.ToString();
  }

  internal static string Quote(string name) {
    return "\"" + Display(name) + "\"";
  }

  internal static string Shape(ulong rows, ulong cols) {
    return Invariant($"{rows} x {cols}");
  }

  internal static GspException Bad(string message) {
    return new GspException(GspStatus.BadInput, message);
  }

  // Returns the error for entry `index`. `name` is empty if the name is not known.
  private static GspException BadEntry(int index, ReadOnlySpan<byte> name, string problem) {
    string label = name.IsEmpty ? "" : " (" + Quote(DecodeName(name)) + ")";
    return Bad(Invariant($"the bundle is malformed: entry {index}{label} {problem}"));
  }

  // Returns the element size in bytes. Returns 0 if the dtype is not in the SPEC table.
  private static ulong ElementSizeOrZero(uint dtype) {
    switch ((DType)dtype) {
      case DType.F64:
      case DType.I64:
        return 8;
      case DType.I32:
      case DType.F32:
        return 4;
      case DType.U8:
        return 1;
      default:
        return 0;
    }
  }

  // Computes rows * cols * element size. Returns false if the result overflows 64 bits.
  private static bool TryDataSize(ulong rows, ulong cols, ulong element, out ulong size) {
    size = 0;
    if (cols != 0 && rows > ulong.MaxValue / cols) {
      return false;
    }
    ulong count = rows * cols;
    if (count > ulong.MaxValue / element) {
      return false;
    }
    size = count * element;
    return true;
  }

  // The size of the data block of an entry in bytes.
  private static ulong DataSize(BundleEntry entry) {
    return (ulong)entry.Data.Length * ElementSizeOrZero((uint)entry.DType);
  }

  // Adds two sizes. Returns the largest value if the sum overflows 64 bits.
  private static ulong AddSizes(ulong a, ulong b) {
    return a > ulong.MaxValue - b ? ulong.MaxValue : a + b;
  }

  private static ulong Align8(ulong n) {
    return (n + 7) & ~7UL;
  }

  private static uint ReadU32(ReadOnlySpan<byte> bytes, int offset) {
    return BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset));
  }

  private static ulong ReadU64(ReadOnlySpan<byte> bytes, int offset) {
    return BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset));
  }

  // Copies one data block to a new array of the dtype. The copy has no condition for the
  // alignment of the block.
  private static Array ReadBlock(DType dtype, ReadOnlySpan<byte> block) {
    switch (dtype) {
      case DType.F64:
        return ReadBlock<double>(block);
      case DType.I32:
        return ReadBlock<int>(block);
      case DType.U8:
        return ReadBlock<byte>(block);
      case DType.I64:
        return ReadBlock<long>(block);
      default:
        return ReadBlock<float>(block);
    }
  }

  private static T[] ReadBlock<T>(ReadOnlySpan<byte> block) where T : unmanaged {
    if (block.IsEmpty) {
      return Array.Empty<T>();
    }
    T[] values = new T[block.Length / Unsafe.SizeOf<T>()];
    block.CopyTo(MemoryMarshal.AsBytes(values.AsSpan()));
    return values;
  }

  // The data blocks are copied as raw memory, so the platform must be little-endian.
  private static void RequireLittleEndian() {
    if (!BitConverter.IsLittleEndian) {
      throw new PlatformNotSupportedException(
          "The bundle format is little-endian. The C# core reads and writes it directly, so it needs a little-endian platform.");
    }
  }
}
