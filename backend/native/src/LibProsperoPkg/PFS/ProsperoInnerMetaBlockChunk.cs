#nullable disable
namespace LibProsperoPkg.PFS;

public readonly record struct ProsperoInnerMetaBlockChunk(int CompressedSize, int UncompressedSize, bool IsMultiChunk, int FirstChunkCompressedSize, int BoundaryFlags = 0);
