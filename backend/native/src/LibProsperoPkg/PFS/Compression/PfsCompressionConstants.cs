#nullable disable
namespace LibProsperoPkg.PFS.Compression;

public static class PfsCompressionConstants
{
	public const uint KrakenWindowBits = 18u;

	public const uint DefaultKrakenLevel = 7u;

	public const uint KrakenLevelFastest = 4294967292u;

	public const uint KrakenLevelMax = 9u;

	public static bool IsValidKrakenLevel(uint level)
	{
		bool flag = level <= 9;
		if (!flag)
		{
			bool flag2 = (uint)((int)level - -4) <= 3u;
			flag = flag2;
		}
		return flag;
	}
}
