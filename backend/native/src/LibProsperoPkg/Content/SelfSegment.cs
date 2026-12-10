namespace LibProsperoPkg.Content;

public sealed record SelfSegment(ulong Flags, ulong FileOffset, ulong FileSize, ulong MemSize)
{
	public int Id => (int)((Flags >> 20) & 0xFFFF);

	public bool Ordered => (Flags & 1) != 0;

	public bool Encrypted => (Flags & 2) != 0;

	public bool Signed => (Flags & 4) != 0;

	public bool Compressed => (Flags & 8) != 0;

	public bool Blocked => (Flags & 0x800) != 0;
}
