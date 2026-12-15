#pragma once

#include <Eigen/Core>

namespace GeoSharPlusCPP::igMesh {

// Reads a mesh file into vertex positions V (#V x 3) and faces F: triangles (#F x 3), or quads
// (#F x 4) for a PLY file made of quads. Reads obj, off, stl, ply, wrl and Medit mesh files, and
// passes msh files to libigl. Polygons are split into triangles, and faces with fewer than three
// corners are dropped. Returns false, without throwing, for any file that is not a valid mesh;
// memory is sized from the data a file contains, never from the counts it states.
bool readMeshFile(const char* filename, Eigen::MatrixXd& V, Eigen::MatrixXi& F);

}  // namespace GeoSharPlusCPP::igMesh
