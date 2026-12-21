#nullable enable
// GeoSharPlus core: the case files of a cases folder.
using System;
using System.Collections.Generic;
using System.IO;

namespace Gsp;

// One case file of a cases folder.
internal sealed class LoadedCase {
  public LoadedCase(string relativePath, CaseFile? caseFile, string? problem) {
    RelativePath = relativePath;
    Case = caseFile;
    Problem = problem;
  }

  // The path of the file, relative to the cases folder, with '/' between the parts.
  public string RelativePath { get; }

  // The case. It is null if the file is malformed.
  public CaseFile? Case { get; }

  // The reason why the file is malformed. It is null for a valid file.
  public string? Problem { get; }
}

internal static class CaseFolder {
  // Returns the path of each *.gspb file in the folder and its subfolders. Each path is
  // relative to the folder and has '/' between the parts. The order is ordinal, so it is
  // the same on each platform. A folder that does not exist has no files.
  public static IReadOnlyList<string> Find(string casesDir) {
    ArgumentNullException.ThrowIfNull(casesDir);
    var paths = new List<string>();
    if (!Directory.Exists(casesDir)) {
      return paths;
    }
    foreach (string file in Directory.EnumerateFiles(casesDir, "*", SearchOption.AllDirectories)) {
      // The comparison is exact, so each platform finds the same files.
      if (file.EndsWith(CaseFile.Extension, StringComparison.Ordinal)) {
        paths.Add(Path.GetRelativePath(casesDir, file).Replace(Path.DirectorySeparatorChar, '/'));
      }
    }
    paths.Sort(StringComparer.Ordinal);
    return paths;
  }

  // Loads each case file that Find returns, in the same order. A file is malformed if it is
  // not a valid bundle, is not a valid case, or is not at "<function name>/<case name>.gspb".
  public static IReadOnlyList<LoadedCase> Load(string casesDir) {
    var cases = new List<LoadedCase>();
    foreach (string relativePath in Find(casesDir)) {
      cases.Add(LoadOne(casesDir, relativePath));
    }
    return cases;
  }

  private static LoadedCase LoadOne(string casesDir, string relativePath) {
    byte[] bytes;
    try {
      bytes = File.ReadAllBytes(Path.Combine(casesDir, relativePath));
    } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
      return new LoadedCase(relativePath, null, "the file is not readable: " + e.Message);
    }

    Bundle bundle;
    try {
      bundle = Bundle.Parse(bytes);
    } catch (GspException e) when (e.Status == GspStatus.BadInput) {
      return new LoadedCase(relativePath, null, "the file is not a valid bundle: " + e.Message);
    }

    CaseFile caseFile;
    try {
      caseFile = CaseFile.FromBundle(bundle);
    } catch (GspException e) when (e.Status == GspStatus.BadInput) {
      return new LoadedCase(relativePath, null, e.Message);
    }

    // The file must be in the folder of its function: "<function name>/<case name>.gspb".
    string folder = caseFile.Function + "/";
    string fileName = relativePath[(relativePath.LastIndexOf('/') + 1)..];
    if (relativePath != folder + fileName || fileName.Length == CaseFile.Extension.Length) {
      string caseName = fileName.Length == CaseFile.Extension.Length ? "<case name>" + fileName : fileName;
      return new LoadedCase(
          relativePath, null,
          $"the case is for the function {CaseText.Quote(caseFile.Function)}, so the file " +
          $"must be at {CaseText.Quote(folder + caseName)}");
    }
    return new LoadedCase(relativePath, caseFile, null);
  }
}
