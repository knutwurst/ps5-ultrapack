using System;

namespace LibProsperoPkg.PFS;

public sealed class ProsperoPs5InnerPayload
{
	public byte[] Data = Array.Empty<byte>();

	public bool StoreRaw;

	public bool BlockAligned;

	public bool BlockAlignedAfter;
}
