// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Based on LibProsperoPkg, Copyright (C) 2026 SvenGDK, https://github.com/SvenGDK/LibProsperoPKG,
// in drakmor's 1.2.0 fork, https://github.com/drakmor/LibProsperoPkg. Changes: see CHANGES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LibUltraPkg.Util;

internal sealed class PhysicalLayoutStream : Stream
{
	private readonly Stream source;

	private readonly PhysicalCopyExtent[] extents;

	private readonly long length;

	private long position;

	private int index;

	private bool disposed;

	public override bool CanRead => !disposed;

	public override bool CanSeek => !disposed;

	public override bool CanWrite => false;

	public override long Length
	{
		get
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			return length;
		}
	}

	public override long Position
	{
		get
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			return position;
		}
		set
		{
			ObjectDisposedException.ThrowIf(disposed, this);
			if (value < 0)
			{
				throw new ArgumentOutOfRangeException("value");
			}
			position = value;
			int num = 0;
			int num2 = extents.Length;
			while (num < num2)
			{
				int num3 = num + (num2 - num) / 2;
				if (extents[num3].Destination + extents[num3].Length <= value)
				{
					num = num3 + 1;
				}
				else
				{
					num2 = num3;
				}
			}
			index = num;
		}
	}

	internal static PhysicalCopyExtent[] Normalize(IEnumerable<PhysicalCopyExtent> source, long sourceLength, long length)
	{
		List<PhysicalCopyExtent> list = new List<PhysicalCopyExtent>();
		long num = 0L;
		using (IEnumerator<PhysicalCopyExtent> enumerator = source.OrderBy((PhysicalCopyExtent e) => e.Destination).GetEnumerator())
		{
			PhysicalCopyExtent current;
			for (; enumerator.MoveNext(); num = checked(current.Destination + current.Length))
			{
				current = enumerator.Current;
				if (current.Length <= 0 || current.Source < 0 || current.Source > sourceLength - current.Length || current.Destination < num || current.Destination > length - current.Length)
				{
					throw new InvalidDataException("Physical copy extents overlap or exceed the image bounds.");
				}
				if (list.Count != 0 && num == current.Destination)
				{
					if (list[list.Count - 1].Source + list[list.Count - 1].Length == current.Source)
					{
						int num2 = list.Count - 1;
						PhysicalCopyExtent value = list[list.Count - 1];
						list[num2] = value with { Length = checked(list[unchecked(list.Count - 1)].Length + current.Length) };
						continue;
					}
				}
				list.Add(current);
			}
		}
		return list.ToArray();
	}

	internal PhysicalLayoutStream(Stream source, PhysicalCopyExtent[] extents, long length)
	{
		this.source = source;
		this.extents = extents;
		this.length = length;
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		return Read(buffer.AsSpan(offset, count));
	}

	public override int Read(Span<byte> buffer)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		if (position >= length)
		{
			return 0;
		}
		int num = (int)Math.Min(buffer.Length, length - position);
		int num3;
		for (int i = 0; i < num; i += num3)
		{
			while (index < extents.Length && position >= extents[index].Destination + extents[index].Length)
			{
				index++;
			}
			if (index == extents.Length || position < extents[index].Destination)
			{
				long num2 = ((index == extents.Length) ? length : extents[index].Destination);
				num3 = (int)Math.Min(num - i, num2 - position);
				buffer.Slice(i, num3).Clear();
			}
			else
			{
				PhysicalCopyExtent physicalCopyExtent = extents[index];
				long num4 = position - physicalCopyExtent.Destination;
				num3 = (int)Math.Min(num - i, physicalCopyExtent.Length - num4);
				long num5 = physicalCopyExtent.Source + num4;
				if (source.Position != num5)
				{
					source.Position = num5;
				}
				source.ReadExactly(buffer.Slice(i, num3));
			}
			position += num3;
		}
		return num;
	}

	public override long Seek(long offset, SeekOrigin origin)
	{
		Position = checked(origin switch
		{
			SeekOrigin.Begin => offset, 
			SeekOrigin.Current => Position + offset, 
			SeekOrigin.End => Length + offset, 
			_ => throw new ArgumentOutOfRangeException("origin"), 
		});
		return Position;
	}

	public override void Flush()
	{
		ObjectDisposedException.ThrowIf(disposed, this);
	}

	public override void SetLength(long value)
	{
		throw new NotSupportedException();
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		throw new NotSupportedException();
	}

	protected override void Dispose(bool disposing)
	{
		if (!disposed & disposing)
		{
			source.Dispose();
		}
		disposed = true;
		base.Dispose(disposing);
	}
}
