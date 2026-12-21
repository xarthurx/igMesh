#nullable enable

namespace Gsp;

// The element type of an array. The values are the dtype numbers of core/SPEC.md section 3.
internal enum DType : uint {
  F64 = 1,
  I32 = 2,
  U8 = 3,
  I64 = 4,
  F32 = 5
}
