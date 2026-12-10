using System.Collections.Generic;

namespace LibProsperoPkg.Content;

public sealed record SelfImage(uint ProgramType, int HeaderSize, int MetaSize, ulong FileSize, IReadOnlyList<SelfSegment> Segments, byte[] Elf, SelfExtInfo? ExtInfo);
