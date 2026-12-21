#nullable enable

using System;
using Grasshopper.Kernel;

namespace IgMeshTrial;

// The data of the trial plugin that Grasshopper shows. The trial has its own name and
// identifier, so Rhino can load it next to igMesh 0.6.5. The Rhino test fails if the
// name, the identifier or the version is empty.
public sealed class IgMeshTrialInfo : GH_AssemblyInfo {
  public override string Name => "igMesh v2 trial";

  // The version of the project file, for example "0.7.0".
  public override string Version =>
      typeof(IgMeshTrialInfo).Assembly.GetName().Version?.ToString(3) ?? string.Empty;

  public override string AssemblyVersion => Version;

  public override string Description => "Trial of igMesh on GeoSharPlus 2.";

  public override Guid Id => new Guid("BCA46D69-C6EC-4578-8438-82AFD2B1EE52");

  public override string AuthorName => "igMesh";

  public override string AuthorContact => string.Empty;
}
