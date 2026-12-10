namespace LibProsperoPkg.Content;

public readonly record struct ProsperoSdkRelease(int Major, string Release, ulong ExecutableVersion)
{
	public ulong PackageVersion => ProsperoSdkVersions.ToPackageVersion(ExecutableVersion);
}
