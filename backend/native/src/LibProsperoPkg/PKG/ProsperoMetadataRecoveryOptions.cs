namespace LibProsperoPkg.PKG;

public sealed class ProsperoMetadataRecoveryOptions
{
	public string SourceFolder { get; set; } = "";

	public string? SourceUrl { get; set; }

	public string? CertificatePath { get; set; }

	public long MaximumPackageBytes { get; set; } = 536870912L;

	public bool RestoreOriginalRuntimeSettings { get; set; }
}
