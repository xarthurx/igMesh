#nullable enable

using Grasshopper.Kernel;

namespace Gsp;

// This type is public, because a public Grasshopper component needs a public base class.
// Its members thus have XML comments: a project that writes a documentation file then gives
// no warning for a member without a comment.

/// <summary>
/// The base class for the Grasshopper components of a plugin. A component overrides
/// <see cref="Solve"/>. A native warning or an error of a native call or bundle then shows
/// as a message on the component.
/// </summary>
public abstract class GspComponent : GH_Component {
  /// <summary>
  /// Gives the name, the nickname, the description, the tab and the panel of the component
  /// to Grasshopper.
  /// </summary>
  protected GspComponent(string name,
                         string nickname,
                         string description,
                         string category,
                         string subCategory)
      : base(name, nickname, description, category, subCategory) {
  }

  /// <summary>
  /// Reads the inputs, calls the native function and sets the outputs. Grasshopper calls
  /// this method one time for each set of input values.
  /// </summary>
  protected abstract void Solve(IGH_DataAccess da);

  /// <summary>
  /// Calls <see cref="Solve"/> and shows native warnings and GspException errors.
  /// It does not catch other exceptions: Grasshopper reports them. The warnings of native
  /// calls on other threads that Solve starts and waits for also show.
  /// </summary>
  protected sealed override void SolveInstance(IGH_DataAccess DA) {
    CallWarningContext.Scope warnings = CallWarningContext.Open();
    try {
      Solve(DA);
    } catch (GspException e) {
      AddRuntimeMessage(GH_RuntimeMessageLevel.Error, e.Message);
    } finally {
      foreach (string warning in warnings.Close()) {
        AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, warning);
      }
    }
  }
}
