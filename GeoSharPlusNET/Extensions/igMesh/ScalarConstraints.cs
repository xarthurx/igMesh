namespace igMesh.Native {
/// <summary>
/// Checks vertex constraints for a harmonic scalar field before they reach the native solver,
/// which cannot recover from out-of-range or repeated indices.
/// </summary>
public static class ScalarConstraints {
  /// <summary>Outcome of <see cref="Check"/>.</summary>
  public sealed class Report {
    /// <summary>Constrained vertices to solve with, each listed once, in input order.</summary>
    public List<int> Indices { get; } = new List<int>();

    /// <summary>Values matching <see cref="Indices"/>.</summary>
    public List<double> Values { get; } = new List<double>();

    /// <summary>Repeated (index, value) pairs that were dropped from the input.</summary>
    public int DuplicatesRemoved { get; internal set; }

    /// <summary>Reasons the field cannot be solved; empty when it can.</summary>
    public List<string> Errors { get; } = new List<string>();

    public bool IsValid => Errors.Count == 0;
  }

  /// <summary>
  /// Validates constraints against a mesh: one finite value per index, indices inside the
  /// vertex range, no vertex fixed to two different values, and every vertex connected through
  /// faces to some constrained vertex. A vertex listed twice with the same value is dropped.
  /// </summary>
  /// <param name="vertexCount">Number of mesh vertices.</param>
  /// <param name="faces">Vertex indices of every face; triangles repeat C as D, as Rhino does.</param>
  /// <param name="indices">Constrained vertex indices.</param>
  /// <param name="values">Value for each entry of <paramref name="indices"/>.</param>
  public static Report Check(int vertexCount,
                             IEnumerable<(int A, int B, int C, int D)> faces,
                             IReadOnlyList<int> indices,
                             IReadOnlyList<double> values) {
    var report = new Report();
    if (indices.Count != values.Count) {
      report.Errors.Add($"Got {indices.Count} constraint indices but {values.Count} constraint " +
                        "values; each index needs exactly one value.");
      return report;
    }
    if (indices.Count == 0) {
      report.Errors.Add("At least one vertex has to be constrained.");
      return report;
    }

    var valueOf = new Dictionary<int, double>();
    var nonFinite = new List<int>();
    var outOfRange = new List<int>();
    var conflicts = new List<(int Index, double First, double Other)>();
    for (int i = 0; i < indices.Count; i++) {
      int index = indices[i];
      double value = values[i];
      if (!double.IsFinite(value)) {
        nonFinite.Add(index);
      } else if (index < 0 || index >= vertexCount) {
        outOfRange.Add(index);
      } else if (valueOf.TryGetValue(index, out double first)) {
        if (first == value)
          report.DuplicatesRemoved++;
        else
          conflicts.Add((index, first, value));
      } else {
        valueOf.Add(index, value);
        report.Indices.Add(index);
        report.Values.Add(value);
      }
    }

    if (nonFinite.Count > 0) {
      report.Errors.Add($"{nonFinite.Count} constraint {(nonFinite.Count == 1 ? "value is" : "values are")} " +
                        $"not a finite number (for vertex {Sample(nonFinite)}).");
    }
    if (outOfRange.Count > 0) {
      report.Errors.Add($"{outOfRange.Count} constraint {(outOfRange.Count == 1 ? "index is" : "indices are")} " +
                        $"out of range ({Sample(outOfRange)}): the mesh has {vertexCount} vertices, " +
                        $"so valid indices are 0 to {vertexCount - 1}.");
    }
    if (conflicts.Count > 0) {
      var (index, first, other) = conflicts[0];
      string more = conflicts.Count > 1 ? $" ({conflicts.Count - 1} more vertices have the same problem)" : "";
      report.Errors.Add($"Vertex {index} is constrained twice with different values ({first} and " +
                        $"{other}){more}. Give each vertex a single value.");
    }
    if (!report.IsValid)
      return report;

    int unreached = CountUnreachedVertices(vertexCount, faces, report.Indices);
    if (unreached > 0) {
      report.Errors.Add($"{unreached} of {vertexCount} vertices are not connected to any constrained " +
                        "vertex, so the field is undefined there. The mesh has separate pieces " +
                        "(often unwelded seams) or unused vertices: weld the mesh, remove unused " +
                        "vertices, or constrain at least one vertex on every piece.");
    }
    return report;
  }

  // Union-find over face edges: counts vertices whose connected piece has no constraint.
  private static int CountUnreachedVertices(int vertexCount,
                                            IEnumerable<(int A, int B, int C, int D)> faces,
                                            List<int> constrained) {
    var parent = new int[vertexCount];
    for (int v = 0; v < vertexCount; v++)
      parent[v] = v;

    int Root(int v) {
      while (parent[v] != v) {
        parent[v] = parent[parent[v]];
        v = parent[v];
      }
      return v;
    }

    foreach (var (a, b, c, d) in faces) {
      parent[Root(a)] = Root(b);
      parent[Root(b)] = Root(c);
      parent[Root(c)] = Root(d);
    }

    var pieceHasConstraint = new bool[vertexCount];
    foreach (int v in constrained)
      pieceHasConstraint[Root(v)] = true;

    int unreached = 0;
    for (int v = 0; v < vertexCount; v++) {
      if (!pieceHasConstraint[Root(v)])
        unreached++;
    }
    return unreached;
  }

  private static string Sample(List<int> items) {
    var shown = items.Distinct().Take(5).ToList();
    return string.Join(", ", shown) + (items.Distinct().Count() > shown.Count ? ", ..." : "");
  }
}
}  // namespace igMesh.Native
