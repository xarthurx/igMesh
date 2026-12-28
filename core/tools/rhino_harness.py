"""GeoSharPlus core: helpers for a test script that runs inside Rhino 8.

Rhino runs the test script of a plugin, for example tests/rhino_smoke.py. That script
imports this module. core/tools/gsp_rhino.py starts the script from a terminal and prints
the report.

This module does these things:

- It loads the built plugin from artifacts/plugin/ into Rhino.
- It makes the Grasshopper components of the plugin and solves them in a Grasshopper
  document that is not shown.
- It writes the report to artifacts/rhino-test/report.txt.

The module loads a copy of the plugin into its own assembly load context. Thus you can test
a new build without a restart of Rhino, and the test adds nothing to the Grasshopper ribbon.
The test does not use the plugin loader of Grasshopper.

The script language is Python 3 of Rhino 8 (CPython with Python.NET).
"""

import hashlib
import math
import os
import shutil
import tempfile
import time

import clr
import Rhino
import System

clr.AddReference("Grasshopper")
import Grasshopper
from Grasshopper.Kernel import GH_Document, GH_RuntimeMessageLevel, GH_SolutionMode
from Grasshopper.Kernel import Parameters as gh_params
from Grasshopper.Kernel import Types as gh_types
from System.Reflection import Assembly, AssemblyName, BindingFlags
from System.Runtime.Loader import AssemblyLoadContext

# System.Drawing.Color is in System.Drawing.Primitives on .NET 8 and later, and in
# System.Drawing on .NET Framework.
try:
    clr.AddReference("System.Drawing.Primitives")
except Exception:  # noqa: BLE001
    clr.AddReference("System.Drawing")
from System.Drawing import Color

BINARY_SUFFIXES = (".gha", ".dll", ".dylib")
ALL_MEMBERS = (
    BindingFlags.Public
    | BindingFlags.NonPublic
    | BindingFlags.Static
    | BindingFlags.Instance
)


def expect(condition, text):
    """Fail the test with the text if the condition is false."""
    if not condition:
        raise AssertionError(text)


def expect_equal(actual, expected, what):
    """Fail the test if the two values are not equal."""
    if actual != expected:
        raise AssertionError(f"{what} is {actual!r}, but the test expects {expected!r}")


def expect_close(actual, expected, what, tolerance=1e-12):
    """Fail the test if the two numbers differ by more than the tolerance."""
    if not abs(actual - expected) <= tolerance:
        raise AssertionError(f"{what} is {actual!r}, but the test expects {expected!r}")


def expect_point(actual, expected, what, tolerance=1e-12):
    """Fail the test if a Point3d or a Vector3d is not at the expected (x, y, z)."""
    for axis, value in zip("XYZ", expected):
        expect_close(getattr(actual, axis), value, what + "." + axis, tolerance)


def make_mesh(vertices, faces):
    """Return a Rhino mesh with double-precision vertices.

    A vertex is (x, y, z). A face has 3 or 4 vertex indices.
    """
    mesh = Rhino.Geometry.Mesh()
    mesh.Vertices.UseDoublePrecisionVertices = True
    for x, y, z in vertices:
        mesh.Vertices.Add(Rhino.Geometry.Point3d(float(x), float(y), float(z)))
    for face in faces:
        mesh.Faces.AddFace(*face)
    return mesh


def _is_second_triangle_of_quad(input_faces, quad_face, triangle_rows, appended_face):
    """Return whether an appended row completes the split of one input quad.

    Rhino gives the rows (a, b, c) and (a, c, d), or the rows (a, b, d) and (b, c, d). If a
    Rhino version gives another pattern, the map fails and the test reports it.
    """
    offset = 4 * quad_face
    a, b, c, d = input_faces[offset : offset + 4]
    if len({a, b, c, d}) != 4:
        return False
    first = triangle_rows[4 * quad_face : 4 * quad_face + 3]
    second = triangle_rows[4 * appended_face : 4 * appended_face + 3]
    return (first == [a, b, c] and second == [a, c, d]) or (
        first == [a, b, d] and second == [b, c, d]
    )


def _triangle_source_faces(input_faces, triangle_rows):
    """Map the rows that Rhino appended to input faces."""
    if len(input_faces) % 4 or len(triangle_rows) % 4:
        raise AssertionError("mesh face arrays must have four values per row")
    face_count = len(input_faces) // 4
    triangle_count = len(triangle_rows) // 4
    if triangle_count < face_count:
        raise AssertionError("Rhino returned fewer triangle rows than input faces")

    sources = list(range(face_count)) + [0] * (triangle_count - face_count)
    appended_face = face_count
    for face in range(face_count):
        if appended_face == triangle_count:
            break
        if input_faces[4 * face + 2] == input_faces[4 * face + 3]:
            continue
        first = 4 * face
        if triangle_rows[first + 2] != triangle_rows[first + 3]:
            continue
        if _is_second_triangle_of_quad(
            input_faces, face, triangle_rows, appended_face
        ):
            sources[appended_face] = face
            appended_face += 1
    if appended_face != triangle_count:
        raise AssertionError(
            f"could not map appended triangle row {appended_face} to an input quad face"
        )
    return sources


def _single_triangle_of_unconverted_quad(face):
    """Return whether an unconverted quad has one adjacent repeated index pair."""
    a, b, c, d = face
    return len({a, b, c, d}) == 3 and (a == b or b == c or d == a)


def _complete_triangle_rows(input_faces, converted_rows):
    """Return triangle rows and their input faces after Rhino conversion."""
    converted_sources = _triangle_source_faces(input_faces, converted_rows)
    face_count = len(input_faces) // 4
    converted_count = len(converted_rows) // 4
    second_rows_by_face = {}
    for row in range(face_count, converted_count):
        face = converted_sources[row]
        if face in second_rows_by_face:
            raise AssertionError(
                f"input face {face} has more than one appended triangle row"
            )
        second_rows_by_face[face] = row

    split_unconverted = {}
    appended_count = converted_count - face_count
    for face in range(face_count):
        input_face = input_faces[4 * face : 4 * face + 4]
        first = converted_rows[4 * face : 4 * face + 4]
        input_quad = input_face[2] != input_face[3]
        converted_quad_row = first[2] != first[3]
        if not input_quad:
            if converted_quad_row:
                raise AssertionError(
                    f"Rhino left a quad row for input triangle face {face}"
                )
            continue
        if not converted_quad_row:
            continue
        if _single_triangle_of_unconverted_quad(input_face):
            continue
        _, b, c, d = input_face
        split_unconverted[face] = "bd" if b == d and input_face[0] != c else "ac"
        appended_count += 1

    rows = []
    sources = list(range(face_count)) + [0] * appended_count
    for face in range(face_count):
        input_face = input_faces[4 * face : 4 * face + 4]
        converted = converted_rows[4 * face : 4 * face + 4]
        if converted[2] == converted[3]:
            rows.extend(converted)
        elif _single_triangle_of_unconverted_quad(input_face):
            a, b, c, d = input_face
            if a == b:
                triangle = [b, c, d]
            elif b == c:
                triangle = [c, d, a]
            else:
                triangle = [a, b, c]
            rows.extend(triangle + [triangle[2]])
        else:
            a, b, c, d = input_face
            if b == d and a != c:
                rows.extend([a, b, d, d])
            else:
                rows.extend([a, b, c, c])

    next_row = face_count
    for face in range(face_count):
        if face in split_unconverted:
            input_face = input_faces[4 * face : 4 * face + 4]
            a, b, c, d = input_face
            if split_unconverted[face] == "bd":
                rows.extend([b, c, d, d])
            else:
                rows.extend([a, c, d, d])
            sources[next_row] = face
            next_row += 1
        elif face in second_rows_by_face:
            row = second_rows_by_face[face]
            rows.extend(converted_rows[4 * row : 4 * row + 4])
            sources[next_row] = face
            next_row += 1
    if next_row != len(sources):
        raise AssertionError("the completed rows do not match their source map")
    return rows, sources


def _converted_triangle_rows(mesh):
    """Return input faces, Rhino's converted rows and their source faces."""
    input_faces = list(mesh.Faces.ToIntArray(False))
    duplicate = mesh.DuplicateMesh()
    try:
        duplicate.Faces.ConvertQuadsToTriangles()
        triangle_rows = list(duplicate.Faces.ToIntArray(False))
    finally:
        duplicate.Dispose()
    sources = _triangle_source_faces(input_faces, triangle_rows)
    return input_faces, triangle_rows, sources


def _equal_diagonals(points, a, b, c, d, double_precision):
    """Apply the core diagonal tolerance to four Rhino points.

    A diagonal of length 0 is not a tie: Rhino then uses the other diagonal.
    """
    first = points[a]
    second = points[c]
    p = math.sqrt(
        (first.X - second.X) ** 2
        + (first.Y - second.Y) ** 2
        + (first.Z - second.Z) ** 2
    )
    first = points[b]
    second = points[d]
    q = math.sqrt(
        (first.X - second.X) ** 2
        + (first.Y - second.Y) ** 2
        + (first.Z - second.Z) ** 2
    )
    longer = max(p, q)
    maximum_coordinate = max(
        abs(coordinate)
        for index in (a, b, c, d)
        for coordinate in (points[index].X, points[index].Y, points[index].Z)
    )
    step = maximum_coordinate * (2.0**-52 if double_precision else 2.0**-23)
    return min(p, q) > 0.0 and abs(p - q) < max(1e-6 * longer, 4 * step)


def triangulated_mesh(mesh):
    """Return a new triangle mesh with the rows that a `.triangles()` function receives.

    The new mesh has the vertices of `mesh` at the same indices and in the same precision.
    Face i is row i. The rows start with Rhino's ConvertQuadsToTriangles() result. This
    function adds rows for quads that Rhino leaves unconverted and applies rule 12 of
    core/AGENTS.md. It does not call the C# adapter.
    """
    input_faces, triangle_rows, rhino_sources = _converted_triangle_rows(mesh)
    points = mesh.Vertices.ToPoint3dArray()
    face_count = len(input_faces) // 4
    double_precision = bool(mesh.Vertices.UseDoublePrecisionVertices)
    for row in range(face_count, len(rhino_sources)):
        offset = 4 * rhino_sources[row]
        a, b, c, d = input_faces[offset : offset + 4]
        if not _equal_diagonals(points, a, b, c, d, double_precision):
            continue
        triangle_rows[4 * rhino_sources[row] : 4 * rhino_sources[row] + 4] = [a, b, c, c]
        triangle_rows[4 * row : 4 * row + 4] = [a, c, d, d]

    triangle_rows, _ = _complete_triangle_rows(input_faces, triangle_rows)

    result = Rhino.Geometry.Mesh()
    result.Vertices.UseDoublePrecisionVertices = double_precision
    for point in points:
        result.Vertices.Add(point)
    for offset in range(0, len(triangle_rows), 4):
        result.Faces.AddFace(
            triangle_rows[offset], triangle_rows[offset + 1], triangle_rows[offset + 2]
        )
    return result


def triangle_source_faces(mesh):
    """Return the index of the input face for each row of triangulated_mesh(mesh)."""
    input_faces, triangle_rows, _ = _converted_triangle_rows(mesh)
    return _complete_triangle_rows(input_faces, triangle_rows)[1]


def _managed_assembly_name(path):
    """Return the AssemblyName of a managed .dll, or None for another file."""
    if not path.lower().endswith(".dll"):
        return None
    try:
        return AssemblyName.GetAssemblyName(path)
    except Exception:  # noqa: BLE001
        return None  # A native library has no assembly name.


def _message(error):
    """Return the message of an exception as one line."""
    inner = getattr(error, "InnerException", None)
    while inner is not None:
        error = inner
        inner = getattr(error, "InnerException", None)
    text = getattr(error, "Message", None) or str(error)
    kind = type(error).__name__
    text = " ".join(str(text).split())
    return text if isinstance(error, AssertionError) else kind + ": " + text


class Report:
    """Collects test results and writes the report below artifacts/."""

    def __init__(self, root, folder_name="rhino-test"):
        self.folder = os.path.join(root, "artifacts", folder_name)
        os.makedirs(self.folder, exist_ok=True)
        self.path = os.path.join(self.folder, "report.txt")
        self.progress_path = os.path.join(self.folder, "progress.txt")
        self.lines = []
        self.tests = 0
        self.failures = 0
        runtime = System.Runtime.InteropServices.RuntimeInformation
        self.info("rhino: " + str(Rhino.RhinoApp.Version))
        self.info("runtime: " + str(runtime.FrameworkDescription))
        self.info(f"system: {runtime.OSDescription}, {runtime.ProcessArchitecture}")

    def info(self, text):
        """Add one line of information to the report."""
        self.lines.append(text)

    def run(self, name, test):
        """Run one test: a function without parameters that raises an exception to fail."""
        self.tests += 1
        # If native code stops Rhino, this file names the test that was in progress.
        self._progress("in progress: " + name)
        try:
            test()
        except Exception as error:  # noqa: BLE001
            self.failures += 1
            self.lines.append(f"FAIL  {name}: {_message(error)}")
        else:
            self.lines.append("ok    " + name)

    def finish(self):
        """Write the report. The last line is the result."""
        passed = self.tests > 0 and self.failures == 0
        verdict = "PASS" if passed else "FAIL"
        self.lines.append(
            f"RESULT: {verdict} ({self.tests} tests, {self.failures} failed)"
        )
        temporary = self.path + ".tmp"
        with open(temporary, "w", encoding="utf-8", newline="\n") as stream:
            stream.write("\n".join(self.lines) + "\n")
        os.replace(temporary, self.path)
        self._progress("finished")
        return passed

    def _progress(self, text):
        with open(self.progress_path, "w", encoding="utf-8", newline="\n") as stream:
            stream.write(text + "\n")
            stream.flush()
            os.fsync(stream.fileno())


class Solution:
    """The result of one solved component.

    `errors`, `warnings` and `remarks` are the runtime messages of the component.
    """

    def __init__(self, outputs, errors, warnings, remarks=None, paths=None):
        self.outputs = outputs
        self.errors = errors
        self.warnings = warnings
        self.remarks = remarks if remarks is not None else []
        self._paths = paths if paths is not None else [[] for _ in outputs]

    def branches(self, index):
        """Return the data of one output: a list of branches, and each branch is a list."""
        return self.outputs[index]

    def paths(self, index):
        """Return the paths of the branches of one output: a tuple of integers for each branch."""
        return self._paths[index]

    def values(self, index):
        """Return all values of one output, branch after branch."""
        return [value for branch in self.outputs[index] for value in branch]

    def value(self, index):
        """Return the value of an output that has exactly one value."""
        values = self.values(index)
        expect(
            len(values) == 1,
            f"output {index} has {len(values)} values, but the test expects 1",
        )
        return values[0]

    def expect_no_messages(self):
        """Fail the test if the component has an error or a warning."""
        expect(
            not self.errors, "the component has the error: " + "; ".join(self.errors)
        )
        expect(
            not self.warnings,
            "the component has the warning: " + "; ".join(self.warnings),
        )


class Plugin:
    """The built plugin, loaded into Rhino from a copy of artifacts/plugin/."""

    def __init__(self, root, report):
        self.root = root
        package = os.path.join(root, "artifacts", "plugin")
        if not os.path.isdir(package):
            raise RuntimeError(
                package
                + " does not exist. Build the plugin first: python3 core/tools/gsp.py check"
            )
        names = sorted(
            n for n in os.listdir(package) if n.lower().endswith(BINARY_SUFFIXES)
        )
        plugins = [n for n in names if n.lower().endswith(".gha")]
        if len(plugins) != 1:
            raise RuntimeError(
                f"{package} must have exactly one .gha file, but it has {len(plugins)}"
            )

        # The folder name has a hash of the files. A new build thus gets a new folder, and
        # Rhino loads its native library as a new library.
        digest = hashlib.sha256()
        for name in names:
            digest.update(name.encode("utf-8"))
            with open(os.path.join(package, name), "rb") as stream:
                digest.update(stream.read())
        build = digest.hexdigest()[:16]
        self.folder = os.path.join(tempfile.gettempdir(), "gsp-rhino-test", build)
        if not os.path.isdir(self.folder):
            staging = f"{self.folder}.{os.getpid()}.tmp"
            shutil.rmtree(staging, ignore_errors=True)
            os.makedirs(staging)
            for name in names:
                shutil.copy2(os.path.join(package, name), os.path.join(staging, name))
            os.replace(staging, self.folder)

        self.path = os.path.join(self.folder, plugins[0])
        # Each run gets a new context, so each run gets new static data of the plugin.
        self.context = AssemblyLoadContext(
            f"gsp-rhino-test-{build}-{time.time()!r}", False
        )
        # A plugin can ship the managed assemblies of its NuGet packages next to the .gha.
        # A new context does not look in that folder, so this resolver loads them from the copy.
        folder, context = self.folder, self.context

        def resolve(_context, name):
            path = os.path.join(folder, str(name.Name) + ".dll")
            return context.LoadFromAssemblyPath(path) if os.path.isfile(path) else None

        # Keep a reference: the context holds only the delegate.
        self._resolver = System.Func[AssemblyLoadContext, AssemblyName, Assembly](resolve)
        self.context.Resolving += self._resolver
        self.assembly = self.context.LoadFromAssemblyPath(self.path)
        report.info(f"plugin: {plugins[0]}, build {build}")
        report.info("loaded from: " + self.folder)

    # ----------------------------------------------------------------- reflection

    def types(self):
        """Return all types of the plugin assembly."""
        return list(self.assembly.GetTypes())

    def find_type(self, name):
        """Return a type by its full name, or by its name without the namespace."""
        found = self.assembly.GetType(name)
        if found is not None:
            return found
        matches = [t for t in self.types() if t.Name == name]
        if len(matches) != 1:
            raise RuntimeError(
                f"the plugin has {len(matches)} types with the name {name}"
            )
        return matches[0]

    def call_static(self, type_name, method, *arguments):
        """Call a static method of a type that is not public. Give strings and objects only."""
        owner = self.find_type(type_name)
        candidates = [
            m
            for m in owner.GetMethods(ALL_MEMBERS)
            if m.Name == method
            and m.IsStatic
            and m.GetParameters().Length == len(arguments)
        ]
        if len(candidates) != 1:
            raise RuntimeError(
                f"{type_name} has {len(candidates)} static methods {method} "
                f"with {len(arguments)} parameters"
            )
        return candidates[0].Invoke(None, System.Array[System.Object](list(arguments)))

    @staticmethod
    def get(target, name):
        """Read a property of an object whose type is not public."""
        return target.GetType().GetProperty(name, ALL_MEMBERS).GetValue(target)

    def native_function_names(self):
        """Return the names of all native functions."""
        return [str(name) for name in self.call_static("Gsp.Native", "Functions")]

    # ----------------------------------------------------------------- components

    def component_types(self):
        """Return each component class that Grasshopper would show."""
        base = clr.GetClrType(Grasshopper.Kernel.GH_Component)
        return [
            t
            for t in self.types()
            if base.IsAssignableFrom(t) and t.IsPublic and not t.IsAbstract
        ]

    def solve(self, component, inputs):
        """Solve one component in a Grasshopper document that is not shown.

        `component` is the class name, or a component instance, for example one that read
        saved data with Read(). `inputs` has one item for each input parameter, in their
        sequence: a value, a list of values, or None for an input without data. A value is a
        bool, an int, a float, a str, a Mesh, a Point3d, a Vector3d, a Plane, a Line, a
        Rectangle3d, an Interval, a Transform, a Curve, a Brep or a System.Drawing.Color.
        Any other object goes in a generic parameter, for example an object that an output
        of a plugin component gave.
        """
        if isinstance(component, str):
            instance = System.Activator.CreateInstance(self.find_type(component))
            label = component
        else:
            instance = component
            label = str(instance.GetType().Name)
        document = GH_Document()
        try:
            document.AddObject(instance, False)
            targets = instance.Params.Input
            if len(inputs) > targets.Count:
                raise RuntimeError(
                    f"{label} has {targets.Count} inputs, "
                    f"but the test gives {len(inputs)}"
                )
            for index, values in enumerate(inputs):
                if values is None:
                    continue
                source = _source_parameter(values)
                document.AddObject(source, False)
                targets[index].AddSource(source)
            # A new document is not enabled, and a document that is not enabled does not solve.
            document.Enabled = True
            document.NewSolution(True, GH_SolutionMode.Silent)
            errors = [
                str(m) for m in instance.RuntimeMessages(GH_RuntimeMessageLevel.Error)
            ]
            warnings = [
                str(m) for m in instance.RuntimeMessages(GH_RuntimeMessageLevel.Warning)
            ]
            remarks = [
                str(m) for m in instance.RuntimeMessages(GH_RuntimeMessageLevel.Remark)
            ]
            outputs = [
                _branches(parameter.VolatileData)
                for parameter in instance.Params.Output
            ]
            paths = [
                _paths(parameter.VolatileData) for parameter in instance.Params.Output
            ]
            return Solution(outputs, errors, warnings, remarks, paths)
        finally:
            document.Dispose()

    # ----------------------------------------------------------------- standard tests

    def check_native_library(self, report):
        """Test: the native library loads in Rhino, and its core has the version of core/VERSION."""
        native = self.find_type("Gsp.Native")
        path = str(native.GetProperty("LibraryPath", ALL_MEMBERS).GetValue(None))
        report.info("native library: " + path)
        expect(
            os.path.realpath(os.path.dirname(path)) == os.path.realpath(self.folder),
            f"the native library is {path}, but the test expects a file in {self.folder}",
        )
        version = str(self.call_static("Gsp.Native", "CoreVersion"))
        with open(
            os.path.join(self.root, "core", "VERSION"), encoding="utf-8"
        ) as stream:
            expect_equal(
                version, stream.read().strip(), "the core version of the native library"
            )
        names = self.native_function_names()
        report.info(f"native functions: {len(names)}")
        expect(
            "gsp.describe" in names, "the native library has no function gsp.describe"
        )
        expect(
            any(not name.startswith("gsp.") for name in names),
            "the native library has no function of the plugin",
        )

    def check_components(self, report):
        """Test: Grasshopper can make each component, and each component has complete data.

        No component of a different plugin in this Rhino can have the ComponentGuid of a
        component of the plugin. An installed version of the same plugin (the same
        GH_AssemblyInfo Id) can have it: a new version keeps the identifiers of the old one.
        Each managed .dll of the package, for example of a NuGet package, must load.
        """
        problems = []
        managed = []
        for name in sorted(os.listdir(self.folder)):
            assembly_name = _managed_assembly_name(os.path.join(self.folder, name))
            if assembly_name is None:
                continue
            try:
                self.context.LoadFromAssemblyName(assembly_name)
            except Exception as error:  # noqa: BLE001
                problems.append(f"the managed assembly {name} does not load: {_message(error)}")
            else:
                managed.append(f"{assembly_name.Name} {assembly_name.Version}")
        if managed:
            report.info("managed assemblies: " + ", ".join(managed))
        server = Grasshopper.Instances.ComponentServer
        info_base = clr.GetClrType(Grasshopper.Kernel.GH_AssemblyInfo)
        infos = [
            t
            for t in self.types()
            if info_base.IsAssignableFrom(t) and not t.IsAbstract
        ]
        if len(infos) != 1:
            problems.append(
                f"the plugin has {len(infos)} GH_AssemblyInfo classes, but it must have 1"
            )
        plugin_ids = set()
        for info_type in infos:
            info = System.Activator.CreateInstance(info_type)
            plugin_ids.add(str(info.Id))
            if not str(info.Name):
                problems.append(info_type.Name + " has no name")
            if info.Id == System.Guid.Empty:
                problems.append(info_type.Name + " has an empty Id")
            if not str(info.Version or "").strip():
                problems.append(info_type.Name + " has an empty Version")

        components = self.component_types()
        report.info(f"components: {len(components)}")
        if not components:
            problems.append("the plugin has no public component class")
        seen = {}
        installed = {}
        for component_type in components:
            name = str(component_type.Name)
            if component_type.GetConstructor(System.Type.EmptyTypes) is None:
                problems.append(name + " has no public constructor without parameters")
                continue
            instance = System.Activator.CreateInstance(component_type)
            for field in ("Name", "NickName", "Description", "Category", "SubCategory"):
                if not str(getattr(instance, field) or "").strip():
                    problems.append(f"{name} has an empty {field}")
            guid = instance.ComponentGuid
            if guid == System.Guid.Empty:
                problems.append(name + " has an empty ComponentGuid")
            elif str(guid) in seen:
                problems.append(
                    f"{name} and {seen[str(guid)]} have the same ComponentGuid"
                )
            seen[str(guid)] = name
            # A component of a different plugin in this Rhino can have the same identifier.
            proxy = server.EmitObjectProxy(guid)
            if proxy is not None:
                library = server.FindAssemblyByObject(guid)
                if library is not None and str(library.Id) in plugin_ids:
                    version = f"{library.Name} {library.Version}"
                    installed[version] = installed.get(version, 0) + 1
                else:
                    other = (
                        str(library.Name) if library is not None else "a different plugin"
                    )
                    problems.append(
                        f"{name} has the ComponentGuid of a component of {other} in this Rhino"
                    )
            for parameter in list(instance.Params.Input) + list(instance.Params.Output):
                if (
                    not str(parameter.Name or "").strip()
                    or not str(parameter.NickName or "").strip()
                ):
                    problems.append(name + " has a parameter without a name")
        for version, count in sorted(installed.items()):
            report.info(
                f"installed version of this plugin: {version} has the ComponentGuid of "
                f"{count} components"
            )
        expect(not problems, "; ".join(problems))

    def check_mesh_adapter(self, report):
        """Test: a mesh keeps its vertices, their sequence and its faces in AddMesh and GetMesh."""
        if self.assembly.GetType("Gsp.BundleRhinoExtensions") is None:
            raise AssertionError(
                "the plugin does not have the Rhino adapter. Set GspRhino to true in its project file"
            )
        # Vertex 5 has no face. The coordinates have no exact single-precision value.
        vertices = [
            (0.1, 0.2, 0.3),
            (1.1, 0.2, 0.3),
            (1.1, 1.2, 0.3),
            (0.1, 1.2, 0.3),
            (2.1, 0.2, 1.0 / 3.0),
            (7.7, 8.8, 9.9),
        ]
        faces = [(0, 1, 2, 3), (1, 4, 2)]
        mesh = make_mesh(vertices, faces)
        flat = [value for vertex in vertices for value in vertex]

        mixed = System.Activator.CreateInstance(self.find_type("Gsp.Bundle"))
        mode = self.find_type("Gsp.MeshFaces")
        self.call_static(
            "Gsp.BundleRhinoExtensions",
            "AddMesh",
            mixed,
            mesh,
            "",
            System.Enum.Parse(mode, "Auto"),
        )
        transform = Rhino.Geometry.Transform.Translation(1.25, -2.5, 3.75)
        transform_bundle = System.Activator.CreateInstance(self.find_type("Gsp.Bundle"))
        self.call_static(
            "Gsp.BundleRhinoExtensions", "AddTransform", transform_bundle, "M", transform
        )
        entries = {str(self.get(e, "Name")): e for e in self.get(mixed, "Entries")}
        expect_equal(sorted(entries), ["F", "V"], "the arrays of AddMesh")
        expect_equal(
            list(self.get(entries["V"], "Data")), flat, "the array V of AddMesh"
        )
        expect_equal(
            int(self.get(entries["F"], "Cols")),
            4,
            "the column count of F for a mesh with a quad",
        )
        expect_equal(
            list(self.get(entries["F"], "Data")),
            [0, 1, 2, 3, 1, 4, 2, 2],
            "the array F of AddMesh",
        )

        triangles = System.Activator.CreateInstance(self.find_type("Gsp.Bundle"))
        self.call_static(
            "Gsp.BundleRhinoExtensions",
            "AddMesh",
            triangles,
            mesh,
            "t",
            System.Enum.Parse(mode, "Triangles"),
        )
        entries = {str(self.get(e, "Name")): e for e in self.get(triangles, "Entries")}
        expect_equal(
            sorted(entries), ["t.F", "t.V"], "the arrays of AddMesh with a prefix"
        )
        expect_equal(
            list(self.get(entries["t.F"], "Data")),
            [0, 1, 2, 1, 4, 2, 0, 2, 3],
            "the array F of AddMesh with MeshFaces.Triangles",
        )
        expect_equal(mesh.Faces.QuadCount, 1, "the input quad count after AddMesh")

        def check_triangle_conversion(triangle_mesh, label):
            quad_count = triangle_mesh.Faces.QuadCount
            reference = triangulated_mesh(triangle_mesh)
            expected = []
            for face_index in range(reference.Faces.Count):
                face = reference.Faces[face_index]
                expected.extend((face.A, face.B, face.C))
            reference.Dispose()
            expected_sources = triangle_source_faces(triangle_mesh)

            triangle_bundle = System.Activator.CreateInstance(self.find_type("Gsp.Bundle"))
            self.call_static(
                "Gsp.BundleRhinoExtensions",
                "AddMesh",
                triangle_bundle,
                triangle_mesh,
                "",
                System.Enum.Parse(mode, "Triangles"),
            )
            triangle_entries = {
                str(self.get(entry, "Name")): entry
                for entry in self.get(triangle_bundle, "Entries")
            }
            actual = list(self.get(triangle_entries["F"], "Data"))
            expect_equal(actual, expected, label + " triangle rows")
            expected_vertices = [
                value
                for vertex in triangle_mesh.Vertices.ToPoint3dArray()
                for value in (vertex.X, vertex.Y, vertex.Z)
            ]
            expect_equal(
                list(self.get(triangle_entries["V"], "Data")),
                expected_vertices,
                label + " input vertices",
            )

            sources = list(
                self.call_static(
                    "Gsp.BundleRhinoExtensions", "TriangleSourceFaces", triangle_mesh
                )
            )
            expect_equal(len(sources), len(expected) // 3, label + " source map length")
            expect_equal(sources, expected_sources, label + " source map")
            for row, source_face in enumerate(sources):
                face = triangle_mesh.Faces[source_face]
                face_vertices = (face.A, face.B, face.C, face.D)
                row_vertices = actual[3 * row : 3 * row + 3]
                expect(
                    all(vertex in face_vertices for vertex in row_vertices),
                    f"{label} triangle row {row} does not belong to source face {source_face}",
                )
            expect_equal(
                triangle_mesh.Faces.QuadCount,
                quad_count,
                label + " input quad count after conversion calls",
            )
            return actual, sources

        short_diagonal = make_mesh(
            [(0, 0, 0), (1, 0, 0), (1, 1, 0.5), (0, 1, 0)], [(0, 1, 2, 3)]
        )
        short_rows, short_sources = check_triangle_conversion(short_diagonal, "short diagonal")
        expect_equal(short_rows, [0, 1, 3, 1, 2, 3], "the short diagonal split")
        expect_equal(short_sources, [0, 0], "the short diagonal source map")

        strip_vertices = [
            (float(x), float(y), 0.3 * x * y)
            for y in range(2)
            for x in range(4)
        ]
        strip = make_mesh(
            strip_vertices,
            [(0, 1, 5, 4), (1, 2, 5), (2, 6, 5), (2, 3, 7, 6)],
        )
        strip_rows, strip_sources = check_triangle_conversion(strip, "curved strip")
        expect_equal(
            strip_rows,
            [0, 1, 4, 1, 2, 5, 2, 6, 5, 2, 3, 6, 1, 5, 4, 3, 7, 6],
            "the curved strip triangle rows",
        )
        expect_equal(strip_sources, [0, 1, 2, 3, 0, 3], "the curved strip source map")

        sphere = Rhino.Geometry.Mesh.CreateFromSphere(
            Rhino.Geometry.Sphere(Rhino.Geometry.Point3d.Origin, 1.0), 20, 10
        )
        sphere_rows, sphere_sources = check_triangle_conversion(sphere, "sphere")
        sphere_face_count = sphere.Faces.Count
        for face_index in range(sphere_face_count):
            face = sphere.Faces[face_index]
            if not face.IsQuad:
                continue
            expect_equal(
                tuple(sphere_rows[3 * face_index : 3 * face_index + 3]),
                (face.A, face.B, face.C),
                f"sphere face {face_index} first a-c triangle",
            )
            appended = [
                row
                for row in range(sphere_face_count, len(sphere_sources))
                if sphere_sources[row] == face_index
            ]
            expect_equal(len(appended), 1, f"sphere face {face_index} appended row count")
            row = appended[0]
            expect_equal(
                tuple(sphere_rows[3 * row : 3 * row + 3]),
                (face.A, face.C, face.D),
                f"sphere face {face_index} second a-c triangle",
            )

        translated = sphere.DuplicateMesh()
        translated.Transform(Rhino.Geometry.Transform.Translation(10.0, 0.0, 0.0))
        translated_rows, _ = check_triangle_conversion(translated, "translated sphere")
        expect_equal(translated_rows, sphere_rows, "translated sphere triangle rows")

        rotated = sphere.DuplicateMesh()
        rotated.Transform(
            Rhino.Geometry.Transform.Rotation(
                math.radians(30.0),
                Rhino.Geometry.Vector3d.ZAxis,
                Rhino.Geometry.Point3d.Origin,
            )
        )
        rotated_rows, _ = check_triangle_conversion(rotated, "rotated sphere")
        expect_equal(rotated_rows, sphere_rows, "rotated sphere triangle rows")

        single_precision = sphere.DuplicateMesh()
        single_precision.Transform(
            Rhino.Geometry.Transform.Translation(1000.0, 2000.0, 0.0)
        )
        single_precision.Vertices.UseDoublePrecisionVertices = False
        single_rows, _ = check_triangle_conversion(single_precision, "single-precision sphere")
        expect_equal(single_rows, sphere_rows, "single-precision sphere triangle rows")

        for difference, expected in (
            (5e-7, [0, 1, 2, 0, 2, 3]),
            (2e-6, [0, 1, 3, 1, 2, 3]),
        ):
            near_tie = make_mesh(
                [
                    (0, 0, 0),
                    (1, 0, 0),
                    (1 + difference, 1 + difference, 0),
                    (0, 1, 0),
                ],
                [(0, 1, 2, 3)],
            )
            rows, _ = check_triangle_conversion(
                near_tie, f"flat quad with e={difference}"
            )
            expect_equal(rows, expected, f"flat quad rows with e={difference}")

        triangle_mesh = make_mesh(
            [(0, 0, 0), (1, 0, 0), (0, 1, 0)], [(0, 1, 2)]
        )
        triangle_rows, triangle_sources = check_triangle_conversion(
            triangle_mesh, "triangle mesh"
        )
        expect_equal(triangle_rows, [0, 1, 2], "triangle-only face rows")
        expect_equal(triangle_sources, [0], "triangle-only source map")

        # The native library returns the same arrays, and GetMesh makes a mesh from them.
        echo_transform = self.call_static(
            "Gsp.Native", "Call", "gsp.echo", transform_bundle
        )
        transform_back = self.call_static(
            "Gsp.BundleRhinoExtensions", "GetTransform", echo_transform, "M"
        )
        for row in range(4):
            for column in range(4):
                expect_equal(
                    transform_back[row, column],
                    transform[row, column],
                    f"transform entry {row},{column} after gsp.echo",
                )
        echo = self.call_static("Gsp.Native", "Call", "gsp.echo", mixed)
        back = self.call_static("Gsp.BundleRhinoExtensions", "GetMesh", echo, "")
        expect_equal(back.Vertices.Count, len(vertices), "the vertex count of GetMesh")
        points = back.Vertices.ToPoint3dArray()
        for index, vertex in enumerate(vertices):
            expect_point(points[index], vertex, f"vertex {index} of GetMesh", 0.0)
        expect_equal(back.Faces.Count, 2, "the face count of GetMesh")
        first, second = back.Faces[0], back.Faces[1]
        expect(first.IsQuad, "face 0 of GetMesh is not a quad")
        expect_equal(
            (first.A, first.B, first.C, first.D), (0, 1, 2, 3), "face 0 of GetMesh"
        )
        expect(second.IsTriangle, "face 1 of GetMesh is not a triangle")
        expect_equal((second.A, second.B, second.C), (1, 4, 2), "face 1 of GetMesh")
        expect_equal(back.Normals.Count, len(vertices), "the normal count of GetMesh")
        expect_equal(
            mesh.Vertices.Count,
            len(vertices),
            "the vertex count of the input mesh after AddMesh",
        )

    def check_input_types(self, report):
        """Test: a value of each type that solve() accepts reaches a parameter unchanged."""
        geometry = Rhino.Geometry
        samples = [
            ("bool", True, lambda v: v is True),
            ("int", -7, lambda v: v == -7),
            ("float", 0.1, lambda v: v == 0.1),
            ("str", "text \u00e9", lambda v: v == "text \u00e9"),
            (
                "Mesh",
                make_mesh([(0, 0, 0), (1, 0, 0), (0, 1, 0)], [(0, 1, 2)]),
                lambda v: v.Vertices.Count == 3 and v.Faces.Count == 1,
            ),
            (
                "Point3d",
                geometry.Point3d(0.1, 0.2, 0.3),
                lambda v: (v.X, v.Y, v.Z) == (0.1, 0.2, 0.3),
            ),
            (
                "Vector3d",
                geometry.Vector3d(1.5, -2.0, 0.25),
                lambda v: (v.X, v.Y, v.Z) == (1.5, -2.0, 0.25),
            ),
            (
                "Plane",
                geometry.Plane(geometry.Point3d(1, 2, 3), geometry.Vector3d(0, 0, 1)),
                lambda v: (v.Origin.X, v.Origin.Y, v.Origin.Z, v.ZAxis.Z) == (1, 2, 3, 1),
            ),
            (
                "Line",
                geometry.Line(0.0, 0.0, 0.0, 1.0, 2.0, 3.0),
                lambda v: (v.To.X, v.To.Y, v.To.Z) == (1, 2, 3),
            ),
            (
                "Transform",
                geometry.Transform.Translation(1.0, 2.0, 3.0),
                lambda v: (v[0, 3], v[1, 3], v[2, 3]) == (1, 2, 3),
            ),
            (
                "Curve",
                geometry.LineCurve(geometry.Point3d(0, 0, 0), geometry.Point3d(3, 4, 0)),
                lambda v: abs(v.GetLength() - 5.0) < 1e-12,
            ),
            (
                "Brep",
                geometry.Brep.CreateFromBox(geometry.BoundingBox(0, 0, 0, 1, 2, 3)),
                lambda v: v.Faces.Count == 6,
            ),
            (
                "Color",
                Color.FromArgb(255, 10, 20, 30),
                lambda v: (v.A, v.R, v.G, v.B) == (255, 10, 20, 30),
            ),
            (
                "Rectangle3d",
                geometry.Rectangle3d(geometry.Plane.WorldXY, 2.0, 3.0),
                lambda v: (v.Width, v.Height) == (2, 3),
            ),
            (
                "Interval",
                geometry.Interval(-1.5, 2.5),
                lambda v: (v.T0, v.T1) == (-1.5, 2.5),
            ),
            (
                "other object",
                System.Version(1, 2, 3),
                lambda v: str(v) == "1.2.3",
            ),
        ]
        document = GH_Document()
        try:
            sources = []
            for _, value, _ in samples:
                source = _source_parameter(value)
                document.AddObject(source, False)
                sources.append(source)
            numbers = _source_parameter([1, 2, 3])
            document.AddObject(numbers, False)
            document.Enabled = True
            document.NewSolution(True, GH_SolutionMode.Silent)
            problems = []
            for (name, _, check), source in zip(samples, sources):
                branches = _branches(source.VolatileData)
                if [len(branch) for branch in branches] != [1]:
                    problems.append(f"{name}: the branches are {branches!r}")
                elif not check(branches[0][0]):
                    problems.append(f"{name}: the value changed to {branches[0][0]!r}")
            expect(not problems, "; ".join(problems))
            expect_equal(_branches(numbers.VolatileData), [[1, 2, 3]], "a list of values")
            expect_equal(_paths(numbers.VolatileData), [(0,)], "the path of a list of values")
        finally:
            document.Dispose()
        report.info("input types: " + ", ".join(name for name, _, _ in samples))


def _input_kinds():
    """Return (type, parameter class, data class) for each value type of an input.

    The sequence matters: a bool is also an int in Python.
    """
    geometry = Rhino.Geometry
    return (
        (bool, gh_params.Param_Boolean, gh_types.GH_Boolean),
        (int, gh_params.Param_Integer, gh_types.GH_Integer),
        (float, gh_params.Param_Number, gh_types.GH_Number),
        (str, gh_params.Param_String, gh_types.GH_String),
        (geometry.Mesh, gh_params.Param_Mesh, gh_types.GH_Mesh),
        (geometry.Point3d, gh_params.Param_Point, gh_types.GH_Point),
        (geometry.Vector3d, gh_params.Param_Vector, gh_types.GH_Vector),
        (geometry.Plane, gh_params.Param_Plane, gh_types.GH_Plane),
        (geometry.Line, gh_params.Param_Line, gh_types.GH_Line),
        (geometry.Rectangle3d, gh_params.Param_Rectangle, gh_types.GH_Rectangle),
        (geometry.Interval, gh_params.Param_Interval, gh_types.GH_Interval),
        (geometry.Transform, gh_params.Param_Transform, gh_types.GH_Transform),
        (geometry.Curve, gh_params.Param_Curve, gh_types.GH_Curve),
        (geometry.Brep, gh_params.Param_Brep, gh_types.GH_Brep),
        (Color, gh_params.Param_Colour, gh_types.GH_Colour),
    )


def _source_parameter(values):
    """Return a floating parameter that has the values as its data."""
    items = list(values) if isinstance(values, (list, tuple)) else [values]
    if not items:
        raise RuntimeError(
            "an input needs one value or more. Use None for an input without data."
        )
    first = items[0]
    for kind, parameter_class, goo in _input_kinds():
        if isinstance(first, kind):
            parameter = parameter_class()
            break
    else:
        # Any other object, for example an object that a plugin component gave as an output.
        parameter, goo = gh_params.Param_GenericObject(), _generic_goo
    for item in items:
        parameter.PersistentData.Append(goo(item))
    return parameter


def _generic_goo(item):
    """Return the Grasshopper data item of an object of any type.

    A Grasshopper data item (IGH_Goo) goes in as it is. Other objects go in a
    GH_ObjectWrapper, as Grasshopper wraps them on a generic output.
    """
    if clr.GetClrType(gh_types.IGH_Goo).IsInstanceOfType(item):
        return item
    return gh_types.GH_ObjectWrapper(item)


def _branches(data):
    """Return the data of a parameter as a list of branches."""
    return [
        [_value(goo) for goo in data.get_Branch(index)]
        for index in range(data.PathCount)
    ]


def _paths(data):
    """Return the paths of the branches of a parameter: a tuple of integers for each branch."""
    return [tuple(int(index) for index in path.Indices) for path in data.Paths]


def _value(goo):
    """Return the value in a Grasshopper data item: a number, a text, a point and so on."""
    return None if goo is None else goo.ScriptVariable()
