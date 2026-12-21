#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using Xunit;

namespace Gsp;

// The five generic tests of a plugin. They run for each native function, from the case files
// of the cases folder. GenericChecks has the checks. A project gets this class if it sets
// GspTesting to true.
public class GspGenericTests {
  private const string CasesVariable = "GSP_CASES_DIR";
  private const string TimeoutVariable = "GSP_FUZZ_TIMEOUT_SECONDS";
  private const string CasesMetadata = "GspCasesDir";

  [Fact]
  public void Replay() {
    SkipIfTheRunRecords();
    FailIfNeeded(nameof(Replay), GenericChecks.Replay(
        CasesDirectory(), NativeAccess.Real, TracePath(nameof(Replay))));
  }

  [Fact]
  public void EachFunctionHasACase() {
    SkipIfTheRunRecords();
    FailIfNeeded(nameof(EachFunctionHasACase),
                 GenericChecks.EachFunctionHasACase(
                     CasesDirectory(), NativeAccess.Real, TracePath(nameof(EachFunctionHasACase))));
  }

  [Fact]
  public void ThreadsGiveTheSameOutput() {
    SkipIfTheRunRecords();
    FailIfNeeded(nameof(ThreadsGiveTheSameOutput),
                 GenericChecks.ThreadsGiveTheSameOutput(
                     CasesDirectory(), NativeAccess.Real,
                     tracePath: TracePath(nameof(ThreadsGiveTheSameOutput))));
  }

  [Fact]
  public void BadInputDoesNotCrash() {
    SkipIfTheRunRecords();
    FailIfNeeded(nameof(BadInputDoesNotCrash),
                 GenericChecks.BadInputDoesNotCrash(
                     CasesDirectory(), NativeAccess.Real, TimeLimit(),
                     TracePath(nameof(BadInputDoesNotCrash))));
  }

  [Fact]
  public void SmallInputChangesGiveSmallOutputChanges() {
    SkipIfTheRunRecords();
    FailIfNeeded(nameof(SmallInputChangesGiveSmallOutputChanges),
                 GenericChecks.SmallInputChangesGiveSmallOutputChanges(
                     CasesDirectory(), NativeAccess.Real,
                     TracePath(nameof(SmallInputChangesGiveSmallOutputChanges))));
  }

  // A run with GSP_RECORD_DIR writes case files while the tests run. The generic tests
  // would read a cases folder that is not complete, so that run skips them. The next run
  // without the variable replays the case files. "gsp.py check" does not start if the
  // variable is set, so the acceptance command always runs these tests.
  private static void SkipIfTheRunRecords() {
    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(GspCase.RecordDirVariable))) {
      Assert.Skip($"{GspCase.RecordDirVariable} is set, so this run records case files. " +
                  "Run the tests again without the variable to replay them.");
    }
  }

  private static string CasesDirectory() {
    string? environmentPath = Environment.GetEnvironmentVariable(CasesVariable);
    if (environmentPath is not null) {
      if (!Path.IsPathFullyQualified(environmentPath)) {
        throw new InvalidOperationException(
            $"{CasesVariable} must be an absolute path, but it is {CaseText.Quote(environmentPath)}.");
      }
      return environmentPath;
    }

    foreach (AssemblyMetadataAttribute attribute in
             typeof(GspGenericTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()) {
      if (attribute.Key != CasesMetadata) {
        continue;
      }
      if (!string.IsNullOrEmpty(attribute.Value) && Path.IsPathFullyQualified(attribute.Value)) {
        return attribute.Value;
      }
      throw new InvalidOperationException(
          $"The assembly metadata {CasesMetadata} must contain an absolute cases folder path.");
    }
    throw new InvalidOperationException(
        $"Set {CasesVariable} to an absolute cases folder path or set the {CasesMetadata} assembly metadata.");
  }

  private static string TracePath(string check) =>
      Path.Combine(AppContext.BaseDirectory, $"gsp-last-call-{check}.txt");

  private static TimeSpan TimeLimit() {
    string? value = Environment.GetEnvironmentVariable(TimeoutVariable);
    if (value is null) {
      return TimeSpan.FromSeconds(30);
    }
    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ||
        !double.IsFinite(seconds) || seconds <= 0 || seconds > TimeSpan.MaxValue.TotalSeconds) {
      throw new InvalidOperationException(
          $"{TimeoutVariable} must be a positive number of seconds, but it is {CaseText.Quote(value)}.");
    }
    return TimeSpan.FromSeconds(seconds);
  }

  private static void FailIfNeeded(string check, System.Collections.Generic.IReadOnlyList<string> failures) {
    if (failures.Count == 0) {
      return;
    }
    Assert.Fail($"{check} found {failures.Count} failure(s):\n" +
                string.Join("\n", failures));
  }
}
