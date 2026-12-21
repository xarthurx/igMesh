using System;
using System.Drawing;
using System.Reflection;
using Grasshopper.Kernel;

namespace igm {
public class igmInfo : GH_AssemblyInfo {
  public override string Name => "igMesh";

  // Return a 24x24 pixel bitmap to represent this GHA library.
  public override Bitmap Icon => Properties.Resources.pluginIcon;

  // Return a short string describing the purpose of this GHA library.
  public override string Description =>
      "Mesh processing for Grasshopper. Free for noncommercial use. " +
      "Commercial use requires prior written permission. See LICENSE.txt.";

  public override Guid Id => new Guid("9adf88b1-427d-4ce4-b72b-288d09821271");
  public override string AuthorName => "Dr. Zhao MA";
  public override string AuthorContact => "https://github.com/xarthurx/igMesh";
  public override string Version => "0.7.0";

  public override GH_LibraryLicense License => GH_LibraryLicense.other;
}

public class IGM_CategoryIcon : GH_AssemblyPriority {
  public override GH_LoadingInstruction PriorityLoad() {
    try {
      var icon = Properties.Resources.pluginIcon;
      if (icon != null) {
        Grasshopper.Instances.ComponentServer.AddCategoryIcon("igMesh", icon);
      }
      Grasshopper.Instances.ComponentServer.AddCategorySymbolName("igMesh", 'I');
    } catch (Exception ex) {
      // Log error but don't prevent plugin from loading
      System.Diagnostics.Debug.WriteLine($"Failed to set category icon: {ex.Message}");
    }
    return GH_LoadingInstruction.Proceed;
  }
}
}
