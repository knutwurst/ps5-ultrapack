#nullable disable
namespace LibProsperoPkg.PFS.Compression.Oodle;

internal enum KrakenDecodeStatus
{
	Success,
	Malformed,
	UnsupportedEntropy,
	UnsupportedExcessMode
}
