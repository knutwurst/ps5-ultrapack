namespace LibProsperoPkg.PFS;

public sealed class ProsperoOuterFile
{
	public required string Name { get; init; }

	public required byte[] Data { get; init; }

	public long? SizeCompressed { get; init; }

	public bool Signed { get; init; }
}
