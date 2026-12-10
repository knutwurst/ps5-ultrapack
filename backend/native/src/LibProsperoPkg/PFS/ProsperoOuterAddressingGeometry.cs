namespace LibProsperoPkg.PFS;

public sealed class ProsperoOuterAddressingGeometry
{
	public required long DataBlocks { get; init; }

	public required long DirectDataBlocks { get; init; }

	public required long[] DataBlocksByIndirectLevel { get; init; }

	public required long[] MetadataBlocksByIndirectLevel { get; init; }

	public required int HighestIndirectLevel { get; init; }

	public long TotalIndirectMetadataBlocks
	{
		get
		{
			long num = 0L;
			long[] metadataBlocksByIndirectLevel = MetadataBlocksByIndirectLevel;
			foreach (long num2 in metadataBlocksByIndirectLevel)
			{
				num = checked(num + num2);
			}
			return num;
		}
	}
}
