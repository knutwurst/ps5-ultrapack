namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfsImageOptions
{
	public byte[]? Ekpfs { get; set; }

	public byte[]? Seed { get; set; }

	public bool DeterministicSeed { get; set; }

	public bool NewCrypt { get; set; }
}
