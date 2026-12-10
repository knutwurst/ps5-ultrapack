namespace LibProsperoPkg.PFS;

public class PfsProperties
{
	public FSDir root;

	public long FileTime;

	public uint BlockSize;

	public uint MinBlocks;

	public bool Encrypt;

	public bool Sign;

	public bool DirectRootLayout;

	public bool FilterOuterPackageEntries = true;

	public bool OptimizeFileLayoutForReadSpeed;

	public byte[] EKPFS;

	public byte[] Seed;

	public long Version = 2L;
}
