#nullable disable
namespace LibProsperoPkg.PFS.Compression;

public readonly record struct ProsperoNapsSpan(int Index, int CblockInfoIndex, long CompressedOffset, int CompressedLength, int FirstChunkCompressedLength, long StoredOffset, long UncompressedOffset, int UncompressedLength, uint TweakIndex, byte KeyTableIndex, byte Even, byte Odd, byte KdePredictor, byte ShuffleIndex);
