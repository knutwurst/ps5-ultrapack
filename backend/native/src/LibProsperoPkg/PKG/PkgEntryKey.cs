#nullable disable
namespace LibProsperoPkg.PKG;

public class PkgEntryKey
{
	public byte[] digest = new byte[32];

	public byte[] key = new byte[256];
}
