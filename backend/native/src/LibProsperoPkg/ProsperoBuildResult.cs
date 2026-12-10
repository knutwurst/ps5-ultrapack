using System.Collections.Generic;

namespace LibProsperoPkg;

public sealed class ProsperoBuildResult
{
	public required string OutputPath { get; init; }

	public required IReadOnlyList<string> Warnings { get; init; }
}
