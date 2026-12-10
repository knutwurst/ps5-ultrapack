using System.Collections.Generic;

namespace LibProsperoPkg.PKG;

public sealed record ProsperoMetadataRecoveryResult(string BackupDirectory, string PackagePath, IReadOnlyList<string> RestoredFiles, IReadOnlyList<string> SkippedFiles);
