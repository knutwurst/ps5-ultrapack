using System;
using System.Numerics;

namespace LibProsperoPkg.PFS.Compression.Oodle;

internal ref struct KrakenBitReader
{
	private readonly ReadOnlySpan<byte> _region;

	private readonly bool _backward;

	public int BitPos;

	public uint Bits;

	public int P;

	public int SeamIndex
	{
		get
		{
			if (!_backward)
			{
				return P - (24 - BitPos >> 3);
			}
			return P + (24 - BitPos >> 3);
		}
	}

	private KrakenBitReader(ReadOnlySpan<byte> region, bool backward, int start)
	{
		_region = region;
		_backward = backward;
		BitPos = 24;
		Bits = 0u;
		P = start;
	}

	public static KrakenBitReader CreateForward(ReadOnlySpan<byte> region)
	{
		KrakenBitReader result = new KrakenBitReader(region, backward: false, 0);
		result.Refill();
		return result;
	}

	public static KrakenBitReader CreateBackward(ReadOnlySpan<byte> region)
	{
		KrakenBitReader result = new KrakenBitReader(region, backward: true, region.Length);
		result.Refill();
		return result;
	}

	private byte At(int i)
	{
		if ((uint)i >= (uint)_region.Length)
		{
			return 0;
		}
		return _region[i];
	}

	public void Refill()
	{
		if (_backward)
		{
			while (BitPos > 0)
			{
				P--;
				Bits |= (uint)(At(P) << BitPos);
				BitPos -= 8;
			}
		}
		else
		{
			while (BitPos > 0)
			{
				Bits |= (uint)(At(P) << BitPos);
				BitPos -= 8;
				P++;
			}
		}
	}

	private uint ReadBitsNoRefill(int n)
	{
		uint result = Bits >> 32 - n;
		Bits <<= n;
		BitPos += n;
		return result;
	}

	private uint ReadBitsNoRefillZero(int n)
	{
		uint result = Bits >> 1 >> 31 - n;
		Bits <<= n;
		BitPos += n;
		return result;
	}

	public uint ReadMoreThan24Bits(int n)
	{
		uint result;
		if (n <= 24)
		{
			result = ReadBitsNoRefillZero(n);
		}
		else
		{
			result = ReadBitsNoRefill(24) << n - 24;
			Refill();
			result += ReadBitsNoRefill(n - 24);
		}
		Refill();
		return result;
	}

	public uint ReadDistance(uint v)
	{
		uint result;
		if (v < 240)
		{
			int num = (int)((v >> 4) + 4);
			uint num2 = BitOperations.RotateLeft(Bits | 1, num);
			BitPos += num;
			uint num3 = (uint)((2 << num) - 1);
			Bits = num2 & ~num3;
			result = ((num2 & num3) << 4) + (v & 0xF) - 248;
		}
		else
		{
			int num = (int)(v - 240 + 4);
			uint num2 = BitOperations.RotateLeft(Bits | 1, num);
			BitPos += num;
			uint num3 = (uint)((2 << num) - 1);
			Bits = num2 & ~num3;
			result = 8322816 + ((num2 & num3) << 12);
			Refill();
			result += Bits >> 20;
			BitPos += 12;
			Bits <<= 12;
		}
		Refill();
		return result;
	}

	public bool ReadLength(out uint value)
	{
		value = 0u;
		int num = BitOperations.LeadingZeroCount(Bits);
		if (num > 12)
		{
			return false;
		}
		BitPos += num;
		Bits <<= num;
		Refill();
		num += 7;
		BitPos += num;
		value = (Bits >> 32 - num) - 64;
		Bits <<= num;
		Refill();
		return true;
	}

	public bool TryReadLenStreamSizePrefix(out int size)
	{
		size = 0;
		if (Bits < 8192)
		{
			return false;
		}
		int num = BitOperations.LeadingZeroCount(Bits);
		BitPos += num;
		Bits <<= num;
		Refill();
		num++;
		size = (int)((Bits >> 32 - num) - 1);
		BitPos += num;
		Bits <<= num;
		Refill();
		return true;
	}
}
