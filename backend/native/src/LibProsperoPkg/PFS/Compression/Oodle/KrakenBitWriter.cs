using System.Collections.Generic;
using System.Numerics;

namespace LibProsperoPkg.PFS.Compression.Oodle;

internal sealed class KrakenBitWriter
{
	private readonly List<byte> _bytes = new List<byte>();

	private uint _cur;

	private int _curBits;

	public int ByteLength => _bytes.Count + ((_curBits > 0) ? 1 : 0);

	public void WriteBits(uint value, int n)
	{
		for (int num = n - 1; num >= 0; num--)
		{
			WriteBit((value >> num) & 1);
		}
	}

	public void WriteZeros(int count)
	{
		for (int i = 0; i < count; i++)
		{
			WriteBit(0u);
		}
	}

	private void WriteBit(uint bit)
	{
		_cur = (_cur << 1) | (bit & 1);
		_curBits++;
		if (_curBits == 8)
		{
			_bytes.Add((byte)_cur);
			_cur = 0u;
			_curBits = 0;
		}
	}

	public void WriteLenStreamSizePrefix(int size)
	{
		uint value = (uint)(size + 1);
		int num = 32 - BitOperations.LeadingZeroCount(value);
		WriteZeros(num - 1);
		WriteBits(value, num);
	}

	public void WriteLength(uint value)
	{
		uint value2 = value + 64;
		int num = 32 - BitOperations.LeadingZeroCount(value2);
		WriteZeros(num - 7);
		WriteBits(value2, num);
	}

	public byte WriteDistance(int distance)
	{
		uint num = (uint)(distance + 248);
		int num2 = 31 - BitOperations.LeadingZeroCount(num) - 8;
		int num3 = (int)num - (1 << num2 + 8);
		uint num4 = (uint)(num3 & 0xF);
		uint value = (uint)num3 >> 4;
		int n = num2 + 4;
		WriteBits(value, n);
		return (byte)((uint)(num2 << 4) | num4);
	}

	public byte[] ToBytes()
	{
		if (_curBits > 0)
		{
			_bytes.Add((byte)(_cur << 8 - _curBits));
			_cur = 0u;
			_curBits = 0;
		}
		return _bytes.ToArray();
	}
}
