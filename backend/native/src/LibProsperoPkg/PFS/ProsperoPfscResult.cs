namespace LibProsperoPkg.PFS;

public sealed class ProsperoPfscResult
{
	public required string OutputPath { get; init; }

	public required long RawSize { get; init; }

	public required long EncodedSize { get; init; }

	public required bool StoredRaw { get; init; }

	public double GainPercent
	{
		get
		{
			if (RawSize != 0L)
			{
				return (double)(RawSize - EncodedSize) / (double)RawSize * 100.0;
			}
			return 0.0;
		}
	}
}
