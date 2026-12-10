namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsImageInfo
{
	public required long Version { get; init; }

	public required ushort Mode { get; init; }

	public required uint BlockSize { get; init; }

	public required byte[] Seed { get; init; }

	public bool Encrypted => (Mode & 4) != 0;

	public bool Signed => (Mode & 1) != 0;
}
