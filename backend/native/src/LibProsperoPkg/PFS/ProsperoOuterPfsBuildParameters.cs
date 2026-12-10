namespace LibProsperoPkg.PFS;

public sealed class ProsperoOuterPfsBuildParameters
{
	public long TimestampSeconds { get; init; } = 1781638585L;

	public uint TimestampNanoseconds { get; init; } = 350000000u;

	public byte[]? Seed { get; init; }

	public ProsperoPublisherImageMode ImageMode { get; init; }
}
