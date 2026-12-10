// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Buffers.Binary;
using System.IO;
using LibUltraPkg.Util;

namespace LibUltraPkg.PlayGo;

internal sealed class ProsperoChunkCrcAccumulator
{
	private readonly long expectedLength;

	private readonly byte[] table;

	private long appendedLength;

	private int blockIndex;

	private int bytesInBlock;

	private uint running = uint.MaxValue;

	private bool completed;

	public ProsperoChunkCrcAccumulator(long expectedLength)
	{
		if (expectedLength < 0)
		{
			throw new ArgumentOutOfRangeException("expectedLength");
		}
		this.expectedLength = expectedLength;
		long num = checked(expectedLength + 65536 - 1) / 65536;
		if (num > 536870911)
		{
			throw new InvalidDataException("Mount image has too many blocks for a CRC table.");
		}
		table = new byte[checked((int)num * 4)];
	}

	public void Append(ReadOnlySpan<byte> data)
	{
		if (completed)
		{
			throw new InvalidOperationException("The PlayGo CRC table is already complete.");
		}
		if (data.Length > expectedLength - appendedLength)
		{
			throw new InvalidDataException("More mount-image data was supplied than declared.");
		}
		while (!data.IsEmpty)
		{
			int num = Math.Min(65536 - bytesInBlock, data.Length);
			running = ProsperoCrc32C.Update(running, data.Slice(0, num));
			bytesInBlock += num;
			appendedLength += num;
			int num2 = num;
			data = data.Slice(num2, data.Length - num2);
			if (bytesInBlock == 65536)
			{
				FinishBlock();
			}
		}
	}

	public void AppendCompletedBlockCrcs(ReadOnlySpan<byte> blockCrcs, long byteLength)
	{
		if (completed)
		{
			throw new InvalidOperationException("The PlayGo CRC table is already complete.");
		}
		if (bytesInBlock != 0 || byteLength < 0 || byteLength % 65536 != 0L)
		{
			throw new ArgumentException("Precomputed PlayGo CRC values must describe complete aligned blocks.");
		}
		long num = byteLength / 65536;
		if (num > int.MaxValue || blockCrcs.Length != checked((int)num * 4))
		{
			throw new ArgumentException("The precomputed PlayGo CRC table length is inconsistent.");
		}
		if (byteLength > expectedLength - appendedLength || blockCrcs.Length > table.Length - blockIndex * 4)
		{
			throw new InvalidDataException("Precomputed PlayGo CRC values exceed the declared image.");
		}
		blockCrcs.CopyTo(table.AsSpan(blockIndex * 4));
		blockIndex += checked((int)num);
		appendedLength += byteLength;
	}

	public byte[] Complete()
	{
		if (completed)
		{
			throw new InvalidOperationException("The PlayGo CRC table is already complete.");
		}
		if (appendedLength != expectedLength)
		{
			throw new InvalidDataException($"PlayGo CRC input is {appendedLength:N0} bytes; expected {expectedLength:N0} bytes.");
		}
		if (bytesInBlock != 0)
		{
			FinishBlock();
		}
		if (blockIndex * 4 != table.Length)
		{
			throw new InvalidDataException("PlayGo CRC table block count is inconsistent.");
		}
		completed = true;
		return table;
	}

	private void FinishBlock()
	{
		BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(blockIndex * 4, 4), ~running);
		blockIndex++;
		bytesInBlock = 0;
		running = uint.MaxValue;
	}
}
