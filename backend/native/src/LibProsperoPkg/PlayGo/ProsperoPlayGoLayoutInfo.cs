#nullable disable
namespace LibProsperoPkg.PlayGo;

public readonly record struct ProsperoPlayGoLayoutInfo(int ChunkCount, int ScenarioCount, int ExtentCount, ulong CoveredBytes, int FileCount);
