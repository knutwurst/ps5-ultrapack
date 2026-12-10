namespace LibProsperoPkg.PFS;

public readonly record struct ProsperoInnerPlaintextIntegrityBlock(int PlaintextSize, byte[] Digest, ulong InputChecksum, ulong RollingHash);
