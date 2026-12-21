#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Gsp;

// The generic checks that run for each native function of a plugin.
internal static class GenericChecks {
  // Calls each success or error case three times. Each call is traced before it starts.
  public static IReadOnlyList<string> Replay(string casesDir, NativeAccess native,
                                              string? tracePath = null) {
    ArgumentNullException.ThrowIfNull(casesDir);
    ArgumentNullException.ThrowIfNull(native);
    using var trace = MakeTrace(tracePath, nameof(Replay));
    var failures = new List<string>();
    var caches = new CacheClearer(native);
    IReadOnlyList<LoadedCase> cases = CaseFolder.Load(casesDir);
    foreach (LoadedCase loaded in cases) {
      if (loaded.Case is null) {
        failures.Add($"{loaded.RelativePath}: {loaded.Problem ?? "the case is malformed"}");
        continue;
      }
      caches.Clear(trace, loaded.RelativePath, "first call starts with empty caches");
      ReplayOne(loaded, native, failures, loaded.RelativePath, "first", trace);
    }
    caches.Clear(trace, "<all cases>", "before second pass");
    foreach (LoadedCase loaded in cases) {
      ReplayOne(loaded, native, failures,
                $"{loaded.RelativePath}, second call (file order, caches not cleared)",
                "second", trace);
    }
    caches.Clear(trace, "<all cases>", "before third pass");
    for (int i = cases.Count - 1; i >= 0; i--) {
      ReplayOne(cases[i], native, failures,
                $"{cases[i].RelativePath}, third call (opposite order, caches not cleared)",
                "third", trace);
    }
    caches.Report(failures);
    return failures;
  }

  private static void ReplayOne(LoadedCase loaded, NativeAccess native, List<string> failures,
                                string label, string pass, CallTrace? trace) {
    if (loaded.Case is not { } testCase) {
      return;
    }

    NativeResult result = Call(native, testCase.Function, testCase.Input.ToBytes(), trace,
                               loaded.RelativePath, pass);
    if (testCase.Error is { } expectedError) {
      if (result.Output is not null) {
        failures.Add($"{label}: expected an error containing \"{expectedError}\", but the call returned a result");
      } else if (result.Status == 2) {
        failures.Add($"{label}: the call returned status 2 (UnknownFunction): {result.Message}");
      } else if (result.Fault is not null) {
        failures.Add($"{label}: {result.Fault}");
      } else if (result.Status is < 1 or > 4) {
        failures.Add($"{label}: expected status 1 to 4, but got {CaseText.Status(result.Status)}");
      } else if (!(result.Message ?? "").Contains(expectedError, StringComparison.Ordinal)) {
        failures.Add($"{label}: the error message does not contain \"{expectedError}\": {CaseText.Quote(result.Message ?? "")}");
      }
      return;
    }

    if (result.Output is null) {
      failures.Add($"{label}: expected status 0 and a result, but {result.Describe()}");
      return;
    }
    foreach (string difference in BundleComparer.Compare(
                 testCase.Output!, result.Output, testCase.Rtol, testCase.Atol, testCase.Loose)) {
      failures.Add($"{label}: {difference}");
    }
  }

  // Each registered non-core function needs a success case. A case for an unknown function
  // is also a failure.
  public static IReadOnlyList<string> EachFunctionHasACase(string casesDir, NativeAccess native,
                                                            string? tracePath = null) {
    ArgumentNullException.ThrowIfNull(casesDir);
    ArgumentNullException.ThrowIfNull(native);
    using var trace = MakeTrace(tracePath, nameof(EachFunctionHasACase));
    var failures = new List<string>();
    var registered = new HashSet<string>(
        Functions(native, trace, "<function list>", "read registered functions"),
        StringComparer.Ordinal);
    var successCases = new HashSet<string>(StringComparer.Ordinal);

    foreach (LoadedCase loaded in CaseFolder.Load(casesDir)) {
      if (loaded.Case is not { } testCase) {
        failures.Add($"{loaded.RelativePath}: {loaded.Problem ?? "the case is malformed"}");
        continue;
      }
      if (!registered.Contains(testCase.Function)) {
        failures.Add($"{loaded.RelativePath}: case function {CaseText.Quote(testCase.Function)} is not registered");
      } else if (!testCase.IsErrorCase) {
        successCases.Add(testCase.Function);
      }
    }

    foreach (string function in registered.OrderBy(static name => name, StringComparer.Ordinal)) {
      if (function.StartsWith("gsp.", StringComparison.Ordinal) || successCases.Contains(function)) {
        continue;
      }
      failures.Add($"function {CaseText.Quote(function)} has no success case. Record one with GspCase.Call in a test, then run GSP_RECORD_DIR=\"$PWD/tests/cases\" dotnet test tests");
    }
    return failures;
  }

  // Calls each success case once, then calls it from many threads. Every output, including
  // warnings, must equal the reference output.
  public static IReadOnlyList<string> ThreadsGiveTheSameOutput(
      string casesDir, NativeAccess native, int threadCount = 8, int callsPerThread = 25,
      string? tracePath = null) {
    ArgumentNullException.ThrowIfNull(casesDir);
    ArgumentNullException.ThrowIfNull(native);
    if (threadCount < 1) {
      throw new ArgumentOutOfRangeException(nameof(threadCount), "The thread count must be 1 or more.");
    }
    if (callsPerThread < 1) {
      throw new ArgumentOutOfRangeException(nameof(callsPerThread), "The call count must be 1 or more.");
    }

    using var trace = MakeTrace(tracePath, nameof(ThreadsGiveTheSameOutput));
    var failures = new List<string>();
    var caches = new CacheClearer(native);
    foreach (LoadedCase loaded in CaseFolder.Load(casesDir)) {
      if (loaded.Case is not { IsErrorCase: false } testCase) {
        continue;
      }

      NativeResult reference = Call(native, testCase.Function, testCase.Input.ToBytes(), trace,
                                    loaded.RelativePath, "reference");
      if (reference.Output is not { } referenceOutput) {
        failures.Add($"{loaded.RelativePath}: reference call failed: {reference.Describe()}");
        continue;
      }
      caches.Clear(trace, loaded.RelativePath, "before worker threads");

      var results = new ConcurrentBag<(int Thread, int Call, NativeResult Result)>();
      using var barrier = new Barrier(threadCount);
      Task[] tasks = new Task[threadCount];
      for (int thread = 0; thread < threadCount; thread++) {
        int threadIndex = thread;
        tasks[thread] = Task.Factory.StartNew(() => {
          barrier.SignalAndWait();
          byte[] input = testCase.Input.ToBytes();
          for (int call = 0; call < callsPerThread; call++) {
            results.Add((threadIndex, call,
                         Call(native, testCase.Function, input, trace, loaded.RelativePath,
                              "worker", threadIndex + 1)));
          }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
      }
      Task.WaitAll(tasks);

      var details = new List<string>();
      int differentCalls = 0;
      foreach (var item in results.OrderBy(static item => item.Thread).ThenBy(static item => item.Call)) {
        IReadOnlyList<string> differences = item.Result.Output is { } actual
            ? BundleComparer.Compare(referenceOutput, actual, testCase.Rtol, testCase.Atol)
            : new[] { item.Result.Describe() };
        if (differences.Count == 0) {
          continue;
        }
        differentCalls++;
        if (details.Count < 5) {
          details.Add($"{loaded.RelativePath}: thread {item.Thread + 1}, call {item.Call + 1}: {differences[0]}");
        }
      }
      if (differentCalls > 0) {
        failures.AddRange(details);
        failures.Add($"{loaded.RelativePath}: {differentCalls} of {threadCount * callsPerThread} calls differed");
      }
    }
    caches.Report(failures);
    return failures;
  }

  // Sends each malformed input and each representable value outside a declared range. Each
  // call has a time limit because native code can stop or block the test process.
  public static IReadOnlyList<string> BadInputDoesNotCrash(
      string casesDir, NativeAccess native, TimeSpan timeLimit, string tracePath) {
    ArgumentNullException.ThrowIfNull(casesDir);
    ArgumentNullException.ThrowIfNull(native);
    ArgumentNullException.ThrowIfNull(tracePath);
    if (timeLimit <= TimeSpan.Zero) {
      throw new ArgumentOutOfRangeException(nameof(timeLimit), "The time limit must be positive.");
    }

    using var trace = new CallTrace(tracePath, nameof(BadInputDoesNotCrash));
    var failures = new List<string>();
    IReadOnlyList<string> functions = Functions(native, trace, "<function list>",
                                                "read registered functions");
    Dictionary<string, Dictionary<string, InputValuePolicy>> policies =
        ReadInputPolicies(native, functions, trace, failures);
    using var worker = new CallWorker(native);
    foreach (LoadedCase loaded in CaseFolder.Load(casesDir)) {
      if (loaded.Case is not { IsErrorCase: false } testCase) {
        continue;
      }
      policies.TryGetValue(testCase.Function, out Dictionary<string, InputValuePolicy>? functionPolicies);
      foreach (InputMutation mutation in InputMutations.For(testCase.Input, functionPolicies)) {
        using CallTrace.CallScope? scope = trace.Start(
            testCase.Function, loaded.RelativePath, mutation.Description);
        bool returned;
        NativeResult result;
        try {
          returned = worker.TryCall(testCase.Function, mutation.ToBytes(), timeLimit, out result);
        } catch (Exception error) when (!NativeAccess.IsFatalException(error)) {
          scope?.Complete();
          failures.Add($"function {testCase.Function}, case file {loaded.RelativePath}, changed input {mutation.Description}: the call raised {error.GetType().Name}: {error.Message}");
          continue;
        }

        if (!returned) {
          failures.Add($"function {testCase.Function}, case file {loaded.RelativePath}, changed input {mutation.Description}: the call did not return within {timeLimit}; the remaining calls did not run");
          return failures;
        }
        scope?.Complete();
        if (mutation.MustBeBadInput && result.Status != 3) {
          failures.Add($"function {testCase.Function}, case file {loaded.RelativePath}, changed input {mutation.Description}: expected status 3 (BadInput), but {result.Describe()}");
        } else if (result.Fault is not null) {
          failures.Add($"function {testCase.Function}, case file {loaded.RelativePath}, changed input {mutation.Description}: {result.Fault}");
        } else if (result.Output is null && result.Status is < 1 or > 4) {
          failures.Add($"function {testCase.Function}, case file {loaded.RelativePath}, changed input {mutation.Description}: the call returned invalid status {result.Status}");
        }
      }
    }
    return failures;
  }

  // Calls each successful stable case with one ULP changed in each eligible floating-point
  // input array. Each result must stay within the stability tolerance of the recorded output.
  public static IReadOnlyList<string> SmallInputChangesGiveSmallOutputChanges(
      string casesDir, NativeAccess native, string? tracePath = null) {
    ArgumentNullException.ThrowIfNull(casesDir);
    ArgumentNullException.ThrowIfNull(native);
    using var trace = MakeTrace(tracePath, nameof(SmallInputChangesGiveSmallOutputChanges));
    var failures = new List<string>();
    var stableCases = new List<LoadedCase>();
    foreach (LoadedCase loaded in CaseFolder.Load(casesDir)) {
      if (loaded.Case is not { } testCase) {
        failures.Add($"{loaded.RelativePath}: {loaded.Problem ?? "the case is malformed"}");
      } else if (!testCase.IsErrorCase && testCase.IsStable) {
        stableCases.Add(loaded);
      }
    }
    if (stableCases.Count == 0) {
      return failures;
    }

    IReadOnlyList<string> functions = Functions(
        native, trace, "<function list>", "read registered functions");
    var rangeFailures = new List<string>();
    Dictionary<string, Dictionary<string, InputValuePolicy>> policies =
        ReadInputPolicies(native, functions, trace, rangeFailures);
    failures.AddRange(rangeFailures);
    if (rangeFailures.Count > 0) {
      return failures;
    }

    var caches = new CacheClearer(native);
    foreach (LoadedCase loaded in stableCases) {
      CaseFile testCase = loaded.Case!;
      policies.TryGetValue(testCase.Function, out Dictionary<string, InputValuePolicy>? inputPolicies);
      Bundle changedInput = InputMutations.OneUlpChange(testCase.Input, inputPolicies);
      caches.Clear(trace, loaded.RelativePath, "before one-ULP input change");
      NativeResult result = Call(native, testCase.Function, changedInput.ToBytes(), trace,
                                 loaded.RelativePath, "one-ULP input change");
      if (result.Output is not { } changedOutput) {
        failures.Add($"{StabilityContext(testCase, loaded.RelativePath)}: array \"<call>\": " +
                     $"expected status 0 and a result, but {result.Describe()}. " +
                     StabilityRepair);
        continue;
      }

      foreach (string difference in BundleComparer.CompareSmallInputChange(
                   testCase.Output!, changedOutput, testCase.Loose)) {
        failures.Add($"{StabilityContext(testCase, loaded.RelativePath)}: {difference}. " +
                     StabilityRepair);
      }
    }
    caches.Report(failures);
    return failures;
  }

  private const string StabilityRepair =
      "Make the function stable. If this case tests an exact degeneracy on purpose, " +
      "record it with GspCase.Call(..., stable: false) and put the reason in a comment beside the call.";

  private static string StabilityContext(CaseFile testCase, string caseFile) =>
      $"function {testCase.Function}, case file {CaseText.Quote(caseFile)}";

  private static Dictionary<string, Dictionary<string, InputValuePolicy>> ReadInputPolicies(
      NativeAccess native, IReadOnlyList<string> functions, CallTrace? trace,
      List<string> failures) {
    var result = new Dictionary<string, Dictionary<string, InputValuePolicy>>(StringComparer.Ordinal);
    if (!functions.Contains("gsp.describe", StringComparer.Ordinal)) {
      return result;
    }

    NativeResult described = Call(native, "gsp.describe", new Bundle().ToBytes(), trace,
                                  "<input value rules>", "read declared input value rules");
    if (described.Output is not { } output) {
      failures.Add($"gsp.describe did not return signatures for input value checks: {described.Describe()}");
      return result;
    }

    try {
      using JsonDocument document = JsonDocument.Parse(output.GetString("json"));
      foreach (JsonElement function in document.RootElement.GetProperty("functions").EnumerateArray()) {
        string functionName = function.GetProperty("name").GetString() ?? "";
        var inputPolicies = new Dictionary<string, InputValuePolicy>(StringComparer.Ordinal);
        foreach (JsonElement input in function.GetProperty("inputs").EnumerateArray()) {
          JsonElement range = input.TryGetProperty("range", out JsonElement declaredRange)
              ? declaredRange
              : default;
          long? indexNone = input.TryGetProperty("index_none", out JsonElement noneValue)
              ? ReadIntegerBound(noneValue)
              : null;
          if ((range.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) &&
              indexNone is null) {
            continue;
          }
          DType? dtype = ReadDType(input.GetProperty("dtype"));
          if (dtype is null) {
            continue;
          }
          long? minimumInteger = null;
          long? maximumInteger = null;
          double? minimumFloat = null;
          double? maximumFloat = null;
          bool minimumExclusive = false;
          if (range.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined) {
            bool integer = dtype is DType.I32 or DType.I64 or DType.U8;
            minimumInteger = integer ? ReadIntegerBound(range.GetProperty("min")) : null;
            maximumInteger = integer ? ReadIntegerBound(range.GetProperty("max")) : null;
            minimumFloat = integer ? null : ReadFloatBound(range.GetProperty("min"));
            maximumFloat = integer ? null : ReadFloatBound(range.GetProperty("max"));
            minimumExclusive = range.GetProperty("min_exclusive").GetBoolean();
          }
          string name = input.GetProperty("name").GetString() ?? "";
          string kind = input.GetProperty("kind").GetString() ?? "";
          string physicalName = kind == "ragged" ? name + ".values" : name;
          bool optional = input.GetProperty("optional").GetBoolean();
          bool scalar = kind == "scalar";
          inputPolicies.Add(physicalName, new InputValuePolicy(
              dtype.Value, optional, scalar, minimumExclusive,
              minimumInteger, maximumInteger, minimumFloat, maximumFloat, indexNone));
        }
        if (inputPolicies.Count > 0) {
          result.Add(functionName, inputPolicies);
        }
      }
    } catch (Exception error) when (error is JsonException or GspException or InvalidOperationException or KeyNotFoundException) {
      failures.Add($"gsp.describe returned invalid input value rules: {error.Message}");
    }
    return result;
  }

  private static long? ReadIntegerBound(JsonElement value) {
    if (value.ValueKind == JsonValueKind.Null) {
      return null;
    }
    if (!value.TryGetInt64(out long result)) {
      throw new JsonException($"integer bound {value.GetRawText()} is not an i64 value");
    }
    return result;
  }

  private static double? ReadFloatBound(JsonElement value) =>
      value.ValueKind == JsonValueKind.Null ? null : value.GetDouble();

  private static DType? ReadDType(JsonElement value) {
    if (value.ValueKind == JsonValueKind.Null) {
      return null;
    }
    return value.GetString() switch {
      "f64" => DType.F64,
      "f32" => DType.F32,
      "i32" => DType.I32,
      "u8" => DType.U8,
      "i64" => DType.I64,
      _ => throw new JsonException($"input rule dtype {value.GetRawText()} is unknown"),
    };
  }

  private static IReadOnlyList<string> Functions(NativeAccess native, CallTrace? trace,
                                                  string caseFile, string pass) {
    using CallTrace.CallScope? scope = trace?.Start("gsp.list", caseFile, pass);
    IReadOnlyList<string> functions = native.Functions();
    scope?.Complete();
    return functions;
  }

  private static NativeResult Call(NativeAccess native, string function, byte[] input,
                                   CallTrace? trace, string caseFile, string pass,
                                   int thread = 0) {
    using CallTrace.CallScope? scope = trace?.Start(function, caseFile, pass, thread);
    try {
      NativeResult result = native.Call(function, input);
      scope?.Complete();
      return result;
    } catch (Exception error) when (!NativeAccess.IsFatalException(error)) {
      scope?.Complete();
      return NativeResult.Broken(
          NativeResult.NoStatus, $"the call raised {error.GetType().Name}: {error.Message}");
    }
  }

  private static CallTrace? MakeTrace(string? tracePath, string testName) =>
      string.IsNullOrEmpty(tracePath) ? null : new CallTrace(tracePath, testName);

  private sealed class CacheClearer {
    private readonly NativeAccess _native;
    private string? _problem;

    public CacheClearer(NativeAccess native) {
      _native = native;
    }

    public void Clear(CallTrace? trace, string caseFile, string pass) {
      using CallTrace.CallScope? scope = trace?.Start("gsp.clear_caches", caseFile, pass);
      try {
        _native.ClearCaches();
        scope?.Complete();
      } catch (GspException error) when (error.Status == GspStatus.LibraryError) {
        throw;
      } catch (Exception error) when (!NativeAccess.IsFatalException(error)) {
        scope?.Complete();
        _problem ??= $"{error.GetType().Name}: {error.Message}";
      }
    }

    public void Report(List<string> failures) {
      if (_problem is not null) {
        failures.Insert(0, "the caches of the native library were not cleared, because the call of " +
                           $"\"gsp.clear_caches\" failed: {_problem}");
      }
    }
  }
}
