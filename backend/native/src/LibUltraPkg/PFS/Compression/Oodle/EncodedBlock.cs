// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
namespace LibUltraPkg.PFS.Compression.Oodle;

internal readonly struct EncodedBlock
{
	public readonly byte[] Payload;

	public readonly bool MultiChunk;

	public readonly int FirstChunkCompSize;

	public readonly int BoundaryFlags;

	public readonly int Chunk0LitMode;

	public readonly int Chunk1LitMode;

	public readonly KrakenSubChunkForm Chunk0Form;

	public readonly KrakenSubChunkForm Chunk1Form;

	public byte NapsEvenMode => (byte)(1 | (((BoundaryFlags & 2) != 0) ? 4 : 0) | (((BoundaryFlags & 1) != 0) ? 2 : 0));

	public byte NapsOddMode
	{
		get
		{
			if (MultiChunk)
			{
				return (byte)((((BoundaryFlags & 0x20) == 0) ? 1 : 4) | (((BoundaryFlags & 0x10) != 0) ? 2 : 0));
			}
			return 0;
		}
	}

	public EncodedBlock(byte[] payload, bool multiChunk, int firstChunkCompSize, int chunk0LitMode, int chunk1LitMode, KrakenSubChunkForm chunk0Form, KrakenSubChunkForm chunk1Form)
	{
		Payload = payload;
		MultiChunk = multiChunk;
		FirstChunkCompSize = firstChunkCompSize;
		Chunk0LitMode = chunk0LitMode;
		Chunk1LitMode = chunk1LitMode;
		Chunk0Form = chunk0Form;
		Chunk1Form = chunk1Form;
		BoundaryFlags = FormNibble(chunk0Form, chunk0LitMode, first: true) | (multiChunk ? (FormNibble(chunk1Form, chunk1LitMode, first: false) << 4) : 0);
	}

	public EncodedBlock(byte[] payload, bool multiChunk, int firstChunkCompSize, int boundaryFlags)
	{
		Payload = payload;
		MultiChunk = multiChunk;
		FirstChunkCompSize = firstChunkCompSize;
		BoundaryFlags = boundaryFlags;
		Chunk0LitMode = (((boundaryFlags & 1) == 0) ? 1 : 0);
		Chunk1LitMode = (((boundaryFlags & 0x10) == 0) ? 1 : 0);
		Chunk0Form = FormFromNibble(boundaryFlags & 0xF);
		Chunk1Form = FormFromNibble((boundaryFlags >> 4) & 0xF);
	}

	private static int FormNibble(KrakenSubChunkForm form, int literalMode, bool first)
	{
		return form switch
		{
			KrakenSubChunkForm.Verbatim => 12, 
			KrakenSubChunkForm.BareEntropy => 4, 
			_ => (first ? 6 : 2) | ((literalMode == 0) ? 1 : 0), 
		};
	}

	private static KrakenSubChunkForm FormFromNibble(int nibble)
	{
		if ((nibble & 2) == 0)
		{
			if ((nibble & 8) == 0)
			{
				return KrakenSubChunkForm.BareEntropy;
			}
			return KrakenSubChunkForm.Verbatim;
		}
		return KrakenSubChunkForm.Lz;
	}
}
