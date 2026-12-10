using System.Collections.Generic;

namespace LibProsperoPkg.PKG;

public sealed class ProsperoCntIntegrityResult
{
	public required bool HeaderWrapValid { get; init; }

	public required int CheckedEntryCount { get; init; }

	public required IReadOnlyList<ProsperoCntIntegrityMismatch> Mismatches { get; init; }
}
