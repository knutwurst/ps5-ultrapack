#nullable disable
using System;

namespace LibProsperoPkg.PFS;

[Flags]
public enum PfsMode : ushort
{
	None = 0,
	Signed = 1,
	Is64Bit = 2,
	Encrypted = 4,
	UnknownFlagAlwaysSet = 8,
	PprDirectOffsets = 0x10
}
