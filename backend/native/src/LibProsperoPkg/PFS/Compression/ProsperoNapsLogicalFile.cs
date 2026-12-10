#nullable disable
namespace LibProsperoPkg.PFS.Compression;

public readonly record struct ProsperoNapsLogicalFile(int Index, byte Type, long UncompressedOffset, long Length);
