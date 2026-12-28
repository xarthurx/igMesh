#nullable enable
// GeoSharPlus core: changed input bundles used by the generic checks.
using System;
using System.Collections.Generic;
using System.Globalization;
using static System.FormattableString;

namespace Gsp;

// One changed input. Input is null for the change "no input bundle": the call sends 0 bytes.
internal readonly record struct InputMutation(
    string Description, Bundle? Input, bool MustBeBadInput = false) {
  public byte[] ToBytes() => Input is null ? Array.Empty<byte>() : Input.ToBytes();
}

internal readonly record struct InputValuePolicy(
    DType DType, bool Optional, bool Scalar, bool MinimumExclusive,
    long? MinimumInteger, long? MaximumInteger,
    double? MinimumFloat, double? MaximumFloat, long? IndexNone = null);

internal static class InputMutations {
  public const string NoInputBundle = "no input bundle";

  // Returns one copy of the input. In each multi-row f64 or f32 array, every seventh value
  // from index 3 moves by one ULP. Other values and arrays keep their value and order.
  public static Bundle OneUlpChange(
      Bundle input, IReadOnlyDictionary<string, InputValuePolicy>? policies = null) {
    ArgumentNullException.ThrowIfNull(input);
    var changed = new Bundle();
    foreach (BundleEntry entry in input.Entries) {
      Array data = (Array)entry.Data.Clone();
      if (entry.Rows > 1) {
        InputValuePolicy? range = null;
        if (policies is not null && policies.TryGetValue(entry.Name, out InputValuePolicy found)) {
          if (found.DType != entry.DType) {
            throw new InvalidOperationException(
                $"The declared range for array {CaseText.Quote(entry.Name)} has the type " +
                $"{Bundle.DTypeName(found.DType)}, but the input has type " +
                $"{Bundle.DTypeName(entry.DType)}.");
          }
          range = found;
        }
        if (entry.DType == DType.F64) {
          ChangeDoubles((double[])data, range);
        } else if (entry.DType == DType.F32) {
          ChangeFloats((float[])data, range);
        }
      }
      changed.AddEntry(entry.Name, entry.DType, data, entry.Rows, entry.Cols);
    }
    return changed;
  }

  // Returns the changed inputs for one input bundle. The list depends only on the bundle,
  // and its order is fixed. Each change replaces one entry. The other entries stay as they
  // are, in the same order. A change never writes to an array of the input bundle.
  // Add each new change kind that needs no signature to core/cpp/tools/case_replay.cpp.
  public static IReadOnlyList<InputMutation> For(
      Bundle input, IReadOnlyDictionary<string, InputValuePolicy>? policies = null) {
    ArgumentNullException.ThrowIfNull(input);
    var entries = new List<BundleEntry>(input.Entries);
    var mutations = new List<InputMutation> { new(NoInputBundle, null) };
    for (int index = 0; index < entries.Count; index++) {
      AddEntryMutations(mutations, entries, index, policies);
    }
    AddMissingOptionalScalars(mutations, input, entries, policies);
    return mutations;
  }

  private static void AddMissingOptionalScalars(
      List<InputMutation> mutations, Bundle input, List<BundleEntry> entries,
      IReadOnlyDictionary<string, InputValuePolicy>? policies) {
    if (policies is null) {
      return;
    }
    foreach (KeyValuePair<string, InputValuePolicy> item in policies) {
      InputValuePolicy range = item.Value;
      if (input.Has(item.Key) || !range.Optional || !range.Scalar) {
        continue;
      }

      byte[] nameBytes = BundleFormat.EncodeName(item.Key)
          ?? throw new InvalidOperationException($"The signature name {CaseText.Quote(item.Key)} is not valid UTF-8.");
      var entry = new BundleEntry(item.Key, nameBytes, range.DType, 1, 1,
                                  Bundle.CreateArray(range.DType, 1));
      void Add(string description, DType changedType, Array? data, ulong rows,
               bool mustBeBadInput = false) {
        var bundle = new Bundle();
        foreach (BundleEntry existing in entries) {
          bundle.AddEntry(existing.Name, existing.DType, existing.Data, existing.Rows, existing.Cols);
        }
        if (data is not null) {
          bundle.AddEntry(item.Key, changedType, data, rows, 1);
        }
        mutations.Add(new InputMutation(
            CaseText.Quote(item.Key) + ": " + description, bundle, mustBeBadInput));
      }
      AddRangeMutations(mutations, entry, Add, range);
    }
  }

  private static void ChangeDoubles(double[] values, InputValuePolicy? range) {
    for (long index = 3; index < values.Length; index += 7) {
      double original = values[(int)index];
      if (!double.IsFinite(original)) {
        continue;
      }
      double next = Math.BitIncrement(original);
      if (!IsFiniteAndInRange(next, range)) {
        next = Math.BitDecrement(original);
        if (!IsFiniteAndInRange(next, range)) {
          continue;
        }
      }
      values[(int)index] = next;
    }
  }

  private static void ChangeFloats(float[] values, InputValuePolicy? range) {
    for (long index = 3; index < values.Length; index += 7) {
      float original = values[(int)index];
      if (!float.IsFinite(original)) {
        continue;
      }
      float next = MathF.BitIncrement(original);
      if (!IsFiniteAndInRange(next, range)) {
        next = MathF.BitDecrement(original);
        if (!IsFiniteAndInRange(next, range)) {
          continue;
        }
      }
      values[(int)index] = next;
    }
  }

  private static bool IsFiniteAndInRange(double value, InputValuePolicy? range) {
    if (!double.IsFinite(value)) {
      return false;
    }
    if (range is not { } bounds) {
      return true;
    }
    if (bounds.MinimumFloat is { } minimum &&
        (bounds.MinimumExclusive ? value <= minimum : value < minimum)) {
      return false;
    }
    return bounds.MaximumFloat is not { } maximum || value <= maximum;
  }

  private static void AddEntryMutations(
      List<InputMutation> mutations, List<BundleEntry> entries, int index,
      IReadOnlyDictionary<string, InputValuePolicy>? policies) {
    BundleEntry entry = entries[index];
    string typeName = Bundle.DTypeName(entry.DType);
    int length = entry.Data.Length;

    // Adds one change. A null array removes the entry.
    void Add(string description, DType dtype, Array? data, ulong rows,
             bool mustBeBadInput = false) {
      var bundle = new Bundle();
      for (int i = 0; i < entries.Count; i++) {
        BundleEntry other = entries[i];
        if (i != index) {
          bundle.AddEntry(other.Name, other.DType, other.Data, other.Rows, other.Cols);
        } else if (data is not null) {
          bundle.AddEntry(entry.Name, dtype, data, rows, entry.Cols);
        }
      }
      mutations.Add(new InputMutation(
          CaseText.Quote(entry.Name) + ": " + description, bundle, mustBeBadInput));
    }

    InputValuePolicy? policy = null;
    if (policies is not null && policies.TryGetValue(entry.Name, out InputValuePolicy found)) {
      policy = found;
    }

    void AddValues<T>(string description, Action<T[]> change, bool mustBeBadInput = false) {
      var copy = (T[])entry.Data.Clone();
      change(copy);
      Add(description, entry.DType, copy, entry.Rows, mustBeBadInput);
    }

    int invalidI32Index = policy is { IndexNone: long none } && none == -1 ? -2 : -1;
    bool hasIndexNone = policy?.IndexNone is not null;

    Add("the entry is removed", entry.DType, null, 0);
    Add("the array has 0 rows", entry.DType, Bundle.CreateArray(entry.DType, 0), 0);
    if (entry.Rows >= 2) {
      ulong half = entry.Rows / 2;
      int count = checked((int)(half * entry.Cols));
      Array firstRows = Bundle.CreateArray(entry.DType, count);
      Array.Copy(entry.Data, firstRows, count);
      Add(Invariant($"the array has only the first {half} of its {entry.Rows} rows"),
          entry.DType, firstRows, half);
    }
    DType otherType = entry.DType == DType.F64 ? DType.I32 : DType.F64;
    Add($"the type is {Bundle.DTypeName(otherType)} in place of {typeName}, and all values are 0",
        otherType, Bundle.CreateArray(otherType, length), entry.Rows);

    if (entry.DType == DType.I32 && length > 1) {
      AddValues<int>($"all values are {invalidI32Index}",
                     v => Array.Fill(v, invalidI32Index), hasIndexNone);
      AddValues<int>("all values are 2147483647", v => Array.Fill(v, int.MaxValue));
      AddValues<int>($"the first value is {invalidI32Index}",
                     v => v[0] = invalidI32Index, hasIndexNone);
      AddValues<int>("the first value is 2147483647", v => v[0] = int.MaxValue);
      AddValues<int>($"the last value is {invalidI32Index}",
                     v => v[^1] = invalidI32Index, hasIndexNone);
      AddValues<int>("the last value is 2147483647", v => v[^1] = int.MaxValue);
      AddValues<int>("each value is 1 larger", v => {
        for (int i = 0; i < v.Length; i++) {
          v[i] = unchecked(v[i] + 1);
        }
      });
    } else if (entry.DType == DType.I32 && length == 1) {
      // A scalar can be a size. The value 2147483647 can cause a very large allocation.
      AddValues<int>($"the value is {invalidI32Index}",
                     v => v[0] = invalidI32Index, hasIndexNone);
      AddValues<int>("the value is 0", v => v[0] = 0);
      AddValues<int>("the value is 1 larger", v => v[0] = unchecked(v[0] + 1));
    } else if (entry.DType == DType.I64 && length > 0 &&
               policy is { IndexNone: long indexNone }) {
      long invalidIndex = indexNone == -1 ? -2 : -1;
      AddValues<long>($"the first value is {invalidIndex} in place of none {indexNone}",
                      v => v[0] = invalidIndex, mustBeBadInput: true);
    } else if (entry.DType == DType.F64 && length >= 1) {
      AddValues<double>("all values are NaN", v => Array.Fill(v, double.NaN));
      AddValues<double>("all values are +Infinity", v => Array.Fill(v, double.PositiveInfinity));
      AddValues<double>("all values are 0", v => Array.Fill(v, 0.0));
      AddValues<double>("the first value is NaN", v => v[0] = double.NaN);
    } else if (entry.DType == DType.F32 && length >= 1) {
      AddValues<float>("all values are NaN", v => Array.Fill(v, float.NaN));
      AddValues<float>("all values are +Infinity", v => Array.Fill(v, float.PositiveInfinity));
      AddValues<float>("all values are 0", v => Array.Fill(v, 0.0f));
      AddValues<float>("the first value is NaN", v => v[0] = float.NaN);
    }

    if (length > 0 && policy is { } valuePolicy && entry.DType == valuePolicy.DType) {
      AddRangeMutations(mutations, entry, Add, valuePolicy);
    }
  }

  private static void AddRangeMutations(
      List<InputMutation> mutations, BundleEntry entry,
      Action<string, DType, Array?, ulong, bool> add, InputValuePolicy range) {
    switch (entry.DType) {
      case DType.I32: {
          int[] values = (int[])entry.Data;
          if (range.MinimumInteger is long minimum && TryBelowInteger(
                  minimum, int.MinValue, int.MaxValue, out int below)) {
            AddFirst(values, below,
                     $"first value is {below} below the declared minimum {minimum}");
          }
          if (range.MaximumInteger is long maximum && TryAboveInteger(
                  maximum, int.MinValue, int.MaxValue, out int above)) {
            AddFirst(values, above,
                     $"first value is {above} above the declared maximum {maximum}");
          }
          break;

          void AddFirst(int[] source, int value, string description) {
            int[] changed = (int[])source.Clone();
            changed[0] = value;
            add(description, entry.DType, changed, entry.Rows, true);
          }
        }
      case DType.I64: {
          long[] values = (long[])entry.Data;
          if (range.MinimumInteger is long minimum && TryBelowInteger(
                  minimum, long.MinValue, long.MaxValue, out long below)) {
            AddFirst(values, below,
                     $"first value is {below} below the declared minimum {minimum}");
          }
          if (range.MaximumInteger is long maximum && TryAboveInteger(
                  maximum, long.MinValue, long.MaxValue, out long above)) {
            AddFirst(values, above,
                     $"first value is {above} above the declared maximum {maximum}");
          }
          break;

          void AddFirst(long[] source, long value, string description) {
            long[] changed = (long[])source.Clone();
            changed[0] = value;
            add(description, entry.DType, changed, entry.Rows, true);
          }
        }
      case DType.U8: {
          byte[] values = (byte[])entry.Data;
          if (range.MinimumInteger is long minimum && TryBelowInteger(
                  minimum, byte.MinValue, byte.MaxValue, out byte below)) {
            AddFirst(values, below,
                     $"first value is {below} below the declared minimum {minimum}");
          }
          if (range.MaximumInteger is long maximum && TryAboveInteger(
                  maximum, byte.MinValue, byte.MaxValue, out byte above)) {
            AddFirst(values, above,
                     $"first value is {above} above the declared maximum {maximum}");
          }
          break;

          void AddFirst(byte[] source, byte value, string description) {
            byte[] changed = (byte[])source.Clone();
            changed[0] = value;
            add(description, entry.DType, changed, entry.Rows, true);
          }
        }
      case DType.F32: {
          float[] values = (float[])entry.Data;
          if (range.MinimumFloat is double minimum && TryBelowFloat(minimum,
                                                               out float below)) {
            AddFirst(values, below,
                     $"first value is {Number(below)} below the declared minimum {Number(minimum)}");
          }
          if (range.MaximumFloat is double maximum && TryAboveFloat(maximum, out float above)) {
            AddFirst(values, above,
                     $"first value is {Number(above)} above the declared maximum {Number(maximum)}");
          }
          break;

          void AddFirst(float[] source, float value, string description) {
            float[] changed = (float[])source.Clone();
            changed[0] = value;
            add(description, entry.DType, changed, entry.Rows, true);
          }
        }
      case DType.F64: {
          double[] values = (double[])entry.Data;
          if (range.MinimumFloat is double minimum && TryBelowFloat64(minimum,
                                                                out double below)) {
            AddFirst(values, below,
                     $"first value is {Number(below)} below the declared minimum {Number(minimum)}");
          }
          if (range.MaximumFloat is double maximum && double.IsFinite(maximum)) {
            double above = Math.BitIncrement(maximum);
            if (double.IsFinite(above) && above > maximum) {
              AddFirst(values, above,
                       $"first value is {Number(above)} above the declared maximum {Number(maximum)}");
            }
          }
          break;

          void AddFirst(double[] source, double value, string description) {
            double[] changed = (double[])source.Clone();
            changed[0] = value;
            add(description, entry.DType, changed, entry.Rows, true);
          }
        }
    }
  }

  private static bool TryBelowInteger<T>(long bound, long typeMinimum, long typeMaximum,
                                         out T result) where T : struct, IConvertible {
    result = default;
    if (bound <= typeMinimum) {
      return false;
    }
    long candidate = bound - 1;
    if (candidate < typeMinimum || candidate > typeMaximum) {
      return false;
    }
    result = (T)Convert.ChangeType(candidate, typeof(T), CultureInfo.InvariantCulture);
    return true;
  }

  private static bool TryAboveInteger<T>(long bound, long typeMinimum, long typeMaximum,
                                         out T result) where T : struct, IConvertible {
    result = default;
    if (bound >= typeMaximum) {
      return false;
    }
    long candidate = bound + 1;
    if (candidate < typeMinimum || candidate > typeMaximum) {
      return false;
    }
    result = (T)Convert.ChangeType(candidate, typeof(T), CultureInfo.InvariantCulture);
    return true;
  }

  private static bool TryBelowFloat(double bound, out float result) {
    result = 0;
    if (!double.IsFinite(bound)) {
      return false;
    }
    float candidate = (float)bound;
    if ((double)candidate >= bound) {
      candidate = MathF.BitDecrement(candidate);
    }
    if (!float.IsFinite(candidate) || (double)candidate >= bound) {
      return false;
    }
    result = candidate;
    return true;
  }

  private static bool TryAboveFloat(double bound, out float result) {
    result = 0;
    if (!double.IsFinite(bound)) {
      return false;
    }
    float candidate = (float)bound;
    if ((double)candidate <= bound) {
      candidate = MathF.BitIncrement(candidate);
    }
    if (!float.IsFinite(candidate) || (double)candidate <= bound) {
      return false;
    }
    result = candidate;
    return true;
  }

  private static bool TryBelowFloat64(double bound, out double result) {
    result = 0;
    if (!double.IsFinite(bound)) {
      return false;
    }
    double candidate = Math.BitDecrement(bound);
    if (!double.IsFinite(candidate) || candidate >= bound) {
      return false;
    }
    result = candidate;
    return true;
  }

  private static string Number(double value) =>
      value.ToString("R", CultureInfo.InvariantCulture);
}
